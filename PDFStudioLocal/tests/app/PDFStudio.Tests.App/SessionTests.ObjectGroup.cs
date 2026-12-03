using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(90, true)]
    public Task PickPaintedDrawingOrTextThroughItsHoleAndSaveTheMove(int rotation, bool coverText) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        static byte[] Stream(string operators, string attributes = "") =>
            B($"<< {attributes} /Length {operators.Length} >>\nstream\n{operators}\nendstream");
        const string label = "BT /F 14 Tf 55 106 Td (Etiqueta) Tj ET";
        // A frame around the label, a dashed line and a curved closed shape with an even-odd hole.
        const string art = "2 w 30 75 120 65 re S q [8 14] 0 d 35 45 m 130 45 l S Q " +
            "55 95 m 55 140 115 140 115 95 c 115 78 55 78 55 95 c h 76 101 18 19 re f*";
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 220 190] /CropBox [11 13 209 183] /Rotate {rotation} " +
                 $"/Contents [{(coverText ? "4 0 R 5 0 R" : "5 0 R 4 0 R")}] /Resources << /Font << /F 6 0 R >> /XObject << /Art 7 0 R >> >> >>")),
            (4,Stream(label)), (5,Stream("/Art Do")), (6,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (7,Stream(art, "/Type /XObject /Subtype /Form /BBox [10 10 190 175] /Resources << >>"))]);
        await File.WriteAllBytesAsync(f.Source, source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Width = 600, Height = 480, Left = -18000, ShowInTaskbar = false };
        try
        {
            window.Show();
            viewer.SetZoom(1.5);
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            var page = viewer.GetPageModel(0)!;
            Assert.True(page.DisplayToPage.TryInvert(out var display));
            Point At(double x, double y)
            {
                var p = display.Transform(x, y);
                return new(p.X * viewer.Zoom, (page.HeightPt - p.Y) * viewer.Zoom);
            }
            var dialog = new PDFStudio.App.VectorDrawingWindow(viewer, page);
            int Drawing(double x, double y)
            {
                Point p = At(x, y);
                return dialog.DrawingAt(new Point(p.X / viewer.Zoom, p.Y / viewer.Zoom));
            }
            Assert.Equal(-1, Drawing(85, 111));  // hole
            Assert.Equal(-1, Drawing(40, 90));   // blank inside the frame
            Assert.Equal(-1, Drawing(56, 127));  // outside the curve but inside its bounds
            Assert.Equal(0, Drawing(30, 100));
            Assert.Equal(1, Drawing(39, 45));
            Assert.Equal(-1, Drawing(50, 45));   // gap between dashes
            Assert.Equal(2, Drawing(67, 111));
            dialog.Close();
            Assert.False(panel.PickObjectGroup(image, At(40, 90), toggle: false));
            Assert.False(panel.PickObjectGroup(image, At(85, 111), toggle: false));
            Assert.Equal(coverText, panel.PickObjectGroup(image, At(67, 111), toggle: false));
            if (coverText) panel.FinishObjectGroup(false);
            var text = Assert.Single(page.TextObjects);
            var textBounds = text.BoundingBox;
            var frame = page.VectorPaths[0].EditedBounds;
            var grab = At(30, 100);
            Assert.True(panel.PickObjectGroup(image, grab, toggle: false));
            panel.PreviewObjectGroup(At(125, 100));
            panel.FinishObjectGroup(true);
            Assert.Equal(frame, page.VectorPaths[0].EditedBounds);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Contains("recorte", viewer.EditMessage);
            Assert.True(panel.PickObjectGroup(image, grab, toggle: false));
            panel.PreviewObjectGroup(grab + new Vector(12 * viewer.Zoom, 7 * viewer.Zoom));
            panel.FinishObjectGroup(true);
            Assert.Equal(frame.Offset(12, -7), page.VectorPaths[0].EditedBounds);
            Assert.Equal(textBounds, text.BoundingBox);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0];
            Assert.Equal(frame.Offset(12, -7), saved.VectorPaths[0].BoundingBox);
            Assert.Equal(textBounds, Assert.Single(saved.TextObjects).BoundingBox);
            Assert.Equal("Etiqueta", saved.TextObjects[0].CurrentText);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(0, 0, 1, -10)]
    [InlineData(90, 90, 10, 1)]
    [InlineData(0, 180, -1, 10)]
    [InlineData(90, 270, -10, -1)]
    public Task DraggingTextImageAndDrawingTogetherPreservesFontAndSpacingAfterSave(int rotation, int viewAngle,
        int keyboardX, int keyboardY) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        static byte[] Stream(string value) => B($"<< /Length {value.Length} >>\nstream\n{value}\nendstream");
        string content = "0 0 1 rg 48 42 21 18 re f q 18 0 0 13 100 96 cm /I Do Q " +
            "BT /F 15 Tf 36 147 Td (Grupo) Tj 128 1 Td (Vizinho) Tj ET";
        byte[] source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 250 220] /CropBox [10 12 240 210] " +
                "/Resources << /Font << /F 5 0 R >> /XObject << /I 6 0 R >> >> >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /Rotate {rotation} /Contents 7 0 R >>")),
            (4,B($"<< /Type /Page /Parent 2 0 R /Rotate {rotation} /Contents 8 0 R >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Times-BoldItalic >>")),
            (6,B("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length 7 >>\nstream\nff0000>\nendstream")),
            (7,Stream(content)), (8,Stream(content))]);
        await File.WriteAllBytesAsync(f.Source, source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Width = 620, Height = 510, Left = -18000, ShowInTaskbar = false };
        static ModelBounds[] Bounds(PageModel page) => [
            page.TextObjects.Single(t => t.CurrentText == "Grupo").BoundingBox,
            page.ImageObjects.Single().CurrentBounds, page.VectorPaths.Single().EditedBounds,
            page.TextObjects.Single(t => t.CurrentText == "Vizinho").BoundingBox];
        try
        {
            window.Show();
            viewer.ViewRotation = viewAngle;
            viewer.SetZoom(1.5);
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage" && ((PdfPageViewModel)i.DataContext).PageIndex == 0);
            var page = viewer.GetPageModel(0)!;
            var before = Bounds(page);
            Point Center(int i) => new(before[i].CenterX * viewer.Zoom, (page.HeightPt - before[i].CenterY) * viewer.Zoom);
            foreach (int i in new[] { 0, 1, 2 }) Assert.True(panel.PickObjectGroup(image, Center(i), toggle: true));
            Assert.True(panel.GroupKey(Key.Right, ModifierKeys.None));
            Assert.True(panel.GroupKey(Key.Down, ModifierKeys.Shift));
            for (int i = 0; i < 3; i++)
                Assert.Equal(before[i].Offset(keyboardX, keyboardY), Bounds(page)[i]);
            Assert.Equal(before[3], Bounds(page)[3]);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(before, Bounds(page));
            foreach (int i in new[] { 0, 1, 2 }) Assert.True(panel.PickObjectGroup(image, Center(i), toggle: true));
            var selection = panel.SelectedLayoutObjectIds();
            int preselected = 0;
            bool outsideBlocked = false, applied = false;
            await f.Vm.EditDrawingLayoutAsync("Mover por distância", (owner, preview) =>
            {
                var arrange = new PDFStudio.App.ArrangeObjectsWindow(owner, preview.Background, selection)
                    { Left = -18000, ShowInTaskbar = false };
                arrange.Dispatcher.BeginInvoke(() =>
                {
                    preselected = arrange.Objects.SelectedItems.Count;
                    arrange.Operation.SelectedItem = arrange.Operation.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, "Move"));
                    arrange.MoveRight.Text = "9999";
                    outsideBlocked = !arrange.ApplyButton.IsEnabled;
                    arrange.MoveRight.Text = (-4.5).ToString(System.Globalization.CultureInfo.CurrentCulture);
                    arrange.MoveDown.Text = "3";
                    if (arrange.ApplyButton.IsEnabled) arrange.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (arrange.IsVisible) arrange.Close();
                });
                applied = arrange.ShowDialog() == true;
            });
            Assert.Equal(3, preselected);
            Assert.True(outsideBlocked);
            Assert.True(applied);
            for (int i = 0; i < 3; i++) Assert.Equal(before[i].Offset(-4.5, -3), Bounds(page)[i]);
            Assert.Equal(before[3], Bounds(page)[3]);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(before, Bounds(page));
            foreach (int i in new[] { 0, 1, 2 }) Assert.True(panel.PickObjectGroup(image, Center(i), toggle: true));
            Point grab = Center(1);
            var drop = grab + new Vector(17 * viewer.Zoom, 9 * viewer.Zoom);
            Assert.True(panel.PickObjectGroup(image, grab, toggle: false));
            panel.PreviewObjectGroup(drop);
            panel.FinishObjectGroup(false);
            Assert.Equal(before, Bounds(page));
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.True(panel.PickObjectGroup(image, grab, toggle: false));
            panel.PreviewObjectGroup(drop);
            panel.FinishObjectGroup(true);
            var moved = Bounds(page);
            for (int i = 0; i < 3; i++) Assert.Equal(before[i].Offset(17, -9), moved[i]);
            Assert.Equal(before[3], moved[3]);
            Assert.Equal(source, File.ReadAllBytes(f.Source));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(before, Bounds(viewer.GetPageModel(0)!));
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var reopened = new PdfAnalyzer().Analyze(f.Source);
            for (int n = 0; n < 2; n++)
            {
                var actual = Bounds(reopened.Pages[n]);
                var expected = n == 0 ? moved : before;
                for (int i = 0; i < expected.Length; i++)
                {
                    Assert.Equal(expected[i].Left, actual[i].Left, tolerance: 0.001);
                    Assert.Equal(expected[i].Top, actual[i].Top, tolerance: 0.001);
                    Assert.Equal(expected[i].Width, actual[i].Width, tolerance: 0.001);
                    Assert.Equal(expected[i].Height, actual[i].Height, tolerance: 0.001);
                }
            }
            using var pdf = PdfDocument.Open(f.Source);
            Assert.All(pdf.GetPage(1).Letters, l => Assert.Equal("Times-BoldItalic", l.FontName));
            using var rendered = new PdfiumDocumentService().Open(f.Source);
            using var changedPage = rendered.RenderPage(0, 2);
            using var untouchedPage = rendered.RenderPage(1, 2);
            SKColor Pixel(SKBitmap bitmap, ModelBounds bounds) => bitmap.GetPixel((int)(bounds.CenterX * 2),
                (int)((page.HeightPt - bounds.CenterY) * 2));
            foreach (var (index, color) in new[] { (1, SKColors.Red), (2, SKColors.Blue) })
            {
                Assert.Equal(color, Pixel(changedPage, moved[index]));
                Assert.Equal(SKColors.White, Pixel(changedPage, before[index]));
                Assert.Equal(color, Pixel(untouchedPage, before[index]));
            }
        }
        finally { window.Close(); }
    });
}
