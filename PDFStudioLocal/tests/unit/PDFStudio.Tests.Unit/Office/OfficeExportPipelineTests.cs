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
