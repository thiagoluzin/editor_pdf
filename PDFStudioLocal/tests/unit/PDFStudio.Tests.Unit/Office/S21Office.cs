using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using PDFStudio.Analysis;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Tests.Unit.Analysis;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// Apoio dos testes de DOCX: exporta e devolve o pacote aberto para leitura.
/// </summary>
/// <remarks>
/// <b>Le o pacote de verdade, nao o modelo em memoria.</b> Exportar para um
/// arquivo e reabrir e o unico caminho que prova que o que foi <i>gravado</i>
/// esta certo — o <c>MainDocumentPart</c> logo depois do <c>Export</c> mostraria
/// a arvore que o codigo montou, nao o que sobreviveu ao disco.
/// </remarks>
internal static class S21Office
{
    /// <summary>Exporta para um arquivo temporario e abre o pacote para leitura.</summary>
    public static WordprocessingDocument Exportar(
        LayoutDocument document,
        WordExportOptions? options = null,
        WordExporter? exporter = null)
    {
        var caminho = Path.Combine(Path.GetTempPath(), $"s21-office-{Guid.NewGuid():N}.docx");

        (exporter ?? new WordExporter()).Export(document, caminho, options);

        return WordprocessingDocument.Open(caminho, false);
    }

    /// <summary>Exporta e devolve o resultado e o caminho do arquivo.</summary>
    public static (WordExportResult Result, string Path) ExportarComCaminho(
        LayoutDocument document,
        WordExportOptions? options = null)
    {
        var caminho = Path.Combine(Path.GetTempPath(), $"s21-office-{Guid.NewGuid():N}.docx");

        return (new WordExporter().Export(document, caminho, options), caminho);
    }

    /// <summary>Corpo do documento aberto.</summary>
    public static W.Body Body(WordprocessingDocument docx) =>
        docx.MainDocumentPart!.Document.Body!;

    /// <summary>Validacao de schema; vazia quando o arquivo esta bem formado.</summary>
    public static IReadOnlyList<string> Validar(WordprocessingDocument docx) =>
        [.. new OpenXmlValidator().Validate(docx).Select(e => $"{e.Description} @ {e.Path?.XPath}")];

    /// <summary>
    /// O <c>word/document.xml</c> que o pacote guardou para um PDF do corpus.
    /// </summary>
    /// <remarks>
    /// <b>Le o XML de volta do pacote gravado</b>, e nao a arvore em memoria: e o
    /// que o golden compara, e o que o Word le. O caminho e o de producao —
    /// <c>PdfAnalyzer</c> e <c>LayoutEngine</c> reais, sem opcao trocada.
    /// </remarks>
    public static string DocumentXml(string stem)
    {
        var layout = new LayoutEngine().Build(
            new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(stem + ".pdf")));

        using var docx = Exportar(layout);
        return docx.MainDocumentPart!.Document.OuterXml;
    }
}
