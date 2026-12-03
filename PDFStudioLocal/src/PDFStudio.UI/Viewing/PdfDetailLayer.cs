using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SkiaSharp;

namespace PDFStudio.UI.Viewing;

/// <summary>Renders only the visible part of a magnified page at monitor resolution.</summary>
public sealed class PdfDetailLayer : FrameworkElement
{
    private const int TileSize = 768;
    private readonly Dictionary<SKRectI, BitmapSource> _images = [];
    private HashSet<SKRectI> _visible = [];
    private ScrollViewer? _scroll;
    private ScrollContentPresenter? _viewport;
    private PdfViewerViewModel? _viewer;
    private PdfPageViewModel? _page;
    private long _generation = -1;
    private CancellationTokenSource? _pending;
    private DispatcherOperation? _update;
    private double _dipX, _dipY;

    public PdfDetailLayer()
    {
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        SizeChanged += (_, _) => QueueUpdate();
        DataContextChanged += (_, _) => { if (IsLoaded) Attach(); else Reset(); };
    }

    private void Attach()
    {
        Detach();
        for (DependencyObject? p = VisualTreeHelper.GetParent(this); p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is ScrollContentPresenter presenter) _viewport ??= presenter;
            if (p is ScrollViewer scroll) _scroll ??= scroll;
            if (p is PdfViewerControl control) { _viewer = control.DataContext as PdfViewerViewModel; break; }
        }
        if (_scroll is not null) _scroll.ScrollChanged += OnScroll;
        if (_viewer is not null) _viewer.PropertyChanged += OnViewerChange;
        QueueUpdate();
    }

    private void Detach()
    {
        if (_scroll is not null) _scroll.ScrollChanged -= OnScroll;
        if (_viewer is not null) _viewer.PropertyChanged -= OnViewerChange;
        _update?.Abort();
        _update = null;
        _scroll = null;
        _viewport = null;
        _viewer = null;
        Reset();
    }

    private void OnScroll(object sender, ScrollChangedEventArgs args) => QueueUpdate();
    private void OnViewerChange(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PdfViewerViewModel.RenderGeneration)) { Reset(); QueueUpdate(); }
        else if (args.PropertyName == nameof(PdfViewerViewModel.ViewRotation)) QueueUpdate();
    }

    private void Reset()
    {
        _pending?.Cancel();
        _pending = null;
        _images.Clear();
        _visible.Clear();
        _page = null;
        InvalidateVisual();
    }

    private void QueueUpdate()
    {
        if (!IsLoaded || _update?.Status == DispatcherOperationStatus.Pending) return;
        _update = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateVisible));
    }

    private void UpdateVisible()
    {
        if (DataContext is not PdfPageViewModel page || _viewport is null || _viewer is not { SupportsDetail: true } viewer ||
            ActualWidth <= 0 || ActualHeight <= 0) { Reset(); return; }
        if (!ReferenceEquals(page, _page) || _generation != viewer.RenderGeneration)
        {
            Reset();
            _page = page;
            _generation = viewer.RenderGeneration;
        }
        var size = viewer.PageSizes[page.PageIndex];
        double scale = viewer.Zoom * viewer.DpiScale;
        int width = (int)Math.Round(size.Width * scale), height = (int)Math.Round(size.Height * scale);
        if (Math.Max(width, height) <= PdfViewerViewModel.OverviewPixels || width <= 0 || height <= 0) { Reset(); return; }
        _dipX = ActualWidth / width;
        _dipY = ActualHeight / height;
        Point corner = _viewport.TranslatePoint(new Point(), this);
        Point opposite = _viewport.TranslatePoint(new Point(_viewport.ActualWidth, _viewport.ActualHeight), this);
        var visible = Rect.Intersect(new Rect(corner, opposite),
            new Rect(0, 0, ActualWidth, ActualHeight));
        var wanted = new HashSet<SKRectI>();
        if (!visible.IsEmpty && visible.Width > 0 && visible.Height > 0)
        {
            int left = (int)(visible.Left / _dipX) / TileSize * TileSize;
            int top = (int)(visible.Top / _dipY) / TileSize * TileSize;
            for (int y = top; y < Math.Min(height, Math.Ceiling(visible.Bottom / _dipY)); y += TileSize)
            for (int x = left; x < Math.Min(width, Math.Ceiling(visible.Right / _dipX)); x += TileSize)
                wanted.Add(new(x, y, Math.Min(width, x + TileSize), Math.Min(height, y + TileSize)));
        }
        if (_visible.SetEquals(wanted)) return;
        _visible = wanted;
        _pending?.Cancel();
        foreach (var key in _images.Keys.Where(key => !wanted.Contains(key)).ToArray()) _images.Remove(key);
        InvalidateVisual();
        var pending = new CancellationTokenSource();
        _pending = pending;
        _ = LoadAsync(viewer, page.PageIndex, wanted.Where(key => !_images.ContainsKey(key)).ToArray(), pending);
    }

    private async Task LoadAsync(PdfViewerViewModel viewer, int page, SKRectI[] tiles, CancellationTokenSource pending)
    {
        try
        {
            foreach (var tile in tiles)
            {
                var image = await viewer.RenderDetailAsync(page, tile, pending.Token);
                if (pending.IsCancellationRequested || image is null) return;
                _images[tile] = image;
                InvalidateVisual();
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Falha ao ampliar a página {Page}", page + 1); }
        finally
        {
            if (ReferenceEquals(_pending, pending)) _pending = null;
            pending.Dispose();
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        foreach (var (tile, bitmap) in _images)
            context.DrawImage(bitmap, new Rect(tile.Left * _dipX, tile.Top * _dipY, tile.Width * _dipX, tile.Height * _dipY));
    }
}
