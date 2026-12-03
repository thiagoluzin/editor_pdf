using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.ScannedEdit;
using PDFStudio.UI.Viewing;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task ConvertingAScanAfterRotatingKeepsTheCorrectedLabelOverItsInk(int quarterTurns) => Sta(async () =>
    {
        using var f = new Fixture();
        using var scan = S20Support.Desenhar([new("TOTAL 1200", 70, 280, 42)]);
        string raw = Path.Combine(f.Folder, "imagem.pdf"), tagged = Path.Combine(f.Folder, "ocr.pdf");
        S20Support.EscreverPdf(scan, raw);
        var line = S20Support.Linha("p0/o0", "TOTAL 1200", S20Support.TintaNaFaixa(scan, 225, 295), 280, 42,
            familia: "Courier New", cor: new ModelColor(255, 30, 55, 80));
        var writer = new IncrementalPatchWriter();
        writer.ApplySearchableLayer(raw, tagged, [SearchableTextLayerBuilder.FromOcr(S20Support.Pagina(line), 300, 400,
            new Dictionary<string, string> { [line.Id] = "TOTAL 4200" })]);
        var sequence = new PageSequence(1);
        sequence.ApplyRotate([sequence.All[0].Id], quarterTurns);
        writer.Apply(tagged, f.Source, [], sequence);
        await f.Open();
        var hidden = Assert.Single(f.Vm.Viewer!.GetPageModel(0)!.TextObjects);
        var previous = hidden.BoundingBox;
        await f.Vm.ConvertScannedPageCommand.ExecuteAsync(null);
        Assert.Contains("convertida", f.Vm.StatusText + " " + f.Dialogs.LastMessage);
        await f.WaitForAnalysis();
        var current = Assert.Single(f.Vm.Viewer!.GetPageModel(0)!.TextObjects);
        Assert.True(current.IsNativelyEditable && current.CanMove && !current.IsInvisible);
        Assert.Equal("TOTAL 4200", current.CurrentText);
        Assert.Contains("Courier", current.Font!.BaseFont, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(line.Color, current.FillColor);
        Assert.InRange(Math.Abs(current.BoundingBox.CenterX - previous.CenterX), 0, 8);
        Assert.InRange(Math.Abs(current.BoundingBox.CenterY - previous.CenterY), 0, 8);
    }, TimeSpan.FromMinutes(2));

    [Fact]
    public Task ConvertingAScanOnAnUnsavedDuplicatePreservesTheFirstPageAndSupportsUndo() => Sta(async () =>
    {
        using var f = new Fixture();
        using var scan = S20Support.Desenhar([new("TOTAL 1200", 70, 280, 42)]);
        S20Support.EscreverPdf(scan, f.Source);
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        var sourceImage = Assert.Single(f.Vm.Viewer!.GetPageModel(0)!.ImageObjects);
        var originalPixels = ImageExtractor.Plan(f.Source, sourceImage).Bytes;
        f.Vm.Thumbnails!.SelectedIndex = 0;
        f.Vm.Thumbnails.DuplicateCommand.Execute(null);
        f.Vm.Thumbnails.SelectedIndex = 1;
        await f.Vm.ConvertScannedPageCommand.ExecuteAsync(null);
        Assert.Contains("Página 2 convertida", f.Vm.StatusText + " " + f.Dialogs.LastMessage);
        await f.WaitForAnalysis();
        void CheckConverted()
        {
            var viewer = f.Vm.Viewer!;
            var first = viewer.GetPageModel(0)!;
            Assert.Empty(first.TextObjects);
            Assert.Equal(originalPixels, ImageExtractor.Plan(viewer.SourcePath, Assert.Single(first.ImageObjects)).Bytes);
            Assert.Equal("TOTAL 1200", Assert.Single(viewer.GetPageModel(1)!.TextObjects).CurrentText);
        }
        CheckConverted();
        await f.Vm.UndoCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        var undone = new PdfAnalyzer().Analyze(f.Vm.Viewer!.SourcePath);
        Assert.Equal(2, undone.Pages.Count);
        Assert.All(undone.Pages, p => Assert.Empty(p.TextObjects));
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        CheckConverted();
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    }, TimeSpan.FromMinutes(2));

    [Theory]
    [InlineData("image")]
    [InlineData("masked")]
    [InlineData("transparent-text")]
    [InlineData("corrected")]
    [InlineData("foreign")]
    [InlineData("partial")]
    public Task ConvertingAScanProducesVisibleMovableTextAndAnIndependentImage(string kind) => Sta(async () =>
    {
        using var f = new Fixture();
        using var scan = S20Support.Desenhar([new("TOTAL 1200", 70, 280, 42)], corTinta: new SKColor(30, 55, 80));
        using (var canvas = new SKCanvas(scan))
        using (var paint = new SKPaint { Color = new SKColor(225, 83, 10) })
            canvas.DrawRect(new SKRect(405, 540, 530, 640), paint);
        var beforePdf = Path.Combine(f.Folder, "imagem.pdf");
        S20Support.EscreverPdf(scan, beforePdf);
        var line = S20Support.Linha("p0/o0", "TOTAL 1200", S20Support.TintaNaFaixa(scan, 225, 295), 280, 42,
            familia: "Courier New", cor: new ModelColor(255, 30, 55, 80));
        if (kind is "masked" or "transparent-text")
        {
            var bgra = scan.GetPixelSpan().ToArray();
            var target = kind == "masked" ? SKRectI.Create(435, 565, 50, 50) : SKRectI.Create(80, 254, 20, 12);
            for (int y = target.Top; y < target.Bottom; y++)
                for (int x = target.Left; x < target.Right; x++) bgra[y * scan.RowBytes + x * 4 + 3] = 128;
            var masked = ImageStreamBuilder.ConvertBgra(bgra, scan.Width, scan.Height, PdfDeviceColorSpace.DeviceRGB);
            var image = Assert.Single(new PdfAnalyzer().Analyze(beforePdf).Pages[0].ImageObjects);
            new IncrementalPatchWriter().ApplyScannedEdit(beforePdf, f.Source,
                [new ScannedEditPatch(0, [new(image, masked)], [])]);
        }
        else if (kind == "image") File.Copy(beforePdf, f.Source, true);
        else
        {
            if (kind == "partial")
            {
                var occupied = Enumerable.Range((int)line.X, (int)line.Width)
                    .Where(x => Enumerable.Range(225, 70).Any(y => scan.GetPixel(x, y).Red < 100)).ToArray();
                int digitsLeft = occupied.Zip(occupied.Skip(1)).MaxBy(g => g.Second - g.First).Second;
                line = S20Support.Linha("p0/o0", "1200", (digitsLeft, line.Y, line.X + line.Width - digitsLeft, line.Height), 280, 42);
            }
            var hidden = SearchableTextLayerBuilder.FromOcr(S20Support.Pagina(line), 300, 400,
                new Dictionary<string, string> { [line.Id] = kind == "partial" ? "4200" : "TOTAL 4200" });
            new IncrementalPatchWriter().ApplySearchableLayer(beforePdf, f.Source, [hidden]);
            if (kind is "foreign" or "partial")
            {
                var bytes = File.ReadAllBytes(f.Source);
                int index = bytes.AsSpan().IndexOf("%PDFStudio-OCR-Layer"u8);
                Assert.True(index >= 0);
                bytes[index + 1] = (byte)'x';
                File.WriteAllBytes(f.Source, bytes);
            }
        }
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        Assert.True(f.Vm.ConvertScannedPageCommand.CanExecute(null));
        await f.Vm.ConvertScannedPageCommand.ExecuteAsync(null);
        if (kind == "transparent-text")
        {
            Assert.Contains("área transparente", f.Dialogs.LastMessage + " " + f.Vm.StatusText);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Empty(f.Vm.Viewer!.GetPageModel(0)!.TextObjects);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            return;
        }
        Assert.Contains("convertida", f.Vm.StatusText + " " + f.Dialogs.LastMessage);
        await f.WaitForAnalysis();
        var viewer = f.Vm.Viewer!;
        var page = viewer.GetPageModel(0)!;
        var text = Assert.Single(page.TextObjects, t => !t.IsInvisible);
        Assert.Equal(kind is "image" or "masked" ? "TOTAL 1200" : "TOTAL 4200", text.CurrentText);
        Assert.True(text.IsNativelyEditable && text.CanMove);
        if (kind == "corrected")
        {
            Assert.Contains("Courier", text.Font!.BaseFont, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(line.Color, text.FillColor);
        }
        Assert.Equal(2, page.ImageObjects.Count);
        var img = Assert.Single(page.ImageObjects, i => i.WidthInSamples == scan.Width);
        var figure = Assert.Single(page.ImageObjects, i => i != img);
        Assert.True(img.CanReplaceInPlace);
        using (var clean = SKBitmap.Decode(ImageExtractor.Plan(viewer.SourcePath, img).Bytes))
        {
            Assert.Equal(SKColors.White, clean.GetPixel(450, 590));
            int dark = 0;
            for (int y = 225; y <= 294; y++)
                for (int x = 68; x < 330; x++) if (clean.GetPixel(x, y).Red < 160) dark++;
            Assert.True(dark < 10, $"Tinta residual no fundo: {dark}");
        }
        if (kind == "masked")
        {
            using var sourcePixels = PdfiumDocumentService.ReadImagePixels(f.Source, 1, 0);
            using var movedPixels = PdfiumDocumentService.ReadImagePixels(viewer.SourcePath, 1, figure.ImageIndex);
            var originalColor = sourcePixels.GetPixel(450, 590);
            Assert.Equal(128, originalColor.Alpha);
            Assert.Equal(originalColor, movedPixels.GetPixel(movedPixels.Width / 2, movedPixels.Height / 2));
        }
        else
        {
            using var figurePixels = SKBitmap.Decode(ImageExtractor.Plan(viewer.SourcePath, figure).Bytes);
            Assert.Equal(scan.GetPixel(450, 590), figurePixels.GetPixel(figurePixels.Width / 2, figurePixels.Height / 2));
        }
        viewer.SetZoom(1);
        var figureBox = figure.CurrentBounds;
        Assert.Same(figure, viewer.SelectImageAt(0, figureBox.CenterX, page.HeightPt - figureBox.CenterY));
        Assert.True(viewer.NudgeSelectedObject(10, 0));
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
        viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        Assert.IsType<InlineTextEdit>(viewer.TextDraft).Text = "TOTAL 900";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        viewer.SelectObjectAt(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        viewer.TextLeftPt = "55"; viewer.TextTopPt = "66";
        await viewer.PositionSelectedTextCommand.ExecuteAsync(null);
        f.Dialogs.Destination = Path.Combine(f.Folder, "editavel.pdf");
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        Assert.True(File.Exists(f.Dialogs.Destination), f.Dialogs.LastMessage ?? f.Vm.StatusText);
        using var saved = PdfDocument.Open(f.Dialogs.Destination);
        Assert.Equal("TOTAL 900", string.Join(" ", saved.GetPage(1).GetWords().Select(w => w.Text)));
        var finalPage = new PdfAnalyzer().Analyze(f.Dialogs.Destination).Pages[0];
        var native = Assert.Single(finalPage.TextObjects, t => !t.IsInvisible);
        Assert.Equal(55, native.BoundingBox.Left, 1);
        Assert.Equal(66, page.HeightPt - native.BoundingBox.Top, 1);
        Assert.Equal(figureBox.Left + 10, Assert.Single(finalPage.ImageObjects, i => i.WidthInSamples != scan.Width).BoundingBox.Left, 2);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    }, TimeSpan.FromMinutes(2));
}
