using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private bool _areaZoomArmed;
    private Image? _zoomImage;
    private Point _zoomStart;
    private bool _dynamicZoom;
    private Point _zoomOrigin, _zoomFraction, _lastZoomPoint;
    private double _startingScale;
    private PdfViewerViewModel? _dragZoomOwner;
    private PdfPageViewModel? _dragZoomPage;
    private DispatcherOperation? _pendingDragZoom;

    public void ArmAreaZoom(bool dynamicZoom = false)
    {
        if (ViewModel is not { } viewer || !viewer.CommitPendingText()) return;
        DismissAnnotationTools();
        CancelInkEraser();
        CancelAreaZoom();
        _areaZoomArmed = true;
        _dynamicZoom = dynamicZoom;
        PageList.Cursor = dynamicZoom ? Cursors.SizeNS : Cursors.Cross;
        PageList.ForceCursor = true;
        PageList.Focus();
    }

    internal void BeginAreaZoom(Image image, Point start)
    {
        if (!_areaZoomArmed) return;
        _zoomImage = image;
        _zoomStart = start;
        if (_dynamicZoom && ViewModel is { } viewer && image.DataContext is PdfPageViewModel page && image.ActualWidth > 0 && image.ActualHeight > 0)
        {
            _dragZoomOwner = viewer;
            _dragZoomPage = page;
            _zoomOrigin = image.TranslatePoint(start, this);
            _zoomFraction = new(start.X / image.ActualWidth, start.Y / image.ActualHeight);
            _startingScale = viewer.Zoom;
        }
        else DrawAreaZoom(start);
    }

    private void QueueDragZoom(Point point)
    {
        _lastZoomPoint = point;
        _pendingDragZoom ??= Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _pendingDragZoom = null;
            UpdateDragZoom(_lastZoomPoint);
        });
    }

    internal void UpdateDragZoom(Point point)
    {
        if (_dragZoomOwner is not { } viewer || _dragZoomPage is not { } page || ScrollViewer is not { } scroll) return;
        double factor = Math.Pow(2, Math.Clamp((_zoomOrigin.Y - point.Y) / 120, -12, 12));
        ZoomPageAt(_zoomOrigin, _startingScale * factor, viewer, page, scroll, _zoomFraction.X, _zoomFraction.Y, true);
    }

    internal void FinishDragZoom(Point point)
    {
        UpdateDragZoom(point);
        _dragZoomOwner?.EndDragZoom(true);
        _dragZoomOwner = null;
        CancelAreaZoom();
    }

    private Rect ZoomBounds(Image image, Point end) => new(_zoomStart,
        new Point(Math.Clamp(end.X, 0, image.ActualWidth), Math.Clamp(end.Y, 0, image.ActualHeight)));

    internal void DrawAreaZoom(Point end)
    {
        if (_zoomImage is not { } image) return;
        var box = image.TransformToAncestor(this).TransformBounds(ZoomBounds(image, end));
        Canvas.SetLeft(AreaZoomOutline, box.Left);
        Canvas.SetTop(AreaZoomOutline, box.Top);
        AreaZoomOutline.Width = box.Width;
        AreaZoomOutline.Height = box.Height;
        AreaZoomOutline.Visibility = Visibility.Visible;
    }

    internal void CancelAreaZoom()
    {
        if (!_areaZoomArmed) return;
        _areaZoomArmed = false;
        _pendingDragZoom?.Abort();
        _pendingDragZoom = null;
        _dragZoomOwner?.EndDragZoom(false);
        _dragZoomOwner = null;
        _dynamicZoom = false;
        _dragZoomPage = null;
        _zoomImage = null;
        AreaZoomOutline.Visibility = Visibility.Collapsed;
        PageList.ClearValue(CursorProperty);
        PageList.ClearValue(ForceCursorProperty);
        if (Mouse.Captured == PageList) PageList.ReleaseMouseCapture();
    }

    internal void FinishAreaZoom(Point end)
    {
        if (_zoomImage is not { DataContext: PdfPageViewModel page } image) return;
        var box = ZoomBounds(image, end);
        double w = image.ActualWidth, h = image.ActualHeight;
        CancelAreaZoom();
        if (w <= 0 || h <= 0 || box.Width < SystemParameters.MinimumHorizontalDragDistance ||
            box.Height < SystemParameters.MinimumVerticalDragDistance) return;
        ViewModel?.FollowDestination(new(page.PageIndex, 5, box.Left / w, box.Top / h,
            RegionWidth: box.Width / w, RegionHeight: box.Height / h));
    }
}
