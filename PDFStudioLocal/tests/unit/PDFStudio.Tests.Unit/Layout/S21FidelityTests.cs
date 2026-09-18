using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using PDFStudio.Analysis;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PDFStudio.Tests.Unit.Layout;

/// <summary>
/// S21 — os dois modos: <c>Editavel</c> (padrao) e <c>Fidelidade</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que o modo Fidelidade promete.</b> Uma pagina que nao pode sair como
/// texto sem risco (digitalizacao, analise falha, texto de baixa confianca) sai
/// como <b>imagem da pagina inteira</b> — trocar fidelidade visual por texto
/// errado e o pior negocio possivel numa digitalizacao.
/// </para>
/// <para>
/// <b>A decisao nao e do exportador.</b> Quem diz "esta pagina e um scan" e o
/// motor de layout, usando o classificador da S08; o exportador so decide se ha
/// como rasterizar. Uma segunda avaliacao dentro do exportador divergiria da
/// primeira no dia em que a regra mudasse.
/// </para>
/// </remarks>
public class S21FidelityTests
{
    /// <summary>Fonte de imagem de pagina que devolve um PNG solido conhecido.</summary>
    private sealed class FakePageImages : IPageImageSource
    {
        public int Calls { get; private set; }

        public bool TryGetPageImage(int pageIndex, out LayoutPageImage image)
        {
            Calls++;
            image = new LayoutPageImage(
                SyntheticPdf.MakeSolidPng(8, 8, new SKColor(200, 30, 30)),
                595,
                842);

            return true;
        }
    }

    [Fact]
    public void ModoEditavel_NaoGravaImagemDePagina()
    {
        var document = S21.Build(S21.HeadingAndBody());
        var fonte = new FakePageImages();

        using var docx = Exportar(document, new WordExporter(fonte), ExportMode.Editable);

        Assert.Equal(0, fonte.Calls);
        Assert.Empty(docx.MainDocumentPart!.ImageParts);
    }

    [Fact]
    public void ModoFidelidade_SemPaginaDeRisco_NaoRasteriza()
    {
        // Nenhuma pagina foi marcada: o modo Fidelidade nao tem o que fazer, e
        // rasterizar assim mesmo seria trabalho jogado fora.
        var document = S21.Build(S21.HeadingAndBody());
        var fonte = new FakePageImages();

        using var docx = Exportar(document, new WordExporter(fonte), ExportMode.Fidelity);

        Assert.Equal(0, fonte.Calls);
        Assert.Empty(docx.MainDocumentPart!.ImageParts);
    }

    [Fact]
    public void ModoFidelidade_ComPaginaDeRisco_GravaAImagemDaPagina()
    {
        var document = S21.Build(S21.HeadingAndBody());
        var paginaDeRisco = ComPaginaDeRisco(document);
        var fonte = new FakePageImages();

        using var docx = Exportar(paginaDeRisco, new WordExporter(fonte), ExportMode.Fidelity);

        Assert.Equal(1, fonte.Calls);
        Assert.Single(docx.MainDocumentPart!.ImageParts);

        var body = docx.MainDocumentPart.Document.Body!;
        Assert.Single(body.Descendants<W.Drawing>());
    }

    [Fact]
    public void ModoFidelidade_SemFonte_Rasterizar_NaoDa_EntaoDegradaComAviso()
    {
        // Sem fonte de render, a pagina cai para texto e o relatorio diz por que.
        // Uma pagina em branco no lugar do scan seria pior que o texto ruim.
        var document = ComPaginaDeRisco(S21.Build(S21.HeadingAndBody()));

        using var docx = Exportar(document, new WordExporter(pages: null), ExportMode.Fidelity);

        var report = LerRelatorio(document, new WordExporter(pages: null), ExportMode.Fidelity);

        Assert.Equal(0, report.PagesInFidelityMode);
        Assert.Contains(report.Warnings, w => w.Contains("nao ha imagem de pagina", StringComparison.Ordinal));
        Assert.NotEmpty(docx.MainDocumentPart!.Document.Body!.Descendants<W.Paragraph>());
    }

    [Fact]
    public void Relatorio_DizQuantasPaginasSaemComoImagem()
    {
        var document = ComPaginaDeRisco(S21.Build(S21.HeadingAndBody()));

        var report = LerRelatorio(document, new WordExporter(new FakePageImages()), ExportMode.Fidelity);

        Assert.Equal(1, report.PagesInFidelityMode);
    }

    [Fact]
    public void Corpus_Digitalizacao_EntraNaListaDeFidelidade()
    {
        var modelo = new PdfAnalyzer().Analyze(
            Path.Combine(AnalysisTestSupport.CorpusDirectory, "hard-11-scan-com-camada-ocr.pdf"));

        var report = new LayoutEngine().Build(modelo).Report;

        Assert.NotEmpty(report.FidelityPages);
        Assert.Contains(0, report.FidelityPages);
    }

    [Fact]
    public void Corpus_TextoNormal_NaoEntraNaListaDeFidelidade()
    {
        var modelo = new PdfAnalyzer().Analyze(
            Path.Combine(AnalysisTestSupport.CorpusDirectory, "sample-01-texto-1pagina.pdf"));

        var report = new LayoutEngine().Build(modelo).Report;

        Assert.Empty(report.FidelityPages);
    }

    /// <summary>
    /// Marca a primeira pagina como "de risco", sem precisar de um scan de
    /// verdade no teste.
    /// </summary>
    /// <remarks>
    /// <b>A lista e do motor, e o teste a respeita.</b> Fabricar um
    /// <c>LayoutReport</c> a mao seria testar o exportador contra uma entrada que
    /// o motor nunca produz; aqui a unica coisa trocada e a lista de paginas de
    /// risco, que e exatamente o contrato entre os dois.
    /// </remarks>
    private static LayoutDocument ComPaginaDeRisco(LayoutDocument document) =>
        document with { Report = document.Report with { FidelityPages = [0] } };

    private static WordprocessingDocument Exportar(
        LayoutDocument document,
        WordExporter exporter,
        ExportMode mode)
    {
        var caminho = Path.Combine(Path.GetTempPath(), $"s21-{Guid.NewGuid():N}.docx");

        try
        {
            exporter.Export(document, caminho, new WordExportOptions { Mode = mode, WriteReport = false });
            return WordprocessingDocument.Open(caminho, false);
        }
        finally
        {
            // O arquivo so pode ser apagado depois do teste; o `using` do
            // chamador fecha o pacote. Deixa no temp: e um arquivo por teste.
        }
    }

    private static LayoutReport LerRelatorio(
        LayoutDocument document,
        WordExporter exporter,
        ExportMode mode)
    {
        var caminho = Path.Combine(Path.GetTempPath(), $"s21-{Guid.NewGuid():N}.docx");
        var resultado = exporter.Export(document, caminho, new WordExportOptions { Mode = mode, WriteReport = false });

        return resultado.Report;
    }

    [Fact]
    public void DocumentoExportado_PassaNoValidadorDeSchema()
    {
        // O DoD exige abrir no Word sem erro de reparo. O validador de schema e a
        // parte disso que roda em teste; a abertura no Word de verdade esta em
        // `artifacts/analysis/s21/word-com.txt`.
        var document = ComPaginaDeRisco(S21.Build(S21.HeadingAndBody()));

        using var docx = Exportar(document, new WordExporter(new FakePageImages()), ExportMode.Fidelity);

        Assert.Empty(new OpenXmlValidator().Validate(docx));
    }
}
