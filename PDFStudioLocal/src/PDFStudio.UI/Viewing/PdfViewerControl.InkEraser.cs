using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private bool _inkEraserArmed;
    private InkEraseGesture? _inkGesture;
    private Image? _inkImage;
    private PdfPageViewModel? _inkSurface;
    private long _inkVersion;

    public void ToggleInkEraser()
    {
        if (_inkEraserArmed) { CancelInkEraser(); return; }
        if (ViewModel is not { IsRestrictedReadOnly: false, Stack: not null, ShowComments: true } viewer || !viewer.CommitPendingText()) return;
        DismissAnnotationTools();
        CancelAreaZoom();
        viewer.IsEditMode = viewer.IsInsertMode = viewer.IsImageInsertMode = false;
        viewer.UseHandTool = false;
        _inkEraserArmed = true;
        PageList.Cursor = Cursors.Pen;
        PageList.ForceCursor = true;
        InkEraserHint.Visibility = Visibility.Visible;
        PageList.Focus();
    }

    internal bool BeginInkErase(Image image, Point local)
    {
        if (!_inkEraserArmed || ViewModel is not { Stack: { } stack } viewer ||
            image.DataContext is not PdfPageViewModel surface || viewer.GetPageModel(surface.PageIndex) is not { } model) return false;
        _inkVersion = stack.CurrentVersion;
        _inkGesture = new(model, new(local.X / viewer.Zoom, model.HeightPt - local.Y / viewer.Zoom));
        _inkImage = image;
        _inkSurface = surface;
        SweepInk(local);
        return true;
    }

    internal void SweepInk(Point local)
    {
        if (_inkGesture is not { } gesture || ViewModel is not { } viewer || _inkImage?.DataContext is not PdfPageViewModel surface) return;
        if (surface.PageIndex != gesture.Page.PageIndex) { CancelInkEraser(); return; }
        var zoom = viewer.Zoom;
        var height = gesture.Page.HeightPt;
        if (!gesture.Sweep(new(local.X / zoom, height - local.Y / zoom), 5 / zoom)) return;
        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            Point OnPage(ModelPoint p) => new(p.X * zoom, (height - p.Y) * zoom);
            foreach (var stroke in gesture.Touched)
            {
                path.BeginFigure(OnPage(stroke[0]), false, false);
                if (stroke.Count == 1) path.LineTo(OnPage(stroke[0]), true, false);
                else foreach (var p in stroke.Skip(1)) path.LineTo(OnPage(p), true, false);
            }
        }
        outline.Freeze();
        surface.ErasingStrokes = outline;
    }

    internal bool EndInkErase(bool apply)
    {
        var gesture = _inkGesture;
        _inkGesture = null;
        if (_inkSurface != null) _inkSurface.ErasingStrokes = null;
        _inkSurface = null;
        _inkImage = null;
        if (gesture != null && Mouse.Captured == PageList) PageList.ReleaseMouseCapture();
        return apply && gesture != null && ViewModel is { Stack: { } stack } viewer && _inkVersion == stack.CurrentVersion &&
            viewer.ApplyInkEraser(gesture);
    }

    private void CancelInkEraser()
    {
        if (!_inkEraserArmed) return;
        EndInkErase(false);
        _inkEraserArmed = false;
        InkEraserHint.Visibility = Visibility.Collapsed;
        PageList.ClearValue(CursorProperty);
        PageList.ClearValue(ForceCursorProperty);
    }
}
