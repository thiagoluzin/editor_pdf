using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using D = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using Xunit;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// S23a — evidencia em disco da exportacao PPTX, e o controle independente do SDK.
/// </summary>
/// <remarks>
/// <para>
/// <b>Existe por causa de dois achados da revisao da S23.</b> (R5) A S23 nao
/// deixou nenhum artefato: <c>artifacts/analysis/s23/</c> nao existia e havia
/// <b>0</b> <c>.pptx</c> em <c>artifacts/</c> — o <c>TempPptx()</c> dos testes ia
/// para <c>%TEMP%</c> e nunca era apagado nem olhado. A S21 e a S24 deixaram as
/// suas. (R4) "abre no PowerPoint/LibreOffice" estava provado <b>so pelo SDK</b>:
/// o <c>OpenXmlValidator</c> prova que o pacote e valido, nao que um programa o
/// abre.
/// </para>
/// <para>
/// <b>O controle independente nao escreve uma linha de conversao a mao.</b> O
/// <see cref="LibreOfficeConverter"/> da S16a ja faz exatamente isso — perfil
/// privado por <c>-env:UserInstallation</c>, teto de 5 min e a regra medida de
/// que <b>exit 0 nao prova nada</b> (o LibreOffice sai 0 sem escrever arquivo
/// quando nao ha filtro para o tipo). Ele so nunca tinha sido exercitado com um
/// <c>.pptx</c>. O PDF que sai dele e lido de volta com o <b>PdfPig</b>, que e
/// um terceiro leitor: se os tres concordam, o arquivo existe de verdade.
/// </para>
/// </remarks>
public sealed class S23aEvidenciaTests
{
    private static string EvidenceDirectory =>
        Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "s23");

    [Fact]
    public void Gerar_Evidencia_Dos_Pptx()
    {
        Directory.CreateDirectory(EvidenceDirectory);

        var resumo = new StringBuilder();
        resumo.AppendLine("S23 — exportacao PPTX (evidencia)");
        resumo.AppendLine("Arquivos .pptx neste diretorio, um por entrada.");
        resumo.AppendLine();

        Descrever(resumo, "sample-02-texto-3paginas.pdf (editavel)", Exportar("sample-02-texto-3paginas.pdf"));
        Descrever(resumo, "sample-02-texto-3paginas.pdf (fidelidade)", ExportarFidelidade("sample-02-texto-3paginas.pdf"));
        Descrever(resumo, "real-01-chromium.pdf (editavel)", Exportar("real-01-chromium.pdf"));

        File.WriteAllText(
            Path.Combine(EvidenceDirectory, "export.txt"), resumo.ToString(), Encoding.UTF8);
    }

    /// <summary>
    /// O PPTX gerado, aberto pelo LibreOffice, vira um PDF de 3 paginas.
    /// </summary>
    /// <remarks>
    /// <b>Tres leitores, um arquivo.</b> O Open XML SDK escreveu o pacote, o
    /// LibreOffice o abriu e o converteu, e o PdfPig leu o resultado. Cada um
    /// deles sozinho seria um auto-exame; a concordancia dos tres e a prova.
    /// </remarks>
    [LibreOfficeFact]
    public void LibreOffice_AbreOPptxGerado()
    {
        Directory.CreateDirectory(EvidenceDirectory);

        var conversor = new LibreOfficeConverter();
        Assert.True(conversor.IsAvailable);
        Assert.Contains(".pptx", conversor.SupportedExtensions);

        var caminho = Exportar("sample-02-texto-3paginas.pdf");
        var saida = Path.Combine(EvidenceDirectory, "sample-02-texto-3paginas-libreoffice.pdf");

        var relogio = Stopwatch.StartNew();
        var resultado = conversor.ConvertToPdf(caminho, saida);
        relogio.Stop();

        // A assercao e o ARQUIVO, nao o codigo de saida: medido na S16a que o
        // LibreOffice sai 0 e nao escreve nada quando nao ha filtro para o tipo.
        Assert.True(resultado.Success, resultado.FailureReason);
        Assert.True(File.Exists(saida), $"o conversor disse sucesso e o PDF nao existe: {saida}");

        var bytes = new FileInfo(saida).Length;
        Assert.True(bytes > 0, "o PDF convertido esta vazio.");

        using var pdf = UglyToad.PdfPig.PdfDocument.Open(saida);
        Assert.Equal(3, pdf.NumberOfPages);

        var linhas = new StringBuilder();
        linhas.AppendLine("S23 — controle independente do SDK (LibreOffice)");
        linhas.AppendLine(
            $"versao={conversor.Version ?? "desconhecida"} " +
            $"segundos={relogio.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}");
        linhas.AppendLine(
            "### sample-02-texto-3paginas.pptx -> sample-02-texto-3paginas-libreoffice.pdf " +
            $"({bytes} bytes)");
        linhas.AppendLine($"   paginas={pdf.NumberOfPages} (o PPTX tem 3 slides)");
        linhas.AppendLine($"   pdf=artifacts/analysis/s23/sample-02-texto-3paginas-libreoffice.pdf");

        File.WriteAllText(
            Path.Combine(EvidenceDirectory, "libreoffice.txt"), linhas.ToString(), Encoding.UTF8);
    }

    // --- apoio ---------------------------------------------------------------

    private static string Exportar(string arquivo)
    {
        var doc = new LayoutEngine().Build(AnalysisTestSupport.Analyze(arquivo));
        var destino = Path.Combine(EvidenceDirectory, Path.GetFileNameWithoutExtension(arquivo) + ".pptx");

        var resultado = new PowerPointExporter().Export(doc, destino);
        Assert.True(resultado.Success);
        return destino;
    }

    private static string ExportarFidelidade(string arquivo)
    {
        var doc = new LayoutEngine().Build(AnalysisTestSupport.Analyze(arquivo));
        var destino = Path.Combine(
            EvidenceDirectory, Path.GetFileNameWithoutExtension(arquivo) + "-fidelidade.pptx");

        // A fonte de producao, nao um PNG de mentira: e o caminho que a revisao
        // mediu como nunca executado.
        using var pdfium = new PdfiumDocumentService().Open(AnalysisTestSupport.CorpusPath(arquivo));

        var resultado = new PowerPointExporter(new PdfiumPageImageSource(pdfium))
            .Export(doc, destino, new PowerPointExportOptions { Mode = ExportMode.Fidelity });

        Assert.True(resultado.Success);
        Assert.DoesNotContain(resultado.Warnings, w => w.Contains("Fidelidade", StringComparison.Ordinal));
        return destino;
    }

    private static void Descrever(StringBuilder resumo, string origem, string caminho)
    {
        using var p = PresentationDocument.Open(caminho, false);
        var presPart = p.PresentationPart!;
        var slides = presPart.Presentation.SlideIdList!.Elements<P.SlideId>()
            .Select(id => (SlidePart)presPart.GetPartById(id.RelationshipId!))
            .ToList();

        var size = presPart.Presentation.SlideSize!;
        var comFundo = slides.Count(s => s.Slide.CommonSlideData?.Background is not null);
        var textos = slides
            .SelectMany(s => s.Slide.Descendants<D.Text>())
            .Select(t => t.Text ?? string.Empty)
            .Where(t => t.Length > 0)
            .ToList();

        resumo.AppendLine(
            $"### {origem} -> {Path.GetFileName(caminho)} ({new FileInfo(caminho).Length} bytes)");
        resumo.AppendLine(
            $"   slides={slides.Count} proporcao={size.Cx!.Value}x{size.Cy!.Value} EMU " +
            $"fundo={comFundo}/{slides.Count}");

        if (comFundo > 0)
        {
            var blip = slides[0].Slide.CommonSlideData!.Background!.Descendants<D.Blip>().FirstOrDefault();
            if (blip?.Embed?.Value is { Length: > 0 } rel)
            {
                using var stream = ((ImagePart)slides[0].GetPartById(rel)).GetStream();
                using var bitmap = SKBitmap.Decode(stream);
                resumo.AppendLine($"   fundo do slide 1: {bitmap.Width}x{bitmap.Height} px");
            }
        }

        resumo.AppendLine($"   textos={textos.Count}");
        if (textos.Count > 0)
        {
            var primeiro = textos.OrderByDescending(t => t.Length).First();
            resumo.AppendLine(
                $"   primeiro texto: {(primeiro.Length > 60 ? primeiro[..60] + "…" : primeiro)}");
        }

        resumo.AppendLine();
    }
}
