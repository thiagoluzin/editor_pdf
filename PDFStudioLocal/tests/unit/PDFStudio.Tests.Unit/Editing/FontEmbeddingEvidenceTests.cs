using System.Globalization;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Gera a evidencia da S14 em <c>artifacts/analysis/s14/</c>: o PDF real com a
/// fonte embutida, os PNGs antes/depois e o levantamento com os numeros.
/// </summary>
/// <remarks>
/// <para>
/// Como <c>artifacts/</c> esta no <c>.gitignore</c>, a evidencia <b>nao</b> e
/// versionada — ela e regenerada rodando este teste. O que fica versionado e a
/// suite <see cref="FontEmbeddingTests"/>, que mede os mesmos fatos.
/// </para>
/// <para>
/// <b>Este teste mede uma coisa de verdade:</b> que o arquivo salvo tem o
/// original como prefixo byte-identico. Sem essa assercao ele seria um gerador
/// de arquivo disfarcado de teste — passaria mesmo se a regra de ouro do
/// incremental update tivesse sido quebrada.
/// </para>
/// </remarks>
public sealed class FontEmbeddingEvidenceTests
{
    private const string NarrowSubsetFile = "hard-09-fontes-std14-subset.pdf";

    private const string NewText = "ArialMT com prefixo de subset ABCDEE+ com cedilha: çç";

    [Fact]
    public void Gerar_Evidencia_Da_Fonte_Embutida()
    {
        var directory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s14");
        Directory.CreateDirectory(directory);

        var obj = AnalysisTestSupport.TextContaining(NarrowSubsetFile, "ArialMT com prefixo");
        var plan = new TextEngine().Edit(obj, NewText);

        Assert.True(plan.CanApply, $"o plano de embutir nao ficou aplicavel: {plan.Warning}");
        Assert.NotNull(plan.EmbeddedFont);

        var original = AnalysisTestSupport.CorpusPath(NarrowSubsetFile);
        var saved = Path.Combine(directory, "embed-hard-09.pdf");
        File.Copy(original, saved, overwrite: true);

        new IncrementalPatchWriter().Apply(saved, saved, [plan]);

        var originalBytes = File.ReadAllBytes(original);
        var savedBytes = File.ReadAllBytes(saved);
        var prefixIdentical = savedBytes.Length > originalBytes.Length
            && savedBytes.AsSpan(0, originalBytes.Length).SequenceEqual(originalBytes);

        // A regra de ouro. Falha aqui invalida toda a evidencia abaixo.
        Assert.True(prefixIdentical, "o prefixo do salvo nao e byte-identico ao original");

        using (var before = Render(original))
        using (var after = Render(saved))
        {
            SavePng(before, Path.Combine(directory, "antes.png"));
            SavePng(after, Path.Combine(directory, "depois.png"));
        }

        File.WriteAllText(
            Path.Combine(directory, "levantamento.md"),
            BuildReport(originalBytes, savedBytes, plan),
            new UTF8Encoding(false));
    }

    private static string BuildReport(byte[] originalBytes, byte[] savedBytes, TextEditPlan plan)
    {
        var font = plan.EmbeddedFont!;
        var report = new StringBuilder();

        report.AppendLine("# S14 — evidencia da fonte embutida");
        report.AppendLine();
        report.AppendLine("Gerado por `FontEmbeddingEvidenceTests`. Nao versionado.");
        report.AppendLine();
        report.AppendLine("| Medida | Valor |");
        report.AppendLine("| --- | --- |");
        report.AppendLine($"| Arquivo de origem | `{NarrowSubsetFile}` |");
        report.AppendLine($"| Texto novo | `{plan.NewText}` |");
        report.AppendLine($"| Familia escolhida | `{font.Family}` |");
        report.AppendLine($"| Arquivo da fonte | `{font.FontFilePath}` |");
        report.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"| Recurso original | `/{font.OriginalResourceName}` (retomado depois do trecho) |"));
        report.AppendLine("| Recurso novo | `PSF0` — escolhido pelo writer entre os nomes livres |");
        report.AppendLine($"| Original | {originalBytes.Length} bytes |");
        report.AppendLine($"| Salvo | {savedBytes.Length} bytes |");
        report.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"| Acrescimo | {savedBytes.Length - originalBytes.Length} bytes (fonte inteira) |"));
        report.AppendLine("| Prefixo byte-identico | sim |");
        report.AppendLine();
        report.AppendLine("## O que conferir nos PNGs");
        report.AppendLine();
        report.AppendLine("`antes.png` / `depois.png`: a segunda linha ganha `çç` no fim e as");
        report.AppendLine("outras tres linhas ficam identicas. A fonte embutida e a mesma");
        report.AppendLine("familia, entao a primeira parte da linha nao deve se deslocar.");
        report.AppendLine();
        report.AppendLine("## Conferencia estrutural");
        report.AppendLine();
        report.AppendLine("```bash");
        report.AppendLine("tools/check-pdf-invariants.py artifacts/analysis/s14/embed-hard-09.pdf");
        report.AppendLine("native/qpdf/qpdf.exe --check artifacts/analysis/s14/embed-hard-09.pdf");
        report.AppendLine("```");

        return report.ToString();
    }

    private static SKBitmap Render(string path)
    {
        using var document = new PdfiumDocumentService().Open(path);
        return document.RenderPage(0, 2.0);
    }

    private static void SavePng(SKBitmap bitmap, string path)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.OpenWrite(path);
        data.SaveTo(file);
    }
}
