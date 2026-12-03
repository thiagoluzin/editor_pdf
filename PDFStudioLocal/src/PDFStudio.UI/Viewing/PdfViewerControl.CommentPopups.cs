using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private sealed record CommentPopupDrag(
        CommentPopupOverlay Overlay,
        PageModel Page,
        PdfViewerViewModel Viewer,
        Canvas Layer,
        double Zoom,
        ModelBounds StartBounds,
        Point StartPointer)
    {
        public Vector AccumulatedDipDelta { get; set; }
    }

    private CommentPopupDrag? _popupDrag;

    private static Canvas? FindPopupCanvas(DependencyObject? element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is Canvas canvas && canvas.TemplatedParent is ItemsPresenter) return canvas;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void CloseCommentPopupClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CommentPopupOverlay overlay } && ViewModel is { } viewer)
        {
            viewer.CloseCommentPopup(overlay.Item);
            e.Handled = true;
        }
    }

    private void StartCommentPopupDrag(object sender, DragStartedEventArgs e)
    {
        if (sender is not Thumb { DataContext: CommentPopupOverlay overlay } thumb ||
            ViewModel is not { IsRestrictedReadOnly: false, Stack: not null } viewer ||
            !overlay.CanMove ||
            viewer.GetPageModel(overlay.PageIndex) is not { } page ||
            FindPopupCanvas(thumb) is not { } layer)
        {
            e.Handled = true;
            return;
        }

        _popupDrag = new CommentPopupDrag(
            overlay,
            page,
            viewer,
            layer,
            viewer.Zoom,
            overlay.CurrentPopupBounds,
            Mouse.GetPosition(layer));
        e.Handled = true;
    }

    private void DragCommentPopupDelta(object sender, DragDeltaEventArgs e)
    {
        if (_popupDrag is not { } drag) return;
        Vector delta;
        if (Mouse.LeftButton == MouseButtonState.Pressed)
        {
            delta = Mouse.GetPosition(drag.Layer) - drag.StartPointer;
        }
        else
        {
            drag.AccumulatedDipDelta += new Vector(e.HorizontalChange, e.VerticalChange);
            delta = drag.AccumulatedDipDelta;
        }

        var preview = PreviewMovedPopupBounds(drag, delta);
        drag.Overlay.UpdateGeometry(drag.Page.HeightPt, drag.Zoom, preview, drag.Viewer.ShowConnectorLines);
        e.Handled = true;
    }

    private void FinishCommentPopupDrag(object sender, DragCompletedEventArgs e)
    {
        if (_popupDrag is not { } drag) return;
        _popupDrag = null;
        e.Handled = true;

        if (!ReferenceEquals(ViewModel, drag.Viewer) || drag.Viewer.Zoom != drag.Zoom)
        {
            return;
        }

        if (e.Canceled)
        {
            drag.Overlay.UpdateGeometry(drag.Page.HeightPt, drag.Zoom, drag.StartBounds, drag.Viewer.ShowConnectorLines);
            return;
        }

        Vector delta = drag.AccumulatedDipDelta != default
            ? drag.AccumulatedDipDelta
            : Mouse.GetPosition(drag.Layer) - drag.StartPointer;

        var target = PreviewMovedPopupBounds(drag, delta);
        if (target != drag.StartBounds)
        {
            drag.Viewer.MoveCommentPopup(drag.Overlay.Item, target);
        }
        else
        {
            drag.Overlay.UpdateGeometry(drag.Page.HeightPt, drag.Zoom, drag.StartBounds, drag.Viewer.ShowConnectorLines);
        }
    }

    private static ModelBounds PreviewMovedPopupBounds(CommentPopupDrag drag, Vector dipDelta)
    {
        double dxPt = dipDelta.X / drag.Zoom;
        double dyPt = -dipDelta.Y / drag.Zoom;
        return PdfViewerViewModel.ClampPopupBounds(drag.Page, drag.StartBounds.Offset(dxPt, dyPt));
    }

    internal bool DragCommentPopup(PdfAnnotationItem item, Vector pageDeltaPt)
    {
        if (ViewModel is not { } viewer || viewer.GetPageModel(item.PageIndex) is not { } page ||
            !viewer.IsCommentPopupOpen(item))
        {
            return false;
        }

        var current = PdfViewerViewModel.EffectivePopupBounds(page, item);
        var moved = PdfViewerViewModel.ClampPopupBounds(page, current.Offset(pageDeltaPt.X, pageDeltaPt.Y));
        return viewer.MoveCommentPopup(item, moved);
    }
}
