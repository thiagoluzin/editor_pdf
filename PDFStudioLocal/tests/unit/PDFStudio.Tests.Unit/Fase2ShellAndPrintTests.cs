using PDFStudio.Core.Shell;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;

namespace PDFStudio.Tests.Unit;

public sealed class Fase2ShellAndPrintTests
{
    [Fact]
    public void PrintRangeResolver_ResolvesAllCurrentAndCustomRanges()
    {
        Assert.Equal([0, 1, 2, 3, 4], PrintRangeResolver.ResolveZeroBasedPages(5, ShellPrintScope.All, 2, null));
        Assert.Equal([1], PrintRangeResolver.ResolveZeroBasedPages(5, ShellPrintScope.CurrentPage, 2, null));
        Assert.Equal([0, 1, 2, 4], PrintRangeResolver.ResolveZeroBasedPages(5, ShellPrintScope.CustomRange, 1, "1-3, 5, 2"));

        Assert.Throws<ArgumentException>(() => PrintRangeResolver.ResolveZeroBasedPages(5, ShellPrintScope.CustomRange, 1, "0-2"));
        Assert.Throws<ArgumentException>(() => PrintRangeResolver.ResolveZeroBasedPages(5, ShellPrintScope.CustomRange, 1, "4-2"));
        Assert.Throws<ArgumentException>(() => PrintRangeResolver.ResolveZeroBasedPages(5, ShellPrintScope.CustomRange, 1, "abc"));
        Assert.Throws<ArgumentException>(() => PrintRangeResolver.ResolveZeroBasedPages(5, ShellPrintScope.CustomRange, 1, " "));
    }

    [Fact]
    public void CommandPaletteMatcher_MatchesIgnoringCaseAndDiacritics()
    {
        var tokens = CommandPaletteMatcher.Tokenize("IMPRESSAO");
        Assert.True(CommandPaletteMatcher.MatchesAllTokens("Impressão rápida...", "Arquivo", "Ctrl+P", tokens));
        Assert.False(CommandPaletteMatcher.MatchesAllTokens("Dividir PDF...", "Ferramentas", "", tokens));

        var shortcutTokens = CommandPaletteMatcher.Tokenize("ctrl+p");
        Assert.True(CommandPaletteMatcher.MatchesAllTokens("Imprimir...", "Arquivo", "Ctrl+P", shortcutTokens));
    }

    [Fact]
    public void PdfiumDocument_RenderPageAt800PercentZoom_RespectsDimensionClamp()
    {
        var sample = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
        var service = new PdfiumDocumentService();
        using var doc = service.Open(sample);

        using var zoomed = doc.RenderPage(0, 8.0);
        Assert.True(zoomed.Width > 0 && zoomed.Height > 0);
        Assert.True(Math.Max(zoomed.Width, zoomed.Height) <= 6144);

        using var clamped = doc.RenderPage(0, 30.0);
        Assert.Equal(6144, Math.Max(clamped.Width, clamped.Height));
    }

    [Fact]
    public void SmartDarkInverter_TransformsWhiteToDarkAndPreservesBlueChroma()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(3, 1, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        bitmap.SetPixel(0, 0, new SKColor(255, 255, 255, 255)); // Fundo claro -> escuro
        bitmap.SetPixel(1, 0, new SKColor(0, 0, 0, 255));       // Texto escuro -> claro
        bitmap.SetPixel(2, 0, new SKColor(20, 40, 220, 255));   // Link azul -> mantém predominância de azul

        SmartDarkInverter.Apply(bitmap);

        var bg = bitmap.GetPixel(0, 0);
        var fg = bitmap.GetPixel(1, 0);
        var link = bitmap.GetPixel(2, 0);

        Assert.True(bg.Red < 50 && bg.Green < 50 && bg.Blue < 50);
        Assert.True(fg.Red > 210 && fg.Green > 210 && fg.Blue > 210);
        Assert.True(link.Blue > link.Red && link.Blue > link.Green);
    }
}
