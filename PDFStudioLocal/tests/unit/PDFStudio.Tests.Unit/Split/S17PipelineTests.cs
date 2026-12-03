using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using Xunit;

namespace PDFStudio.Tests.Unit.Split;

/// <summary>
/// S17 — o pipeline honra o que o planner decidiu (armadilha 13: o flag
/// Overwrite tem de ser respeitado). Usa um qpdf falso: determinístico e sem
/// biblioteca nativa.
/// </summary>
public class S17PipelineTests : IDisposable
{
    private readonly string _dir;

    public S17PipelineTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"s17-pipe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporário: não derruba a suíte.
        }
    }

    /// <summary>
    /// qpdf falso: escreve um marcador no arquivo de saída (o "staged") e diz
    /// sucesso. O conteúdo real não importa — só provamos que o move respeitou
    /// (ou não) a sobrescrita.
    /// </summary>
    private sealed class FakeQpdf : IQpdfTool
    {
        public bool IsAvailable => true;

        public string? ExecutablePath => "fake";

        public int PageCount(string pdfPath) => 1;

        public QpdfResult ExtractPages(string sourcePdf, string outputPdf, IReadOnlyList<int> oneBasedPageNumbers)
        {
            File.WriteAllText(outputPdf, "STAGED");
            return new QpdfResult(0, string.Empty, string.Empty, "fake");
        }

        public QpdfResult SplitPages(string sourcePdf, string outputPattern, int pagesPerFile) =>
            new(0, string.Empty, string.Empty, "fake");

        public QpdfResult Merge(
            IReadOnlyList<string> inputPdfs, string outputPdf, CancellationToken cancellationToken = default) =>
            new(0, string.Empty, string.Empty, "fake");
    }

    private string Source() => Path.Combine(_dir, "origem.bin");

    [Fact]
    public async Task PublicationFailureRestoresThePreviousFilesAndRemovesOnlyNewParts()
    {
        await File.WriteAllTextAsync(Source(), "origem");
        var plan = SplitPlanner.Plan(new SplitOptions(SplitMode.FixedSize, _dir, Overwrite: true), 3);
        var paths = plan.Parts.Select(p => Path.Combine(_dir, p.FileName)).ToArray();
        await File.WriteAllTextAsync(paths[0], "primeira parte anterior");
        Directory.CreateDirectory(paths[2]);
        var result = await new SplitPipeline(new FakeQpdf()).RunAsync(Source(), plan);
        Assert.False(result.Success);
        Assert.Equal(0, result.WrittenCount);
        Assert.Equal("primeira parte anterior", await File.ReadAllTextAsync(paths[0]));
        Assert.False(File.Exists(paths[1]));
        Assert.True(Directory.Exists(paths[2]));
        Assert.Empty(Directory.GetDirectories(_dir, ".pdfstudio-split-*"));
    }

    [Fact]
    public async Task Overwrite_false_nao_sobrescreve_arquivo_existente_e_sinaliza_erro()
    {
        await File.WriteAllTextAsync(Source(), "origem-nao-e-pdf");

        var existing = Path.Combine(_dir, "documento_parte_01.pdf");
        await File.WriteAllTextAsync(existing, "ORIGINAL");

        var plan = SplitPlanner.Plan(
            new SplitOptions(SplitMode.FixedSize, _dir, "documento_parte_{n}.pdf", PagesPerFile: 1, Overwrite: false),
            3);

        var report = await new SplitPipeline(new FakeQpdf()).RunAsync(Source(), plan);

        // Não sobrescreveu: o conteúdo original ficou intacto.
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(existing));
        // E sinalizou o motivo (armadilha 13 / spec S17 §5: nada sobrescreve sem confirmação).
        Assert.NotEmpty(report.Errors);
        Assert.Contains("sobrescrita está desligada", string.Join(" ", report.Errors));
    }

    [Fact]
    public async Task Overwrite_true_sobrescreve_arquivo_existente()
    {
        await File.WriteAllTextAsync(Source(), "origem-nao-e-pdf");

        var existing = Path.Combine(_dir, "documento_parte_01.pdf");
        await File.WriteAllTextAsync(existing, "ORIGINAL");

        var plan = SplitPlanner.Plan(
            new SplitOptions(SplitMode.FixedSize, _dir, "documento_parte_{n}.pdf", PagesPerFile: 1, Overwrite: true),
            3);

        var report = await new SplitPipeline(new FakeQpdf()).RunAsync(Source(), plan);

        Assert.True(report.Success, string.Join(" | ", report.Errors));
        Assert.Equal("STAGED", await File.ReadAllTextAsync(existing));
    }
}
