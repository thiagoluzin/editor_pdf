using System.IO;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Rendering;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private sealed class SelectedAreaPrinter : IPdfPrintService
    {
        public BitmapSource? Image { get; private set; }
        public int Calls { get; private set; }
        public bool Print(IPdfDocument document, PrintRequest request)
        {
            Calls++;
            Assert.Equal(PrintPageScope.CurrentPage, request.Scope);
            Assert.Equal(2, request.CurrentPageOneBased);
            Image = PdfPrintService.RenderSelection(document, request.CurrentPageOneBased - 1, request.Dpi, request.Area!);
            return true;
        }
    }

    [Theory]
    [InlineData(0, 24, 8)]
    [InlineData(90, 152, 24)]
    [InlineData(180, 96, 152)]
    [InlineData(270, 8, 96)]
    public Task PrintingASelectedAreaUsesOnlyTheChosenInkAtPrinterResolution(int angle, int x, int y) => Sta(async () =>
    {
        var printer = new SelectedAreaPrinter();
        using var f = new Fixture(printer: printer);
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        const string drawing = "0 0 1 rg 0 0 80 90 re f 1 0 0 rg 10 65 25 22 re f";
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 80 90] /Resources << >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Contents 5 0 R >>")),
            (5,B($"<< /Length {drawing.Length} >>\nstream\n{drawing}\nendstream"))]);
        File.WriteAllBytes(f.Source, bytes);
        await f.Open();
        f.Vm.Viewer!.GoToPage(2);
        f.Vm.Viewer.ViewRotation = angle;
        await f.Vm.PrintPageAreaAsync(_ => null);
        Assert.Equal(0, printer.Calls);
        await f.Vm.PrintPageAreaAsync(frame =>
        {
            var picker = new ScreenRegionWindow(frame);
            try
            {
                picker.ConfigurePrintSelection();
                picker.SelectArea(new Point(x + 12, y + 8), new Point(x, y));
                return picker.SelectedFraction;
            }
            finally { picker.Close(); }
        });
        Assert.Equal(1, printer.Calls);
        var image = Assert.IsAssignableFrom<BitmapSource>(printer.Image);
        Assert.InRange(image.PixelWidth, 24, 26);
        Assert.InRange(image.PixelHeight, 16, 18);
        var rgb = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        var pixels = new byte[rgb.PixelWidth * rgb.PixelHeight * 3];
        rgb.CopyPixels(pixels, rgb.PixelWidth * 3, 0);
        for (int i = 0; i < pixels.Length; i++) Assert.Equal((byte)(i % 3 == 2 ? 255 : 0), pixels[i]);
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
    });

    private static byte[] AnnotatedPrintSample()
    {
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        byte[] Content(string value)
        {
            var stream = $"BT /F1 14 Tf 18 75 Td ({value}) Tj ET";
            return B($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream");
        }
        return PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /PageLabels << /Nums [0 << /S /D /P (A-) >>] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 280 200] /Resources << /Font << /F1 5 0 R >> >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Annots [8 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Contents 7 0 R /Annots [9 0 R 10 0 R] >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")), (6,Content("INTRODUCAO")), (7,Content("DESENHO")),
            (8,B("<< /Type /Annot /Subtype /Text /Rect [5 5 18 18] /T (Rui) /Contents (Nota fora da selecao) >>")),
            (9,B("<< /Type /Annot /Subtype /Text /Rect [25 72 40 85] /NM (nota) /T (Lia) /Contents (Conferir altura) >>")),
            (10,B("<< /Type /Annot /Subtype /Text /RT /R /IRT 9 0 R /Rect [25 72 40 85] /T (Beto) /Contents (Altura confirmada) >>"))]);
    }

    [Fact]
    public Task PrintingWithACommentSummaryKeepsSelectedPagesAuthorsAndRepliesOnTheImposedSheets() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = AnnotatedPrintSample();
        File.WriteAllBytes(f.Source, original);
        var dialog = new PrintLayoutWindow(f.Source, f.Source);
        try
        {
            dialog.Comments.SelectedValue = PDFStudio.Core.Compliance.PrintCommentSummary.Mode;
            dialog.Pages.Text = "A-1-A-2";
            dialog.Subset.SelectedValue = "even";
            dialog.Layout.SelectedValue = "multiple";
            dialog.PerSheet.SelectedItem = 2;
            await dialog.EnsurePreviewAsync(dialog.ReadOptions());
            var assembled = dialog.Preview.Source;
            dialog.Copies.Text = "3";
            dialog.Collate.IsChecked = false;
            dialog.Duplex.SelectedValue = "long-edge";
            var job = dialog.ReadOptions();
            Assert.Equal(3, job.Copies);
            Assert.False(job.Collate);
            Assert.Equal("long-edge", job.Duplex);
            await dialog.EnsurePreviewAsync(job);
            Assert.Same(assembled, dialog.Preview.Source);
            string output = Path.Combine(f.Folder, "revisao.pdf");
            await dialog.SavePreviewAsAsync(output);
            using var pdf = PdfDocument.Open(output);
            Assert.Equal(1, pdf.NumberOfPages);
            var text = pdf.GetPage(1).Text;
            foreach (string expected in new[] { "DESENHO", "Resumo dos comentários", "Página A-2", "Lia", "Conferir altura", "Resposta", "Beto", "Altura confirmada" })
                Assert.Contains(expected, text);
            Assert.DoesNotContain("INTRODUCAO", text);
            Assert.DoesNotContain("Nota fora", text);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public Task PrintSummaryReadsThePendingRedactedRevisionAndOmitsRemovedNotes() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = AnnotatedPrintSample();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        f.Vm.SelectedRedactionPreset = PDFStudio.Core.Redaction.RedactionPreset.Custom;
        f.Vm.RedactionSearchText = "DESENHO";
        f.Vm.RedactSensitiveDataCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        string current = Path.Combine(f.Folder, "prova-atual.pdf");
        await f.Vm.ViewCurrentRevisionAsync("Montagem e prévia de impressão", (path, _) => File.Copy(path, current));
        var dialog = new PrintLayoutWindow(current, f.Source, [2]);
        try
        {
            dialog.Comments.SelectedValue = PDFStudio.Core.Compliance.PrintCommentSummary.Mode;
            await dialog.EnsurePreviewAsync(dialog.ReadOptions());
            string output = Path.Combine(f.Folder, "folhas.pdf");
            await dialog.SavePreviewAsAsync(output);
            using var pdf = PdfDocument.Open(output);
            Assert.Equal(2, pdf.NumberOfPages);
            string text = string.Join("\n", pdf.GetPages().Select(p => p.Text));
            Assert.Contains("Nenhum comentário nas páginas selecionadas.", text);
            foreach (var removed in new[] { "DESENHO", "Conferir altura", "Altura confirmada", "Nota fora da selecao" })
                Assert.DoesNotContain(removed, text);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public Task LongUnsavedCommentPrintsOnceAcrossSummaryPagesAndKeepsItsFinalLine() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        f.Vm.CommentAuthor = "Lívia Ω";
        f.Vm.StickyNoteText = "Manter <b> & 日本\n" +
            string.Join("\n", Enumerable.Range(1, 120).Select(i => $"Medição {i:D3} conferida"));
        f.Vm.AddStickyNoteCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        string revision = Path.Combine(f.Folder, "revisao-atual.pdf");
        await f.Vm.ViewCurrentRevisionAsync("Montagem e prévia de impressão", (source, _) => File.Copy(source, revision));
        var dialog = new PrintLayoutWindow(revision, f.Source);
        try
        {
            dialog.Comments.SelectedValue = PDFStudio.Core.Compliance.PrintCommentSummary.Mode;
            dialog.Pages.Text = "(2),(1),(1)";
            dialog.Reverse.IsChecked = true;
            await dialog.EnsurePreviewAsync(dialog.ReadOptions());
            string output = Path.Combine(f.Folder, "completa.pdf");
            await dialog.SavePreviewAsAsync(output);
            using var pdf = PdfDocument.Open(output);
            Assert.True(pdf.NumberOfPages >= 6);
            Assert.Contains("Pagina 1 de 3", pdf.GetPage(1).Text);
            Assert.Contains("Pagina 1 de 3", pdf.GetPage(2).Text);
            Assert.Contains("Pagina 2 de 3", pdf.GetPage(3).Text);
            string summary = string.Join("\n", pdf.GetPages().Skip(3).Select(p => p.Text));
            Assert.Contains("Lívia Ω", summary);
            Assert.Contains("Manter <b> & ", summary);
            Assert.Contains("日本", summary);
            for (int i = 1; i <= 120; i++)
                Assert.Equal(2, summary.Split($"Medição {i:D3} conferida", StringSplitOptions.None).Length);
            Assert.True(f.Vm.HasUnsavedEdits);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public Task PrintingCropAndBleedMarksUsesDistinctBoxesAndKeepsTheProductionOriginal() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        const string drawing = "0 1 0 rg 65 65 70 70 re f 1 0 0 rg 14 60 4 80 re f";
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /TrimBox [20 20 180 180] /BleedBox [13 13 187 187] /Resources << >> /Contents 4 0 R >>")),
            (4,B($"<< /Length {drawing.Length} >>\nstream\n{drawing}\nendstream"))]);
        File.WriteAllBytes(f.Source, original);
        var dialog = new PrintLayoutWindow(f.Source, f.Source);
        try
        {
            dialog.Paper.Text = "320x320pt";
            dialog.Layout.SelectedValue = "actual";
            dialog.MarkWeight.SelectedItem = 1.0;
            async Task<(HashSet<int> Black, int Cyan, int Magenta, int Red, string Text)> Print(string name)
            {
                await dialog.EnsurePreviewAsync(dialog.ReadOptions());
                string path = Path.Combine(f.Folder, name + ".pdf");
                await dialog.SavePreviewAsAsync(path);
                using var pdf = PdfDocument.Open(path);
                using var render = new PdfiumDocumentService().Open(path);
                using var page = render.RenderPage(0, 1);
                HashSet<int> black = [];
                int cyan = 0, magenta = 0, red = 0;
                for (int y = 0; y < page.Height; y++)
                    for (int x = 0; x < page.Width; x++)
                    {
                        var color = page.GetPixel(x, y);
                        if (color.Red < 160 && color.Green < 160 && color.Blue < 160) black.Add(y * page.Width + x);
                        if (color.Red < 80 && color.Green > 110 && color.Blue > 140) cyan++;
                        if (color.Red > 160 && color.Green < 100 && color.Blue > 90) magenta++;
                        if (color.Red > 200 && color.Green < 60 && color.Blue < 60) red++;
                    }
                return (black, cyan, magenta, red, pdf.GetPage(1).Text);
            }
            Assert.Empty((await Print("original")).Black);
            dialog.TrimMarks.IsChecked = true;
            var trim = await Print("corte");
            dialog.TrimMarks.IsChecked = false;
            dialog.BleedMarks.IsChecked = true;
            var bleed = await Print("sangria");
            Assert.InRange(bleed.Red, 230, 340);
            Assert.True(trim.Black.Except(bleed.Black).Count() > 8);
            Assert.True(bleed.Black.Except(trim.Black).Count() > 8);
            dialog.TrimMarks.IsChecked = dialog.RegistrationMarks.IsChecked = dialog.ColorBars.IsChecked = dialog.PageInfo.IsChecked = true;
            dialog.MarkLabel.Text = "PROVA LOCAL";
            var all = await Print("completa");
            Assert.True(all.Black.Count > bleed.Black.Count);
            Assert.True(all.Cyan > bleed.Cyan && all.Magenta > bleed.Magenta,
                $"Áreas de ciano e magenta nas barras: {all.Cyan}, {all.Magenta}.");
            Assert.Contains("PROVA LOCAL", all.Text);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public Task PrintingPhysicalThumbnailOneIgnoresAConflictingPrintedPageLabel() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        byte[] Paint(string word)
        {
            var paint = $"BT /F1 14 Tf 18 75 Td ({word}) Tj ET";
            return B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream");
        }
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /PageLabels << /Nums [0 << /S /r >> 1 << /S /D >>] >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 180 120] /Resources << /Font << /F1 5 0 R >> >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>")), (4,B("<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")), (6,Paint("SUMARIO")), (7,Paint("CAPITULO"))]);
        File.WriteAllBytes(f.Source, bytes);
        var dialog = new PrintLayoutWindow(f.Source, f.Source, [1]);
        try
        {
            foreach (bool physical in new[] { true, false })
            {
                dialog.PhysicalPages.IsChecked = physical;
                await dialog.EnsurePreviewAsync(dialog.ReadOptions());
                string path = Path.Combine(f.Folder, physical ? "fisica.pdf" : "rotulo.pdf");
                await dialog.SavePreviewAsAsync(path);
                using var pdf = PdfDocument.Open(path);
                Assert.Equal(physical ? "SUMARIO" : "CAPITULO", pdf.GetPage(1).Text);
            }
        }
        finally { dialog.Close(); }
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task PrintingSelectedThumbnailsUsesTheirVisibleOrderAfterMovingAPageWithoutSaving() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        var thumbs = f.Vm.Thumbnails!;
        thumbs.SelectedIndex = 2;
        thumbs.MoveSelectionTo(0);
        foreach (var item in thumbs.Items) item.IsSelected = item.PageIndex is 0 or 2;
        var selected = thumbs.SelectedDisplayPages();
        Assert.Equal(new[] { 1, 2 }, selected);
        var file = Path.Combine(f.Folder, "selecionadas.pdf");
        string revision = Path.Combine(f.Folder, "reordenado.pdf");
        await f.Vm.ViewCurrentRevisionAsync("Imprimir páginas selecionadas", (path, _) => File.Copy(path, revision));
        try
        {
            var dialog = new PrintLayoutWindow(revision, f.Source, selected);
            try
            {
                Assert.Equal("1,2", dialog.Pages.Text);
                await dialog.EnsurePreviewAsync(dialog.ReadOptions());
                await dialog.SavePreviewAsAsync(file);
            }
            finally { dialog.Close(); }
        }
        finally { File.Delete(revision); }
        using var printed = PdfDocument.Open(file);
        Assert.Equal(2, printed.NumberOfPages);
        Assert.Contains("Pagina 3 de 3", printed.GetPage(1).Text);
        Assert.Contains("Pagina 1 de 3", printed.GetPage(2).Text);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData("document-and-markups", true, true, true, true, false)]
    [InlineData("document", true, false, false, true, false)]
    [InlineData("document-and-stamps", true, true, false, true, false)]
    [InlineData("form-fields-only", false, false, false, true, false)]
    [InlineData("form-fields-only", false, false, false, true, true)]
    public Task PrintedSheetsRespectTheSelectedStampMarkupAndFieldMode(string mode, bool content, bool stamp, bool markup, bool field, bool marks) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        byte[] Stream(string drawing, string extra = "") => B($"<< {extra} /Length {drawing.Length} >>\nstream\n{drawing}\nendstream");
        const string form = "/Type /XObject /Subtype /Form /BBox [0 0 20 20] /Resources << >>";
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 120 120] /Resources << >> /Contents 4 0 R /Annots [5 0 R 6 0 R 7 0 R] >>")),
            (4,Stream("1 0 0 rg 10 50 20 20 re f")),
            (5,B("<< /Type /Annot /Subtype /Stamp /Rect [35 50 55 70] /F 4 /Name /Approved /AP << /N 8 0 R >> >>")),
            (6,B("<< /Type /Annot /Subtype /Square /Rect [60 50 80 70] /F 4 /AP << /N 9 0 R >> >>")),
            (7,B("<< /Type /Annot /Subtype /Widget /FT /Tx /T (Campo) /V (X) /Rect [85 50 105 70] /F 4 /P 3 0 R /AP << /N 10 0 R >> >>")),
            (8,Stream("0 0 1 rg 0 0 20 20 re f",form)),
            (9,Stream("0 1 0 rg 0 0 20 20 re f",form)),
            (10,Stream("1 0 1 rg 0 0 20 20 re f",form))]);
        await File.WriteAllBytesAsync(f.Source, bytes);
        var output = Path.Combine(f.Folder, "folha.pdf");
        var dialog = new PrintLayoutWindow(f.Source, f.Source);
        try
        {
            dialog.Layout.SelectedValue = "actual";
            dialog.Paper.Text = marks ? "240x240pt" : "120x120pt";
            dialog.Comments.SelectedValue = mode;
            dialog.PageInfo.IsChecked = marks;
            dialog.MarkLabel.Text = "Prova campos";
            await dialog.EnsurePreviewAsync(dialog.ReadOptions());
            await dialog.SavePreviewAsAsync(output);
        }
        finally { dialog.Close(); }
        using var rendered = new PDFStudio.Rendering.PdfiumDocumentService().Open(output);
        using var page = rendered.RenderPage(0, 1);
        var white = SkiaSharp.SKColors.White;
        int offset = marks ? 60 : 0;
        Assert.Equal(content ? SkiaSharp.SKColors.Red : white, page.GetPixel(20 + offset, 60 + offset));
        Assert.Equal(stamp ? SkiaSharp.SKColors.Blue : white, page.GetPixel(45 + offset, 60 + offset));
        Assert.Equal(markup ? SkiaSharp.SKColors.Lime : white, page.GetPixel(70 + offset, 60 + offset));
        Assert.Equal(field ? SkiaSharp.SKColors.Magenta : white, page.GetPixel(95 + offset, 60 + offset));
        if (marks)
        {
            using var parsed = PdfDocument.Open(output);
            Assert.Contains("Prova campos", parsed.GetPage(1).Text);
        }
        Assert.Equal(bytes, await File.ReadAllBytesAsync(f.Source));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GrayscalePrintPreviewAndExportRemoveColorAndKeepTextInVectorMode(bool raster) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        string paint = "1 0 0 rg 20 30 120 90 re f BT /F1 12 Tf 20 160 Td (Prova da grafica) Tj ET";
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (5,B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream"))]);
        await File.WriteAllBytesAsync(f.Source, bytes);
        var file = Path.Combine(f.Folder, "prova-cinza.pdf");
        var dialog = new PrintLayoutWindow(f.Source, f.Source);
        try
        {
            dialog.Layout.SelectedValue = "actual";
            dialog.Paper.Text = "200x200pt";
            dialog.AsImage.IsChecked = raster;
            dialog.Grayscale.IsChecked = true;
            await dialog.EnsurePreviewAsync(dialog.ReadOptions());
            await dialog.SavePreviewAsAsync(file);
        }
        finally { dialog.Close(); }
        using var rendered = new PDFStudio.Rendering.PdfiumDocumentService().Open(file);
        using var page = rendered.RenderPage(0, 1);
        var ink = page.GetPixel(60, 140);
        Assert.Equal(ink.Red, ink.Green);
        Assert.Equal(ink.Green, ink.Blue);
        Assert.InRange((int)ink.Red, 30, 205);
        using var parsed = PdfDocument.Open(file);
        if (raster) Assert.Empty(parsed.GetPage(1).Text);
        else Assert.Contains("Prova da grafica", parsed.GetPage(1).Text);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(f.Source));
    });

    [Theory]
    [InlineData("multiple", 1)]
    [InlineData("booklet", 2)]
    [InlineData("poster", 4)]
    [InlineData("custom", 1)]
    public Task PrintLayoutPreviewsAndExportsTheChosenSheetsWithoutPrintingOrChangingTheSource(string layout, int sheets) => Sta(async () =>
    {
        using var f = new Fixture();
        var bytes = File.ReadAllBytes(f.Source);
        var file = Path.Combine(f.Folder, "folhas.pdf");
        var dialog = new PrintLayoutWindow(f.Source, f.Source);
        try
        {
            dialog.Layout.SelectedValue = layout;
            if (layout == "multiple")
            {
                dialog.Subset.SelectedValue = "odd";
                dialog.Reverse.IsChecked = dialog.BorderBox.IsChecked = true;
            }
            if (layout is "poster" or "custom")
            {
                dialog.Pages.Text = "2";
                dialog.Scale.Text = layout == "poster" ? "170" : "65";
                dialog.CutMarks.IsChecked = true;
                if (layout == "custom") dialog.OrientationBox.SelectedValue = "landscape";
            }
            await dialog.EnsurePreviewAsync(dialog.ReadOptions());
            Assert.NotNull(dialog.Preview.Source);
            Assert.Equal($"1 / {sheets}", dialog.Counter.Text);
            await Assert.ThrowsAsync<IOException>(() => dialog.SavePreviewAsAsync(f.Source));
            await dialog.SavePreviewAsAsync(file);
        }
        finally { dialog.Close(); }
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
        using var pdf = PdfDocument.Open(file);
        Assert.Equal(sheets, pdf.NumberOfPages);
        var first = pdf.GetPage(1);
        if (layout == "multiple")
        {
            Assert.Contains("Pagina 3 de 3", first.Text);
            Assert.Contains("Pagina 1 de 3", first.Text);
            Assert.DoesNotContain("Pagina 2 de 3", first.Text);
            Assert.True(first.Text.IndexOf("Pagina 3",StringComparison.Ordinal) < first.Text.IndexOf("Pagina 1",StringComparison.Ordinal));
        }
        if (layout == "booklet")
        {
            Assert.Contains("Pagina 1 de 3", first.Text);
            Assert.DoesNotContain("Pagina 2 de 3", first.Text);
            Assert.Contains("Pagina 2 de 3", pdf.GetPage(2).Text);
            Assert.Contains("Pagina 3 de 3", pdf.GetPage(2).Text);
        }
        if (layout == "custom")
        {
            Assert.True(first.Width > first.Height);
            Assert.Contains("Pagina 2 de 3", first.Text);
        }
        if (layout == "poster") Assert.All(pdf.GetPages(), page => Assert.InRange(page.Width, 594, 597));
    });
}
