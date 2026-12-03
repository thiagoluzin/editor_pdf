using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private sealed record TextBoxResize(Thumb Grip, Image Image, InsertBox Frame, TextObject Block, double Zoom,
        double OriginalWidth, double PageLimit, double StartAlong, int Rotation, long? Version, double X, double Y)
    {
        internal double Width { get; set; } = OriginalWidth;
    }
    private TextBoxResize? _textBoxResize;
    private static double Along(Point point, int angle) => angle switch { 90 => point.Y, 180 => -point.X, 270 => -point.Y, _ => point.X };

    private void TextWidthGripCursor(object sender, QueryCursorEventArgs e)
    {
        if (sender is not Thumb { DataContext: InsertBox frame } || ViewModel is not { } viewer) return;
        e.Cursor = (frame.Angle + viewer.ViewRotation) % 180 == 0 ? Cursors.SizeWE : Cursors.SizeNS;
        e.Handled = true;
    }

    private void StartTextBoxResize(object sender, DragStartedEventArgs e)
    {
        if (sender is not Thumb grip || ViewModel is not { CanResizeTextBox: true, SelectedObject: { } block } viewer ||
            viewer.GetPageModel(block.PageIndex) is not { } model) return;
        var page = viewer.Pages[block.PageIndex];
        if (page.TextBoxFrame is not { } frame || RealizedImage(page) is not { } image) return;
        var bounds = viewer.TextBoxBounds(model, block);
        var limit = frame.Angle switch { 90 => bounds.Top, 180 => bounds.Right, 270 => model.HeightPt - bounds.Bottom, _ => model.WidthPt - bounds.Left };
        _textBoxResize = new(grip, image, frame, block, viewer.Zoom, frame.Width / viewer.Zoom, limit,
            Along(grip.TranslatePoint(new(e.HorizontalOffset, e.VerticalOffset), image), frame.Angle),
            viewer.ViewRotation, viewer.Stack?.CurrentVersion, frame.X, frame.Y);
        PageList.Focus();
        e.Handled = true;
    }

    private void DragTextBoxWidth(object sender, DragDeltaEventArgs e)
    {
        if (_textBoxResize == null) return;
        PreviewTextBoxWidthAt(Mouse.GetPosition(this));
        e.Handled = true;
    }

    internal void PreviewTextBoxWidthAt(Point pointer)
    {
        if (_textBoxResize is not { } drag) return;
        double change = (Along(TranslatePoint(pointer, drag.Image), drag.Frame.Angle) - drag.StartAlong) / drag.Zoom;
        drag.Width = Math.Min(drag.PageLimit, Math.Max(TextInsertionPlanner.MinimumBoxWidthPt, drag.OriginalWidth + change));
        drag.Frame.Width = drag.Width * drag.Zoom;
        if (drag.Frame.Angle == 180) drag.Frame.X = drag.X + (drag.OriginalWidth - drag.Width) * drag.Zoom;
        if (drag.Frame.Angle == 270) drag.Frame.Y = drag.Y + (drag.OriginalWidth - drag.Width) * drag.Zoom;
    }

    private async void FinishTextBoxResize(object sender, DragCompletedEventArgs e)
    {
        if (_textBoxResize is not { } drag) return;
        _textBoxResize = null;
        e.Handled = true;
        if (ViewModel is { } viewer && viewer.SelectedObject == drag.Block && viewer.Zoom == drag.Zoom &&
            viewer.ViewRotation == drag.Rotation && viewer.Stack?.CurrentVersion == drag.Version)
        {
            drag.Frame.Width = drag.OriginalWidth * drag.Zoom;
            drag.Frame.X = drag.X;
            drag.Frame.Y = drag.Y;
            if (!e.Canceled && Math.Abs(drag.Width - drag.OriginalWidth) > .001) await viewer.ResizeSelectedTextBox(drag.Width, null);
        }
    }
}
