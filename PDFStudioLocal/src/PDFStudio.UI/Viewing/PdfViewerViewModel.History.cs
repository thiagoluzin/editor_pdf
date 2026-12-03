using CommunityToolkit.Mvvm.Input;

namespace PDFStudio.UI.Viewing;

public sealed partial class PdfViewerViewModel
{
    private sealed record ViewPosition(int Page, PdfPageDisplay Display, PdfZoomMode Mode, double Zoom, double Left, double Top, int Rotation, bool Cover);
    private readonly List<ViewPosition> _pastViews = [];
    private readonly List<ViewPosition> _futureViews = [];
    private bool _restoringView;
    private ViewPosition? _dragZoomStart;
    private double _viewportLeft;
    internal event EventHandler<double>? ScrollToHorizontalOffsetRequested;
    public IRelayCommand PreviousViewCommand { get; }
    public IRelayCommand NextViewCommand { get; }

    public void RestoreNavigationHistory(PdfViewerViewModel? previous)
    {
        _pastViews.Clear();
        _futureViews.Clear();
        if (previous is not null && previous != this)
        {
            _pastViews.AddRange(previous._pastViews);
            _futureViews.AddRange(previous._futureViews);
        }
        UpdateHistoryCommands();
    }

    private double CurrentPageTop => IsContinuous && _layout is not null
        ? _layout.GetPageTop(_currentPageIndex) : 0;

    private ViewPosition CapturePosition() => new(_currentPageIndex, DisplayMode, ZoomMode, Zoom,
        _viewportLeft / Zoom, (_viewportTop - CurrentPageTop) / Zoom, ViewRotation, ShowCoverPage);

    private void RememberView()
    {
        if (_restoringView || _layout is null || _currentPageIndex < 0 || _currentPageIndex >= PageCount) return;
        AddView(_pastViews, CapturePosition());
        _futureViews.Clear();
        UpdateHistoryCommands();
    }

    private static void AddView(List<ViewPosition> list, ViewPosition view)
    {
        if (list.Count > 0 && list[^1] == view) return;
        if (list.Count == 128) list.RemoveAt(0);
        list.Add(view);
    }

    private void RestoreView(List<ViewPosition> from, List<ViewPosition> to)
    {
        if (from.Count == 0 || _layout is null) return;
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        AddView(to, CapturePosition());
        RestorePosition(target);
    }

    internal void EndDragZoom(bool keep)
    {
        if (_dragZoomStart is not { } initial) return;
        _dragZoomStart = null;
        if (!keep) { RestorePosition(initial); return; }
        if (initial == CapturePosition()) return;
        AddView(_pastViews, initial);
        _futureViews.Clear();
        UpdateHistoryCommands();
    }

    private void RestorePosition(ViewPosition target)
    {
        _restoringView = true;
        try
        {
            _pointerZoom = null;
            bool layoutPending = _zoomTimer.IsEnabled;
            _zoomTimer.Stop();
            ViewRotation = target.Rotation;
            DisplayMode = target.Display;
            ShowCoverPage = target.Cover;
            ScrollToPage(Math.Clamp(target.Page, 0, PageCount - 1));
            ZoomMode = target.Mode;
            if (target.Mode == PdfZoomMode.Free) SetZoomInternal(target.Zoom, rebuildNow: true);
            else ApplyZoomMode();
            if (layoutPending) ApplyZoom();
            var top = Math.Max(0, CurrentPageTop + target.Top * Zoom);
            _viewportTop = top;
            _viewportLeft = target.Left * Zoom;
            ScrollToOffsetRequested?.Invoke(this, top);
            ScrollToHorizontalOffsetRequested?.Invoke(this, _viewportLeft);
        }
        finally { _restoringView = false; UpdateHistoryCommands(); }
    }

    private void UpdateHistoryCommands()
    {
        PreviousViewCommand.NotifyCanExecuteChanged();
        NextViewCommand.NotifyCanExecuteChanged();
    }
}
