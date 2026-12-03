using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using PDFStudio.ScannedEdit;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private ScanMoveAdorner? _scanDrag;

    internal bool PressScannedLine(Image image, Point pointer, int clickCount)
    {
        if (ViewModel is not { IsEditMode: true, ScannedRegions: { } panel } ||
            image.DataContext is not PdfPageViewModel page || image.ActualWidth <= 0 || image.ActualHeight <= 0) return false;
        var start = new Point(pointer.X / image.ActualWidth, pointer.Y / image.ActualHeight);
        var region = panel.PickRegion(page.PageIndex, start.X, start.Y);
        if (region == null) return false;
        if (clickCount >= 2)
        {
            new ScannedLineWindow(panel) { Owner = Window.GetWindow(this) }.ShowDialog();
            return true;
        }
        _scanDrag = new(image, start, region, panel) { IsHitTestVisible = false };
        AdornerLayer.GetAdornerLayer(image)?.Add(_scanDrag);
        return true;
    }

    private void UpdateScanDrag(Point pointer)
    {
        if (_scanDrag is not { } drag) return;
        var image = drag.Image;
        if (image.ActualWidth <= 0 || image.ActualHeight <= 0) return;
        var dx = pointer.X - drag.Start.X * image.ActualWidth;
        var dy = pointer.Y - drag.Start.Y * image.ActualHeight;
        if (!drag.Moving && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance) return;
        var region = drag.Region;
        var bounds = region.Bounds;
        drag.Moving = true;
        drag.X = Math.Clamp((int)Math.Round(dx * region.Image.WidthInSamples / image.ActualWidth), -bounds.Left, region.Image.WidthInSamples - bounds.Right);
        drag.Y = Math.Clamp((int)Math.Round(dy * region.Image.HeightInSamples / image.ActualHeight), -bounds.Top, region.Image.HeightInSamples - bounds.Bottom);
        PageList.Cursor = Cursors.SizeAll;
        drag.InvalidateVisual();
    }

    private void EndScanDrag()
    {
        if (_scanDrag is not { } drag) return;
        _scanDrag = null;
        AdornerLayer.GetAdornerLayer(drag.Image)?.Remove(drag);
        if (Mouse.Captured == PageList) PageList.ReleaseMouseCapture();
        PageList.ClearValue(CursorProperty);
    }

    internal async Task FinishScanDragAsync(Point pointer)
    {
        if (_scanDrag is not { } drag) return;
        UpdateScanDrag(pointer);
        EndScanDrag();
        if (drag.Moving && ViewModel?.IsEditMode == true) await drag.Panel.MovePickedRegionAsync(drag.Region, drag.X, drag.Y);
    }

    private sealed class ScanMoveAdorner(Image image, Point start, ScannedEditRegion region, ScannedRegionPanelViewModel panel) : Adorner(image)
    {
        public Image Image => image;
        public Point Start => start;
        public ScannedEditRegion Region => region;
        public ScannedRegionPanelViewModel Panel => panel;
        public bool Moving { get; set; }
        public int X { get; set; }
        public int Y { get; set; }

        protected override void OnRender(DrawingContext drawing)
        {
            var b = region.Bounds;
            double sx = image.ActualWidth / region.Image.WidthInSamples, sy = image.ActualHeight / region.Image.HeightInSamples;
            var target = new Rect((b.X + X) * sx, (b.Y + Y) * sy, b.Width * sx, b.Height * sy);
            Brush? brush = Moving && image.Source != null ? new ImageBrush(image.Source) {
                Viewbox = new Rect((double)b.X / region.Image.WidthInSamples, (double)b.Y / region.Image.HeightInSamples,
                    (double)b.Width / region.Image.WidthInSamples, (double)b.Height / region.Image.HeightInSamples), Stretch = Stretch.Fill } : null;
            drawing.DrawRectangle(brush, new Pen(Brushes.DodgerBlue, 1.5), target);
        }
    }
}
