using System.IO;
using PDFStudio.Analysis;
using PDFStudio.Core.PageStamping;
using PDFStudio.Rendering;
using SkiaSharp;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task DecorationProfileCanBeReopenedForAnotherDocumentWithoutLosingSettingsOnAnInvalidImport() => Sta(async () =>
    {
        using var first = new Fixture();
        var path = Path.Combine(first.Folder, "contrato.pdfperfil");
        first.Vm.HeaderCenterText = "Anexo {page} de {total}";
        first.Vm.FooterCenterText = "Revisão jurídica";
        first.Vm.WatermarkText = "CÓPIA";
        first.Vm.ReserveHeaderSpace = true;
        first.Vm.SaveDecorationProfile(path);
        using var other = new Fixture();
        await other.Open();
        var initial = File.ReadAllBytes(other.Source);
        other.Vm.LoadDecorationProfile(path);
        Assert.Equal(first.Vm.HeaderCenterText, other.Vm.HeaderCenterText);
        Assert.Equal(first.Vm.FooterCenterText, other.Vm.FooterCenterText);
        Assert.Equal("CÓPIA", other.Vm.WatermarkText);
        Assert.True(other.Vm.ReserveHeaderSpace);
        var incomplete = Path.Combine(other.Folder, "incompleto.pdfperfil");
        File.WriteAllText(incomplete, """{"Version":1,"Header":"Outro"}""");
        Assert.Throws<System.Text.Json.JsonException>(() => other.Vm.LoadDecorationProfile(incomplete));
        Assert.Equal(first.Vm.HeaderCenterText, other.Vm.HeaderCenterText);
        Assert.Throws<IOException>(() => other.Vm.SaveDecorationProfile(other.Source));
        Assert.Equal(initial, File.ReadAllBytes(other.Source));
        Assert.False(other.Vm.HasUnsavedEdits);
        await other.Vm.ApplyHeaderFooterCommand.ExecuteAsync(null);
        await other.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Null(other.Dialogs.LastMessage);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(other.Source);
        Assert.Equal(3, pdf.NumberOfPages);
        Assert.Contains("Anexo 1 de 3", pdf.GetPage(1).Text);
        Assert.Contains("Revisão jurídica", pdf.GetPage(1).Text);
    });

    [Fact]
    public Task ReservingSpaceForHeaderAndFooterKeepsBodyTextInsideTheMarginsOnBothPages() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var face = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        for (int i = 0; i < 2; i++)
        {
            var page = builder.AddPage(320, 280);
            page.AddText("SUPERIOR", 14, new(16, 261), face);
            page.AddText("INFERIOR", 14, new(16, 6), face);
            page.AddLink("https://example.invalid/relatorio", new UglyToad.PdfPig.Core.PdfRectangle(14, 259, 92, 275));
        }
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        f.Vm.HeaderCenterText = "Cabecalho {page}/{total}";
        f.Vm.FooterCenterText = "Rodape {page}";
        f.Vm.ReserveHeaderSpace = true;
        await f.Vm.ApplyHeaderFooterCommand.ExecuteAsync(null);
        Assert.Null(f.Dialogs.LastMessage);
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var saved = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        using var display = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        for (int number = 1; number <= 2; number++)
        {
            var page = saved.GetPage(number);
            var words = page.GetWords().ToList();
            var top = words.Single(w => w.Text == "SUPERIOR").BoundingBox;
            var bottom = words.Single(w => w.Text == "INFERIOR").BoundingBox;
            Assert.True(top.Top < words.Single(w => w.Text == "Cabecalho").BoundingBox.Bottom);
            Assert.True(bottom.Bottom > words.Single(w => w.Text == "Rodape").BoundingBox.Top);
            Assert.Contains($"{number}/2", page.Text);
            Assert.Equal("https://example.invalid/relatorio", display.LinkAt(number - 1,
                (top.Left + top.Right) / (2 * page.Width), 1 - (top.Top + top.Bottom) / (2 * page.Height))?.Address?.AbsoluteUri);
            Assert.Null(display.LinkAt(number - 1, 45.0 / 320, 1 - 268.0 / 280));
            Assert.Equal(320, page.Width);
            Assert.Equal(280, page.Height);
        }
    });

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public Task WatermarkFromImageOrSecondPdfPageKeepsPlacementOpacityAndSelectedPages(bool pdf, bool screen, bool paper) => Sta(async () =>
    {
        using var f = new Fixture();
        var pages = new PdfDocumentBuilder();
        for (int i = 0; i < 3; i++) pages.AddPage(300, 220);
        var original = pages.Build();
        File.WriteAllBytes(f.Source, original);
        string art = Path.Combine(f.Folder, pdf ? "selo.pdf" : "selo.png");
        if (pdf)
        {
            var mark = new PdfDocumentBuilder();
            mark.AddPage(80, 60);
            var green = mark.AddPage(80, 60);
            green.SetTextAndFillColor(0, 255, 0);
            green.DrawRectangle(new(0, 0), 80, 60, 0, true);
            File.WriteAllBytes(art, mark.Build());
        }
        else
        {
            using var bitmap = new SKBitmap(80, 60);
            bitmap.Erase(SKColors.Lime);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(art, data.ToArray());
        }
        await f.Open();
        await f.Vm.ApplyFileWatermarkAsync(new FileWatermark(art, pdf ? 2 : 1, "2", 0.4, 0.5, 25, 55, 38, !screen, screen, paper));
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage);
        Assert.Equal("Marca d'água de arquivo", f.Vm.NextUndoDescription);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        File.Delete(art);
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal("Marca d'água de arquivo", f.Vm.NextRedoDescription);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var saved = new PdfiumDocumentService().Open(f.Source);
        for (int i = 0; i < 3; i++)
        {
            using var page = saved.RenderPage(i, 1);
            if (i != 1) { Assert.All(page.Pixels, p => Assert.Equal(SKColors.White, p)); continue; }
            using var ink = saved.RenderForPrint(i, 1);
            using var area = saved.RenderForPrint(i, 1, new SKRectI(200, 67, 210, 77));
            Check(page.GetPixel(205, 72), screen);
            Check(ink.GetPixel(205, 72), paper);
            Check(area.GetPixel(5, 5), paper);
            Assert.Equal(SKColors.White, page.GetPixel(40, 175));
        }
        if (screen != paper)
        {
            string sheets = Path.Combine(f.Folder, "folhas.pdf");
            await PDFStudio.Core.Compliance.PrintLayoutWriter.CreatePreviewAsync(f.Source, new(Paper: "300x220pt", Pages: "2"), sheets, default);
            using var preview = new PdfiumDocumentService().Open(sheets);
            using var sheet = preview.RenderPage(0, 1);
            Assert.Equal(paper, sheet.Pixels.Any(p => p.Green > 245 && p.Red < 190 && p.Blue < 190));
        }
        static void Check(SKColor centre, bool visible)
        {
            if (!visible) { Assert.Equal(SKColors.White, centre); return; }
            Assert.InRange(centre.Red, (byte)120, (byte)135);
            Assert.InRange(centre.Green, (byte)254, (byte)255);
            Assert.Equal(centre.Red, centre.Blue);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RemovingBatesKeepsMatchingFooterAndCanUndoAfterReopening(bool saveFirst) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        f.Vm.HeaderCenterText = "CASO-000042";
        f.Vm.FooterCenterText = "Via de arquivo";
        f.Vm.ApplyHeaderFooterCommand.Execute(null);
        f.Vm.BatesPrefix = "CASO-";
        f.Vm.BatesStartNumber = 42;
        f.Vm.ApplyBatesNumberingCommand.Execute(null);
        f.Vm.WatermarkText = "CADERNO";
        f.Vm.ApplyWatermarkCommand.Execute(null);
        if (saveFirst)
        {
            await f.Vm.SaveCommand.ExecuteAsync(null);
            await f.Vm.OpenFileAsync(f.Source);
            await f.Vm.PrepareTextSearchAsync();
        }
        var baseline = await File.ReadAllBytesAsync(f.Source);
        await f.Vm.RemoveBatesNumberingCommand.ExecuteAsync(null);
        Assert.Equal("Remover numeração Bates", f.Vm.NextUndoDescription);
        Assert.Equal(baseline, await File.ReadAllBytesAsync(f.Source));
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal("Remover numeração Bates", f.Vm.NextRedoDescription);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var pages = new PdfAnalyzer().Analyze(f.Source).Pages;
        Assert.Equal(3, pages.Count);
        foreach (var page in pages)
        {
            var words = page.TextObjects.Select(t => t.OriginalText).ToList();
            Assert.Single(words, word => word.StartsWith("CASO-", StringComparison.Ordinal));
            Assert.Contains("CASO-000042", words);
            Assert.Contains("Via de arquivo", words);
            Assert.Contains("CADERNO", words);
            Assert.Contains(words, word => word.Contains("Pagina", StringComparison.OrdinalIgnoreCase));
        }
        await f.Vm.RemoveBatesNumberingCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Contains("Nenhuma marca Bates", f.Vm.StatusText);
    });
}
