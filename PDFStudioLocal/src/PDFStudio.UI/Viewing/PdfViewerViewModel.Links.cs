using PDFStudio.Rendering;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public sealed partial class PdfViewerViewModel
{
    private readonly SemaphoreSlim _layerChanges = new(1, 1);
    private CancellationTokenSource? _layerLifetime;
    private IReadOnlyDictionary<string, bool> _visibleLayers = new Dictionary<string, bool>();
    private RenderTarget? _layerView;

    public IDisposable? RetainLayerPreview(IPdfDocument revision, out IPdfDocument preview)
    {
        lock (_gate)
        {
            if (_layerView == null || _renderTarget.Document.SourceSha256 != revision.SourceSha256)
            {
                preview = revision;
                return null;
            }
            _layerView.AddRef();
            preview = _layerView.Document;
            return new RevisionLease(_layerView);
        }
    }

    internal async Task ApplyLayerLinkAsync(PdfLayerAction action)
    {
        if (_disposed) return;
        var token = (_layerLifetime ??= new CancellationTokenSource()).Token;
        var source = _renderTarget;
        await _layerChanges.WaitAsync();
        try
        {
            if (_disposed || source != _renderTarget) return;
            using var lease = RetainCurrentRevision();
            var state = _visibleLayers;
            var (visible, document) = await Task.Run(() => source.Document.OpenLayerView(action, state, token), token);
            lock (_gate)
            {
                if (_disposed || source != _renderTarget) { document.Dispose(); return; }
                _layerView?.Release();
                _layerView = new RenderTarget(document, new PageRenderService(document));
                _visibleLayers = visible;
            }
            CancelPending();
            _cache.Clear();
            RequestVisibleRange();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { _layerChanges.Release(); }
    }
    private bool _showPrintBoxes;
    public bool ShowPrintBoxes { get => _showPrintBoxes; set => SetProperty(ref _showPrintBoxes, value); }
    internal Task<IReadOnlyList<PrintBox>?> ReadPrintBoxesAsync(int page) =>
        ReadNavigationAsync<IReadOnlyList<PrintBox>>(document => document.GetPrintBoxes(page));
    public async Task FitVisibleContentAsync()
    {
        int page = _currentPageIndex;
        if (page < 0 || page >= PageCount) return;
        var destination = await ReadNavigationAsync(document =>
        {
            var size = document.GetPageSize(page);
            var crop = WhiteMarginCrop.Measure(document, page, includeInvisibleAnnotations: false);
            if (crop is null || !document.DisplayToPage(page).TryInvert(out var inverse)) return new PdfLinkTarget(page, 2);
            var bounds = inverse.TransformBounds(crop.Value);
            return new PdfLinkTarget(page, 5, bounds.Left / size.Width, 1 - bounds.Top / size.Height,
                RegionWidth: bounds.Width / size.Width, RegionHeight: bounds.Height / size.Height);
        });
        if (destination is not null && page == _currentPageIndex) FollowDestination(destination);
    }

    public bool DetectTextAddresses { get; set => SetProperty(ref field, value); } = true;
    internal Task<PdfLinkTarget?> ReadLinkAsync(int page, double x, double y)
    {
        bool detect = DetectTextAddresses;
        return ReadNavigationAsync(document => document.LinkAt(page, x, y, detect));
    }

    public async Task<IReadOnlyList<PdfNamedDestination>> ListDestinationsAsync(CancellationToken token) =>
        await ReadNavigationAsync(document => document.NamedDestinations(token)) ?? [];

    public async Task<bool> GoToNamedDestinationAsync(PdfNamedDestination name)
    {
        if (await ReadNavigationAsync(document => document.ReadNamedDestination(name.Index)) is not { } target) return false;
        FollowDestination(target);
        return true;
    }

    private async Task<T?> ReadNavigationAsync<T>(Func<IPdfDocument, T?> read) where T : class
    {
        RenderTarget renderer;
        lock (_gate)
        {
            if (_disposed) return null;
            renderer = _renderTarget;
            renderer.AddRef();
        }
        try
        {
            var link = await Task.Run(() => read(renderer.Document));
            return !_disposed && ReferenceEquals(renderer, _renderTarget) ? link : null;
        }
        finally { renderer.Release(); }
    }

    private PdfLinkTarget? _pendingDestination;

    public void FollowBookmarkPage(int page, string? syntax, double? top = null, bool keepZoom = false)
    {
        if (_disposed || (uint)page >= PageSizes.Count) return;
        var view = PdfDestinationView.Parse(syntax);
        if (top.HasValue) view = PdfDestinationView.Parse(FormattableString.Invariant($"/XYZ null {top:0.########} null"));
        if (view is null) { GoToPage(page + 1); return; }
        uint fit = view.Kind switch
        {
            "/XYZ" => 1, "/Fit" => 2, "/FitH" => 3, "/FitV" => 4,
            "/FitR" => 5, "/FitB" => 6, "/FitBH" => 7, "/FitBV" => 8, _ => 0,
        };
        if (fit is 2 or 6) { FollowDestination(new(page, keepZoom ? 0u : fit)); return; }
        var size = PageSizes[page];
        var matrix = CurrentRenderDocument.DisplayToPage(page);
        if (!matrix.TryInvert(out var toDisplay)) { GoToPage(page + 1); return; }
        var coords = view.Coordinates;
        if (fit == 5)
        {
            var box = toDisplay.TransformBounds(ModelBounds.FromEdges(coords[0]!.Value, coords[1]!.Value,
                coords[2]!.Value, coords[3]!.Value));
            if (box.IsEmpty) { GoToPage(page + 1); return; }
            FollowDestination(new(page, keepZoom ? 0u : fit, box.Left / size.Width, 1 - box.Top / size.Height,
                RegionWidth: box.Width / size.Width, RegionHeight: box.Height / size.Height));
            return;
        }
        // A null coordinate inherits the current reading position in PDF user space.
        var current = BookmarkViewOrigin();
        double x = (fit is 1 or 4 or 8 ? coords[0] : null) ?? current.X;
        double y = (fit == 1 ? coords[1] : fit is 3 or 7 ? coords[0] : null) ?? current.Y;
        var point = toDisplay.Transform(x, y);
        FollowDestination(new(page, keepZoom ? 0u : fit, point.X / size.Width, 1 - point.Y / size.Height,
            fit == 1 && !keepZoom ? coords[2] : null));
    }

    private (double X, double Y) BookmarkViewOrigin()
    {
        int page = _currentPageIndex;
        var size = PageSizes[page];
        var displayed = RotatedSize(size);
        double x = Math.Clamp((_viewportLeft - PageLeftInLayout(page)) / (Zoom * displayed.Width), 0, 1);
        double y = Math.Clamp((_viewportTop - CurrentPageTop) / (Zoom * displayed.Height), 0, 1);
        var (left, top) = ViewRotation switch { 90 => (y, 1 - x), 180 => (1 - x, 1 - y),
            270 => (1 - y, x), _ => (x, y) };
        return CurrentRenderDocument.DisplayToPage(page).Transform(left * size.Width, (1 - top) * size.Height);
    }

    private double PageLeftInLayout(int page)
    {
        if (_layout is null) return 0;
        double width = _layout.GetPageWidth(page);
        if (!IsFacingPages)
            return Math.Max(0, (Math.Max(_viewportWidth, IsContinuous ? _layout.MaxPageWidth : width) - width) / 2);
        var spread = DisplayedRange();
        double gap = ShowPageGaps ? 6 : 0;
        double left = _layout.GetPageWidth(spread.Start) + gap;
        bool blank = spread.Start == spread.End && ShowCoverPage;
        double row = spread.Start == spread.End ? left * (blank ? 2 : 1) : left + _layout.GetPageWidth(spread.End) + gap;
        double extent = IsContinuous ? _layout.MaxSpreadWidth + gap * 2 : row;
        return Math.Max(0, (Math.Max(_viewportWidth, extent) - row) / 2) + (page != spread.Start || blank && page == 0 ? left : 0);
    }

    public string CaptureBookmarkView()
    {
        var (x, y) = BookmarkViewOrigin();
        return FormattableString.Invariant($"/XYZ {x:0.########} {y:0.########} {Zoom / ActualSizeScale:0.########}");
    }

    public void FollowDestination(PdfLinkTarget target) => FollowDestination(target, remember: true);

    private void FollowDestination(PdfLinkTarget target, bool remember)
    {
        if (_layout is null || target.PageIndex < 0 || target.PageIndex >= PageCount) return;
        if (target.Action is { } action)
        {
            if (action is NamedPageAction.GoBack or NamedPageAction.GoForward)
            {
                var command = action == NamedPageAction.GoBack ? PreviousViewCommand : NextViewCommand;
                if (command.CanExecute(null)) command.Execute(null);
                return;
            }
            var page = action switch {
                NamedPageAction.FirstPage => 0, NamedPageAction.LastPage => PageCount - 1,
                NamedPageAction.PrevPage => Math.Max(0, target.PageIndex - 1),
                NamedPageAction.NextPage => Math.Min(PageCount - 1, target.PageIndex + 1), _ => target.PageIndex
            };
            target = new PdfLinkTarget(page);
        }
        if (remember) RememberView();
        _restoringView = true;
        try
        {
            ScrollToPage(target.PageIndex);
            if (!_viewportKnown && target.Fit == 5)
            {
                _pendingDestination = target;
                return;
            }
            var size = PageSizes[target.PageIndex];
            var displayed = RotatedSize(size);
            var origin = RotateFraction(target.Left ?? 0, target.Top ?? 0);
            double? zoom = target.Zoom * ActualSizeScale;
            switch (target.Fit)
            {
                case 2 or 6: FitPage(); break;
                case 3 or 7: FitWidth(); break;
                case 4 or 8: FitHeight(); break;
                case 5 when target.RegionWidth is > 0 && target.RegionHeight is > 0 && _viewportKnown:
                    var opposite = RotateFraction((target.Left ?? 0) + target.RegionWidth.Value, (target.Top ?? 0) + target.RegionHeight.Value);
                    zoom = Math.Min(_viewportWidth / (displayed.Width * Math.Abs(opposite.X - origin.X)),
                        _viewportHeight / (displayed.Height * Math.Abs(opposite.Y - origin.Y)));
                    origin = new(Math.Min(origin.X, opposite.X), Math.Min(origin.Y, opposite.Y));
                    break;
            }
            if (zoom is > 0)
            {
                ZoomMode = PdfZoomMode.Free;
                SetZoomInternal(zoom.Value, rebuildNow: true);
            }
            if (target.Top.HasValue)
            {
                _viewportTop = Math.Max(0, CurrentPageTop + origin.Y * displayed.Height * Zoom);
                ScrollToOffsetRequested?.Invoke(this, _viewportTop);
            }
            if (target.Left.HasValue)
            {
                _viewportLeft = Math.Max(0, PageLeftInLayout(target.PageIndex) + origin.X * displayed.Width * Zoom);
                ScrollToHorizontalOffsetRequested?.Invoke(this, _viewportLeft);
            }
            if (!_viewportKnown && (target.Fit != 0 || target.Left.HasValue || target.Top.HasValue))
                _pendingDestination = target;
        }
        finally { _restoringView = false; UpdateHistoryCommands(); }
    }
}
