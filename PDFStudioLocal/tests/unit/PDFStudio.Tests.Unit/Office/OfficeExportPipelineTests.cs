using DocumentFormat.OpenXml.Packaging;
using PDFStudio.Analysis;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Tests.Unit.Analysis;
using Xunit;

namespace PDFStudio.Tests.Unit.Office;

/// <summary>
/// Fase 6 (fiacao) — o <see cref="OfficeExportPipeline"/> e a composicao que a
/// janela usa: <b>caminho de PDF entra, arquivo Office sai</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que este arquivo existe.</b> A S21, a S22 e a S23 entregaram os tres
/// exportadores e nenhum deles era alcancavel pela interface: o
/// <c>PDFStudio.App</c> nunca referenciou o <c>PDFStudio.Office</c>. Cada
/// exportador tinha o seu teste, e a <i>ligacao</i> entre eles — que era o que
/// faltava — nao tinha nenhum. Aqui a ligacao passa a ser exercitada pelo
/// caminho de producao inteiro: <c>PdfAnalyzer</c> -> <c>LayoutEngine</c> ->
/// exportador, sem nenhuma peca trocada por dublê.
/// </para>
/// <para>
/// <b>O teste le o arquivo gravado</b>, e nao o modelo em memoria: o que prova a
/// exportacao e o pacote que sobreviveu ao disco.
/// </para>
/// </remarks>
public class OfficeExportPipelineTests
{
    [Fact]
    public void WordEditableIncludesOcrLayerWithoutDuplicatingScannedPage()
    {
        var source = Corpus("hard-11-scan-com-camada-ocr.pdf");
        var expected = new PdfAnalyzer().Analyze(source).Pages[0].TextObjects
            .Where(t => t.IsInvisible).Select(t => t.CurrentText.Trim()).Where(t => t.Length > 0).ToList();
        Assert.NotEmpty(expected);
        var target = Temporario(".docx");
        try
        {
            var result = new OfficeExportPipeline().Export(source, OfficeExportFormat.Word, target, ExportMode.Editable);
            Assert.True(result.Success);
            using var doc = WordprocessingDocument.Open(target, false);
            var text = doc.MainDocumentPart!.Document.InnerText;
            foreach (var line in expected) Assert.Contains(line, text);
            Assert.Empty(doc.MainDocumentPart.ImageParts);
            Assert.Equal(0, result.FidelityPageCount);
            Assert.Contains(result.Warnings, warning => warning.Contains("texto OCR pode conter erros"));
            Assert.DoesNotContain(result.Warnings, warning => warning.Contains("sai como imagem"));
            Assert.DoesNotContain("sai como imagem", File.ReadAllText(result.ReportPath!));
        }
        finally { File.Delete(target); }
    }
    [Fact]
    public void PowerPoint_EditablePackageIsValidAndKeepsText()
    {
        var destino = Temporario(".pptx");
        try
        {
            new OfficeExportPipeline().Export(Corpus("sample-01-texto-1pagina.pdf"),
                OfficeExportFormat.PowerPoint, destino, ExportMode.Editable);
            using var doc = PresentationDocument.Open(destino, false);
            AssertPresentationRelationships(doc);
            Assert.Contains("Amostra 01", doc.PresentationPart!.SlideParts.Single().Slide.InnerText);
            var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc).ToList();
            Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => e.Description)));
        }
        finally { File.Delete(destino); }
    }

    [Fact]
    public void PowerPoint_DefaultFidelity_EmbedsRenderedDigitalPage()
    {
        var destino = Temporario(".pptx");
        try
        {
            var result = new OfficeExportPipeline().Export(
                Corpus("sample-01-texto-1pagina.pdf"), OfficeExportFormat.PowerPoint, destino);
            Assert.True(result.Success);
            Assert.Empty(result.Warnings);
            using var doc = PresentationDocument.Open(destino, false);
            AssertPresentationRelationships(doc);
            var slide = Assert.Single(doc.PresentationPart!.SlideParts);
            Assert.NotEmpty(slide.ImageParts);
            Assert.Empty(slide.Slide.Descendants<DocumentFormat.OpenXml.Presentation.Shape>());
            Assert.Equal(1, result.FidelityPageCount);
            var fill = Assert.Single(slide.Slide.Descendants<DocumentFormat.OpenXml.Drawing.FillRectangle>());
            Assert.True(fill.Left!.Value > 0);
            var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc).ToList();
            Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Path?.XPath}: {e.Description}")));
        }
        finally { File.Delete(destino); }
    }

    [Fact]
    public void Excel_PreservesCodesAndNumericPricesInActualPackage()
    {
        var destino = Temporario(".xlsx");
        try
        {
            var result = new OfficeExportPipeline().Export(
                Corpus("hard-14-tabela-grade.pdf"), OfficeExportFormat.Excel, destino);
            Assert.True(result.Success);
            using var doc = SpreadsheetDocument.Open(destino, false);
            var cells = doc.WorkbookPart!.WorksheetParts.Single().Worksheet
                .Descendants<DocumentFormat.OpenXml.Spreadsheet.Cell>().ToDictionary(c => c.CellReference!.Value!);
            Assert.Equal("001", cells["A2"].InnerText);
            Assert.Equal("002", cells["A3"].InnerText);
            Assert.Equal(DocumentFormat.OpenXml.Spreadsheet.CellValues.InlineString, cells["A2"].DataType!.Value);
            Assert.Equal(DocumentFormat.OpenXml.Spreadsheet.CellValues.Number, cells["C2"].DataType!.Value);
            Assert.Equal("4.5", cells["C2"].InnerText);
        }
        finally { File.Delete(destino); }
    }

    private static void AssertPresentationRelationships(PresentationDocument document)
    {
        var presentation = document.PresentationPart!;
        var master = Assert.Single(presentation.SlideMasterParts);
        Assert.NotNull(master.ThemePart);
        Assert.Equal(master.ThemePart.Uri, presentation.ThemePart!.Uri);
        foreach (var slide in presentation.SlideParts)
        {
            var layout = slide.SlideLayoutPart;
            Assert.NotNull(layout);
            Assert.NotNull(layout.SlideMasterPart);
            Assert.Equal(master.Uri, layout.SlideMasterPart.Uri);
            Assert.Contains(master.SlideLayoutParts, owned => owned.Uri == layout.Uri);
        }
    }

    private static string Temporario(string extensao) =>
        Path.Combine(Path.GetTempPath(), $"fase6-{Guid.NewGuid():N}{extensao}");

    private static string Corpus(string nome) => AnalysisTestSupport.CorpusPath(nome);

    // ------------------------------------------------------------- Word ----

    [Fact]
    public void Word_ExportaPdfRealComTextoEditavel()
    {
        var destino = Temporario(".docx");
        var origem = Corpus("real-04-word-2paginas.pdf");

        try
        {
            var resultado = new OfficeExportPipeline().Export(
                origem, OfficeExportFormat.Word, destino);

            Assert.True(resultado.Success);
            Assert.Equal(destino, resultado.OutputPath);
            Assert.True(File.Exists(destino), "o DOCX nao foi gravado");
            Assert.Equal(0, resultado.FidelityPageCount);

            // O que o DoD pede nao e "gerou arquivo": e que o TEXTO esteja la, em
            // paragrafos de verdade. Um DOCX que fosse a pagina como imagem
            // passaria no File.Exists e falharia aqui.
            using var docx = WordprocessingDocument.Open(destino, false);
            var corpo = docx.MainDocumentPart!.Document.Body!;
            var paragrafos = corpo.Descendants<DocumentFormat.OpenXml.Wordprocessing.Paragraph>().Count();

            Assert.True(paragrafos > 5, $"poucos paragrafos no DOCX: {paragrafos}");

            // O trecho conferido sai do proprio layout lido do PDF: e o texto que
            // o motor enxergou que tem de aparecer no arquivo.
            var layout = new LayoutEngine().Build(new PdfAnalyzer().Analyze(origem));
            var trecho = layout.Pages
                .SelectMany(p => p.AllBlocks)
                .SelectMany(b => b.Spans)
                .Select(s => s.Text.Trim())
                .FirstOrDefault(t => t.Length >= 20);

            Assert.False(string.IsNullOrEmpty(trecho), "o layout do corpus nao tem trecho longo");
            Assert.Contains(trecho!, corpo.InnerText, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(destino))
            {
                File.Delete(destino);
            }
        }
    }

    [Fact]
    public void Word_GravaRelatorioDeConfiancaAoLadoDoArquivo()
    {
        var destino = Temporario(".docx");

        try
        {
            var resultado = new OfficeExportPipeline().Export(
                Corpus("real-01-chromium.pdf"), OfficeExportFormat.Word, destino);

            Assert.NotNull(resultado.ReportPath);
            Assert.True(File.Exists(resultado.ReportPath), "o relatorio nao foi gravado");
            Assert.Contains("Relatorio", File.ReadAllText(resultado.ReportPath!));

            File.Delete(resultado.ReportPath!);
        }
        finally
        {
            if (File.Exists(destino))
            {
                File.Delete(destino);
            }
        }
    }

    [Fact]
    public void Word_ModoEditavel_NaoMandaPaginaNenhumaParaImagem()
    {
        var destino = Temporario(".docx");

        try
        {
            var resultado = new OfficeExportPipeline().Export(
                Corpus("real-03-excel.pdf"),
                OfficeExportFormat.Word,
                destino,
                ExportMode.Editable);

            Assert.True(resultado.Success);
            Assert.Equal(0, resultado.FidelityPageCount);
        }
        finally
        {
            if (File.Exists(destino))
            {
                File.Delete(destino);
            }
        }
    }

    // ------------------------------------------------------------ Excel ----

    [Fact]
    public void Excel_ExportaTabelaDoPdfReal()
    {
        var destino = Temporario(".xlsx");

        try
        {
            var resultado = new OfficeExportPipeline().Export(
                Corpus("real-03-excel.pdf"), OfficeExportFormat.Excel, destino);

            Assert.True(resultado.Success, resultado.Refusal);
            Assert.Null(resultado.Refusal);
            Assert.True(resultado.TableCount > 0);
            Assert.True(resultado.SheetCount > 0);
            Assert.True(File.Exists(destino), "o XLSX nao foi gravado");
        }
        finally
        {
            if (File.Exists(destino))
            {
                File.Delete(destino);
            }
        }
    }

    /// <summary>
    /// Sem tabela o exportador recusa e <b>nao grava</b> — e quem chama precisa
    /// receber o motivo, nao um arquivo vazio.
    /// </summary>
    [Fact]
    public void Excel_SemTabela_RecusaComMotivoESemArquivo()
    {
        var destino = Temporario(".xlsx");

        try
        {
            var resultado = new OfficeExportPipeline().Export(
                Corpus("sample-01-texto-1pagina.pdf"), OfficeExportFormat.Excel, destino);

            Assert.False(resultado.Success);
            Assert.NotNull(resultado.Refusal);
            Assert.Contains("tabela", resultado.Refusal!, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(destino), "arquivo enganoso gravado sem tabela");
        }
        finally
        {
            if (File.Exists(destino))
            {
                File.Delete(destino);
            }
        }
    }

    // ------------------------------------------------------- PowerPoint ----

    [Fact]
    public void PowerPoint_ExportaUmSlidePorPagina()
    {
        var destino = Temporario(".pptx");

        try
        {
            var resultado = new OfficeExportPipeline().Export(
                Corpus("real-04-word-2paginas.pdf"), OfficeExportFormat.PowerPoint, destino);

            Assert.True(resultado.Success, resultado.Refusal);
            Assert.True(File.Exists(destino), "o PPTX nao foi gravado");
            Assert.Equal(2, resultado.SlideCount);
        }
        finally
        {
            if (File.Exists(destino))
            {
                File.Delete(destino);
            }
        }
    }

    // ------------------------------------------------- parametros invalidos ----

    [Fact]
    public void CaminhoVazio_EhRecusadoAntesDeLerNada()
    {
        var pipeline = new OfficeExportPipeline();

        Assert.Throws<ArgumentException>(() =>
            pipeline.Export(" ", OfficeExportFormat.Word, Temporario(".docx")));

        Assert.Throws<ArgumentException>(() =>
            pipeline.Export(Corpus("real-01-chromium.pdf"), OfficeExportFormat.Word, " "));
    }
}
