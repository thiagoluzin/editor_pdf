using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using SkiaSharp;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task AligningTextWithAChangedVectorUsesTheCurrentDrawingAndSavesBoth() => Sta(async () =>
    {
        using var f = new Fixture();
        const string art = "1 0 0 rg 40 20 30 30 re f BT /F1 14 Tf 110 105 Td (Original) Tj ET";
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 150] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>")),
            (4,B($"<< /Length {art.Length} >>\nstream\n{art}\nendstream")), (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"))
        ]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var page = viewer.GetPageModel(0)!;
        var drawing = Assert.Single(page.VectorPaths);
        var changed = new VectorAppearance(LeftOffset: 8, Fill: new ModelColor(255,0,0,255));
        viewer.Stack!.Push(new PDFStudio.Core.Editing.VectorPathEdit(page, drawing, changed));
        bool selected = false;
        await f.Vm.EditDrawingLayoutAsync("Alinhar", (owner, preview) =>
        {
            selected = true;
            var image = new System.Windows.Media.Imaging.FormatConvertedBitmap(preview.Background, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4];
            image.CopyPixels(new Int32Rect((int)(60d / 200 * image.PixelWidth), (int)(115d / 150 * image.PixelHeight), 1, 1), pixel, 4, 0);
            Assert.Equal(new byte[] {255,0,0,255}, pixel);
            var dialog = new ArrangeObjectsWindow(owner, preview.Background) { Left = -18000, ShowInTaskbar = false };
            dialog.Dispatcher.BeginInvoke(() =>
            {
                dialog.Objects.SelectAll();
                dialog.Operation.SelectedItem = dialog.Operation.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag,"Top"));
                dialog.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (dialog.IsVisible) dialog.Close();
            });
            Assert.True(dialog.ShowDialog(), dialog.Status.Text);
        });
        Assert.True(selected, f.Vm.StatusText);
        var top = page.TextObjects.Single().BoundingBox.Top;
        Assert.Equal(top, drawing.EditedBounds.Top, 3);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(changed, drawing.Appearance);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var reopened = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages[0];
        Assert.Equal(top, reopened.VectorPaths.Single().BoundingBox.Top, 2);
        Assert.Equal(changed.Fill, reopened.VectorPaths.Single().FillColor);
        Assert.Equal("Original", reopened.TextObjects.Single().OriginalText);
    });

    [Theory]
    [InlineData(0)] [InlineData(90)] [InlineData(180)] [InlineData(270)]
    public Task VectorDrawingCanMoveScaleRecolourAndDeleteWithoutChangingTheSharedPage(int rotation) => Sta(async () =>
    {
        using var f = new Fixture();
        const string content = "q 2 0 0 2 10 10 cm 1 0 0 rg 0 0 0 RG 2 w 10 10 20 15 re B " +
            "55 25 m 59 37 68 35 72 25 c 55 25 l f Q BT /F1 13 Tf 70 85 Td (Original) Tj ET";
        byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string Page(int turn) => $"<< /Type /Page /Parent 2 0 R /Contents 5 0 R /Rotate {turn} >>";
        await File.WriteAllBytesAsync(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 250 210] /CropBox [5 6 225 196] /Resources << /Font << /F1 6 0 R >> >> >>")),
            (3, B(Page(rotation))), (4, B(Page(0))), (5, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (6, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"))]));
        await f.Open();
        SKBitmap Render(int index)
        {
            using var doc = new PdfiumDocumentService().Open(f.Source);
            return doc.RenderPage(index, 1);
        }
        using var otherBefore = Render(1);
        var viewer = f.Vm.Viewer!;
        var page = viewer.GetPageModel(0)!;
        Assert.Equal(new ModelBounds(5,6,220,190), page.CropBox);
        using (var picture = Render(0))
        {
            Assert.Equal(picture.Width, page.WidthPt);
            Assert.Equal(picture.Height, page.HeightPt);
            var box = page.TextObjects.Single(t => t.OriginalText == "Original").BoundingBox;
            Assert.Contains(Enumerable.Range((int)box.Left, Math.Max(1,(int)box.Width)), column =>
                Enumerable.Range((int)(page.HeightPt - box.Top), Math.Max(1,(int)box.Height)).Any(row => picture.GetPixel(column,row).Red < 80));
            using var search = new PDFStudio.Analysis.PdfPigTextExtractor(f.Source);
            var text = search.Extract(0);
            Assert.Equal(220, text.PageWidthPt);
            Assert.Equal(190, text.PageHeightPt);
            var word = Assert.Single(text.Words, w => w.Text == "Original");
            var highlight = new PDFStudio.Core.Pdf.PageGeometry(text.PageWidthPt, text.PageHeightPt, rotation, 1).ToPixels(word.Bounds);
            Assert.InRange(box.CenterX, highlight.Left - 1, highlight.Right + 1);
            Assert.InRange(page.HeightPt - box.CenterY, highlight.Top - 1, highlight.Bottom + 1);
        }
        var rectangle = Assert.Single(page.VectorPaths, p => p.IsStroked);
        Assert.NotNull(rectangle.Source);
        Assert.NotNull(Assert.Single(page.VectorPaths, p => p.IsFilled && !p.IsStroked).Source);
        var original = rectangle.BoundingBox;
        async Task Change(bool delete)
        {
            var current = f.Vm.Viewer!;
            var model = current.GetPageModel(0)!;
            var dialog = new VectorDrawingWindow(current, model) { Left = -20000, ShowActivated = false };
            _ = dialog.Dispatcher.BeginInvoke(() =>
            {
                dialog.Drawings.SelectedIndex = Array.FindIndex(model.VectorPaths.Where(v => v.Source != null).ToArray(), v => v.IsStroked);
                if (!delete)
                {
                    dialog.LeftPt.Text = "80"; dialog.TopPt.Text = "80";
                    dialog.WidthScale.Text = "150"; dialog.HeightScale.Text = "80";
                    dialog.FillHex.Text = "#00BB44"; dialog.StrokeHex.Text = "#0000EE";
                }
                (delete ? dialog.DeleteButton : dialog.ApplyButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (dialog.IsVisible) dialog.Close();
            });
            Assert.True(dialog.ShowDialog(), dialog.Status.Text);
            f.Vm.UndoCommand.Execute(null);
            if (!delete) Assert.Equal(VectorAppearance.Original, rectangle.Appearance);
            f.Vm.RedoCommand.Execute(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            Assert.NotNull(await f.Vm.PrepareTextSearchAsync());
        }
        await Change(false);
        var saved = Assert.Single(f.Vm.Viewer!.GetPageModel(0)!.VectorPaths, v => v.IsStroked);
        Assert.Equal(80, saved.BoundingBox.Left, 3);
        Assert.Equal(80, page.HeightPt - saved.BoundingBox.Top, 3);
        Assert.Equal(1.5 * original.Width, saved.BoundingBox.Width, 3);
        Assert.Equal(.8 * original.Height, saved.BoundingBox.Height, 3);
        Assert.Equal(ModelColor.FromRgb(0,187 / 255d,68 / 255d), saved.FillColor);
        Assert.Equal(ModelColor.FromRgb(0,0,238 / 255d), saved.StrokeColor);
        int x = (int)saved.BoundingBox.CenterX, y = (int)(page.HeightPt - saved.BoundingBox.CenterY);
        using (var drawn = Render(0))
        {
            var green = new SKColor(0,187,68);
            var ink = (from row in Enumerable.Range(0, drawn.Height) from col in Enumerable.Range(0, drawn.Width)
                       where drawn.GetPixel(col, row) == green select (col, row)).ToList();
            Assert.NotEmpty(ink);
            Assert.True(drawn.GetPixel(x,y) == green, $"Centro ({x},{y}), bitmap {drawn.Width}×{drawn.Height}, tinta de " +
                $"({ink.Min(p => p.col)},{ink.Min(p => p.row)}) até ({ink.Max(p => p.col)},{ink.Max(p => p.row)}).");
        }
        await Change(true);
        using (var deleted = Render(0)) Assert.Equal(SKColors.White, deleted.GetPixel(x,y));
        using var otherAfter = Render(1);
        Assert.True(otherBefore.GetPixelSpan().SequenceEqual(otherAfter.GetPixelSpan()));
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        Assert.Equal("Original", pdf.GetPage(1).Text);
        Assert.Equal("Original", pdf.GetPage(2).Text);
    });
}
