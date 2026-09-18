using System.Diagnostics;
using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using Xunit;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Classificacao de pagina (S08).
/// </summary>
/// <remarks>
/// <para>
/// O corpus tem <b>uma amostra por classe</b> de proposito: sem um caso real de
/// cada classe a Definicao de pronto da S08 so poderia ser <i>presumida</i>, e o
/// contrato §8 proibe isso. `hard-11..15` foram geradas para isso.
/// </para>
/// <para>
/// As armadilhas que nao dependem do corpus (pagina em branco, falha de
/// analise, cobertura por uniao, `/AcroForm` vazio) sao testadas com
/// <see cref="PageModel"/> construido a mao — e o unico jeito de simular a falha
/// sem quebrar um arquivo de proposito.
/// </para>
/// </remarks>
public sealed class PageClassifierTests
{
    private readonly ITestOutputHelper _output;

    public PageClassifierTests(ITestOutputHelper output) => _output = output;

    private static PageClassifier Classifier => new();

    private static PageClassification ClassifyCorpus(string fileName, int pageIndex = 0) =>
        new PageClassificationIndex(Classifier).Get(AnalysisTestSupport.Analyze(fileName).Pages[pageIndex]);

    // =======================================================================
    // Uma amostra por classe
    // =======================================================================

    [Fact]
    public void Sample01_TextoVetorial_DigitalSemOcr()
    {
        var c = ClassifyCorpus("sample-01-texto-1pagina.pdf");

        Assert.Equal(PageKind.Digital, c.Kind);
        Assert.False(c.RequiresOcr);
        Assert.Equal(4, c.TextBlockCount);
        Assert.Equal(1.0, c.Confidence, 3);
    }

    [Fact]
    public void Hard11_ScanComCamadaOcr_ScannedEExigeOcr()
    {
        var c = ClassifyCorpus("hard-11-scan-com-camada-ocr.pdf");

        Assert.Equal(PageKind.Scanned, c.Kind);
        Assert.True(c.RequiresOcr);
        Assert.True(c.HasOcrLayer);
        Assert.True(c.HasLargeImage);

        // 565x812 de uma pagina 595x842 = 91,6%.
        Assert.InRange(c.ImageCoverageRatio, 0.90, 0.93);

        // O rodape do scanner e texto visivel — e mesmo assim a pagina e SCANNED
        // (armadilha nº 12: a cobertura de imagem domina a presenca de texto).
        Assert.Equal(1, c.TextBlockCount);
        Assert.Equal(2, c.InvisibleTextBlockCount);
    }

    [Fact]
    public void Hard12_VetorialSemTexto_Vector()
    {
        var c = ClassifyCorpus("hard-12-vetorial-sem-texto.pdf");

        Assert.Equal(PageKind.Vector, c.Kind);
        Assert.True(c.VectorCount >= PageClassifier.VectorPathThreshold);
        Assert.Equal(0, c.TextBlockCount);
        Assert.False(c.RequiresOcr);
    }

    [Fact]
    public void Hard13_FormularioComWidgets_Form()
    {
        var c = ClassifyCorpus("hard-13-formulario-widgets.pdf");

        Assert.Equal(PageKind.Form, c.Kind);
        Assert.Equal(2, c.FormWidgetCount);

        var page = AnalysisTestSupport.Analyze("hard-13-formulario-widgets.pdf").Pages[0];
        Assert.True(page.HasAcroForm);
    }

    [Fact]
    public void Hard14_GradeDeTexto_TabelaComoIndicio()
    {
        var c = ClassifyCorpus("hard-14-tabela-grade.pdf");

        Assert.Equal(PageKind.TableHeavy, c.Kind);
        Assert.Equal(9, c.TextBlockCount);
        Assert.False(c.RequiresOcr);

        // O DoD exige que o motivo deixe claro que e INDICIO, nao diagnostico.
        Assert.Contains("indício", c.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Hard15_ImagemGrandeComTextoVisivel_Mixed()
    {
        var c = ClassifyCorpus("hard-15-misto-imagem-texto.pdf");

        Assert.Equal(PageKind.Mixed, c.Kind);
        Assert.True(c.HasLargeImage);
        Assert.InRange(c.ImageCoverageRatio, 0.55, 0.65);
        Assert.True(c.TextBlockCount >= 4);
        Assert.False(c.RequiresOcr);
    }

    // =======================================================================
    // Armadilhas (DoD complementar)
    // =======================================================================

    /// <summary>
    /// Armadilha nº 1: texto invisivel nao pode inflacionar a contagem.
    /// </summary>
    /// <remarks>
    /// Leitura do DoD: "<c>hard-05</c> nao e classificado como DIGITAL <b>por
    /// causa</b> do texto invisivel". O <c>hard-05</c> tem, alem dos dois blocos
    /// invisiveis, dois blocos de texto <b>visivel</b> de verdade (o <c>Tr 0</c> e
    /// o texto depois do clipping) — entao DIGITAL e a resposta correta. O que o
    /// item exige e que a contagem que sustenta a classe seja a de texto visivel,
    /// e que o invisivel apareca separado. E o que este teste trava.
    /// </remarks>
    [Fact]
    public void Hard05_TextoInvisivelNaoInflacionaAContagem()
    {
        var c = ClassifyCorpus("hard-05-tr3-tr7.pdf");

        Assert.Equal(2, c.TextBlockCount);
        Assert.Equal(2, c.InvisibleTextBlockCount);

        // Sem imagem de pagina inteira nao ha camada OCR: invisivel aqui e
        // efeito de render (Tr 3), nao digitalizacao.
        Assert.False(c.HasOcrLayer);
        Assert.False(c.RequiresOcr);
    }

    /// <summary>
    /// Armadilha nº 3: area da pagina e do CropBox, com /Rotate trocando
    /// largura e altura.
    /// </summary>
    [Fact]
    public void Hard10_Rotacao_AreaVemDoCropBoxComLarguraAlturaTrocadas()
    {
        var page = AnalysisTestSupport.Analyze("hard-10-rotacionado-misto.pdf").Pages[0];

        Assert.Equal(90, page.Rotation);
        Assert.Equal(595, page.CropBox.Width, 1);
        Assert.Equal(842, page.CropBox.Height, 1);

        // Exibido: trocado.
        Assert.Equal(842, page.WidthPt, 1);
        Assert.Equal(595, page.HeightPt, 1);

        // Area e invariante a rotacao: CropBox e exibido tem que dar o mesmo.
        Assert.Equal(page.CropBox.Width * page.CropBox.Height, page.WidthPt * page.HeightPt, 1);
    }

    [Fact]
    public void PaginaEmBranco_Blank_NaoDigital()
    {
        var c = Classifier.Classify(Page());

        Assert.Equal(PageKind.Blank, c.Kind);
        Assert.False(c.RequiresOcr);
        Assert.NotEqual(PageKind.Digital, c.Kind);
    }

    /// <summary>
    /// Armadilha nº 8: falha parcial nao pode virar classe otimista.
    /// </summary>
    /// <remarks>
    /// <c>AnalysisFailed</c> e uma unica marca, entao o classificador nao
    /// distingue a origem da falha — o que ele tem que garantir e que a marca
    /// <b>vence</b> qualquer outra evidencia. O <c>PdfAnalyzer</c> a levanta em
    /// dois pontos (a pagina inteira falhou, a contagem de widgets falhou); nos
    /// dois a pagina chega com zero texto, zero imagem e zero path —
    /// indistinguivel de uma pagina em branco. Sem a marca, "Blank" (ou pior,
    /// "Digital") seria devolvido, e o usuario so descobriria o problema na S19.
    /// </remarks>
    [Fact]
    public void FalhaSimulada_Unknown_NuncaDigitalNemBlank()
    {
        var c = Classifier.Classify(Page(failed: true));

        Assert.Equal(PageKind.Unknown, c.Kind);
        Assert.Equal(0, c.Confidence);
        Assert.NotEqual(PageKind.Digital, c.Kind);
        Assert.NotEqual(PageKind.Blank, c.Kind);
        Assert.False(string.IsNullOrWhiteSpace(c.Reason));
    }

    [Fact]
    public void AcroFormVazio_NaoEFormulario()
    {
        // /AcroForm no Catalog com /Fields vazio: varias bibliotecas deixam o
        // dicionario la sem nenhum campo. Sem widget, nao e FORM.
        var page = Page(acroForm: true, texts: [Text(0, "p0/t0", 60, 700, 200, 14)]);
        var c = Classifier.Classify(page);

        Assert.Equal(0, page.FormWidgetCount);
        Assert.NotEqual(PageKind.Form, c.Kind);
        Assert.Equal(PageKind.Digital, c.Kind);
    }

    /// <summary>
    /// Cobertura e <b>uniao</b> de areas, nao soma: duas imagens sobrepostas nao
    /// cobrem o dobro.
    /// </summary>
    [Fact]
    public void CoberturaDeImagem_UsaUniao_NaoSoma()
    {
        // Duas imagens de 300x400 na mesma posicao: a area coberta e 300x400 =
        // 120.000 de 595x842 = 23,9%. Somadas dariam 47,9%.
        var overlapped = Page(images:
        [
            Image(0, "p0/i0", 100, 200, 300, 400),
            Image(0, "p0/i1", 100, 200, 300, 400),
        ]);

        var c = Classifier.Classify(overlapped);
        var expected = (300.0 * 400) / (595.0 * 842);

        Assert.Equal(expected, c.ImageCoverageRatio, 3);
    }

    /// <summary>
    /// Imagem que extrapola a pagina e recortada: cobertura nunca passa de 1.
    /// </summary>
    [Fact]
    public void CoberturaDeImagem_RecortaNaPagina()
    {
        var page = Page(images: [Image(0, "p0/i0", -500, -500, 3000, 3000)]);
        var c = Classifier.Classify(page);

        Assert.Equal(1.0, c.ImageCoverageRatio, 3);
        Assert.Equal(PageKind.Scanned, c.Kind);
    }

    /// <summary>
    /// Armadilha nº 4: <c>MIXED</c> e <b>sobreposicao</b>, nao "existe imagem e
    /// existe texto".
    /// </summary>
    /// <remarks>
    /// Uma faixa de cor de fundo com o texto em outro lugar nao e digitalizacao
    /// com camada de texto. Se esta regressar para "tem imagem grande e tem
    /// texto", a S09 desenha caixa de edicao sobre uma imagem que nao tem nada a
    /// ver com o texto — e a barra de status sugere OCR indevidamente.
    /// </remarks>
    [Fact]
    public void ImagemGrandeSemTextoPorCima_NaoE_Mixed()
    {
        // Imagem 400x760 em (20,40): cobre 60,7% da pagina. O texto fica a
        // direita dela (x=440 > 420), sem encostar.
        var page = Page(
            texts: [Text(0, "p0/t0", 440, 700, 140, 14)],
            images: [Image(0, "p0/i0", 20, 40, 400, 760)]);

        var c = Classifier.Classify(page);

        Assert.True(c.HasLargeImage);
        Assert.NotEqual(PageKind.Mixed, c.Kind);
        Assert.Equal(PageKind.Digital, c.Kind);

        // O motivo nao pode afirmar "sem imagem de pagina inteira" — ha uma.
        Assert.DoesNotContain("sem imagem", c.Reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>O caso positivo do par anterior: o mesmo layout, com o texto sobre a imagem.</summary>
    [Fact]
    public void ImagemGrandeComTextoPorCima_E_Mixed()
    {
        var page = Page(
            texts: [Text(0, "p0/t0", 60, 700, 200, 14)],
            images: [Image(0, "p0/i0", 20, 40, 400, 760)]);

        var c = Classifier.Classify(page);

        Assert.Equal(PageKind.Mixed, c.Kind);
        Assert.True(c.HasLargeImage);
        Assert.False(c.RequiresOcr);
    }

    /// <summary>
    /// Texto <b>invisivel</b> nao conta como sobreposicao: a camada OCR de um scan
    /// nao pode transformar SCANNED em MIXED.
    /// </summary>
    [Fact]
    public void ImagemGrandeComApenasTextoInvisivel_NaoE_Mixed()
    {
        var page = Page(
            texts: [Text(0, "p0/t0", 60, 700, 200, 14, invisible: true)],
            images: [Image(0, "p0/i0", 20, 40, 400, 760)]);

        var c = Classifier.Classify(page);

        Assert.NotEqual(PageKind.Mixed, c.Kind);
        Assert.True(c.HasLargeImage);
    }

    /// <summary>Duas colunas de texto tambem "alinham" — nao podem virar TABLE_HEAVY.</summary>
    [Fact]
    public void DuasColunasDeTexto_NaoE_TabelaHeavy()
    {
        var texts = new List<TextObject>();
        for (var row = 0; row < 8; row++)
        {
            texts.Add(Text(0, $"p0/l{row}", 60, 700 - (row * 20), 200, 12));
            texts.Add(Text(0, $"p0/r{row}", 320, 700 - (row * 20), 200, 12));
        }

        var c = Classifier.Classify(Page(texts: texts));

        Assert.NotEqual(PageKind.TableHeavy, c.Kind);
        Assert.Equal(PageKind.Digital, c.Kind);
    }

    /// <summary>Confianca de SCANNED e a cobertura medida, nao um numero escolhido.</summary>
    [Fact]
    public void ConfiancaDeScanned_EhACoberturaMedida()
    {
        var c = ClassifyCorpus("hard-11-scan-com-camada-ocr.pdf");

        Assert.Equal(c.ImageCoverageRatio, c.Confidence, 6);
    }

    [Fact]
    public void TodaRazao_EhLegivelPorHumano()
    {
        foreach (var file in AnalysisTestSupport.CorpusFiles)
        {
            foreach (var page in AnalysisTestSupport.Analyze(Path.GetFileName(file)).Pages)
            {
                var c = Classifier.Classify(page);

                Assert.False(string.IsNullOrWhiteSpace(c.Reason));
                Assert.True(c.Reason.Length >= 20, $"Motivo curto demais em {file}: \"{c.Reason}\"");

                // Nao pode ser codigo de erro: sem snake_case, sem "error"/"fail".
                Assert.DoesNotContain('_', c.Reason);
                Assert.DoesNotContain("error", c.Reason, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("fail", c.Reason, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // =======================================================================
    // Determinismo e cache
    // =======================================================================

    [Fact]
    public void MesmoPdf_MesmaClasse_Sempre()
    {
        var first = ClassifyCorpus("hard-11-scan-com-camada-ocr.pdf");
        var second = ClassifyCorpus("hard-11-scan-com-camada-ocr.pdf");

        Assert.Equal(first.Kind, second.Kind);
        Assert.Equal(first.Confidence, second.Confidence, 6);
        Assert.Equal(first.Reason, second.Reason);
    }

    [Fact]
    public void Index_DevolveOMesmoObjetoDoCache()
    {
        var index = new PageClassificationIndex(Classifier);
        var page = Page(texts: [Text(0, "p0/t0", 60, 700, 200, 14)]);

        var first = index.Get(page);
        var second = index.Get(page);

        Assert.Same(first, second);
        Assert.Equal(1, index.Count);

        index.Invalidate(page.PageIndex);
        Assert.Equal(0, index.Count);
    }

    // =======================================================================
    // Tempo (DoD: medir em documento de 500 paginas)
    // =======================================================================

    [Fact]
    public void DocumentoDe500Paginas_ClassificacaoSob2Segundos()
    {
        var pages = new List<PageModel>(500);
        for (var i = 0; i < 500; i++)
        {
            pages.Add(Page(
                i,
                texts:
                [
                    Text(i, $"p{i}/t0", 60, 700, 200, 14),
                    Text(i, $"p{i}/t1", 60, 660, 240, 14),
                    Text(i, $"p{i}/t2", 60, 620, 180, 14),
                ]));
        }

        var document = new PdfDocumentModel { FilePath = "sintetico-500-paginas.pdf", PageCount = 500, Pages = pages };
        var index = new PageClassificationIndex(Classifier);

        var stopwatch = Stopwatch.StartNew();
        var results = index.ClassifyAll(document);
        stopwatch.Stop();

        Assert.Equal(500, results.Count);
        Assert.All(results, r => Assert.Equal(PageKind.Digital, r.Kind));

        var report = string.Create(
            CultureInfo.InvariantCulture,
            $"Classificacao de 500 paginas: {stopwatch.Elapsed.TotalMilliseconds:0} ms " +
            $"({stopwatch.Elapsed.TotalMilliseconds / 500:0.000} ms/pagina). " +
            $"Limite do DoD: 2000 ms. " +
            $"{(stopwatch.Elapsed.TotalMilliseconds > 2000 ? "EXCEDEU — tem que ser assincrona" : "cabe na abertura, sincrona")}.");

        var directory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "classification");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "tempo-500-paginas.txt"), report);

        _output.WriteLine(report);

        Assert.True(
            stopwatch.Elapsed.TotalMilliseconds < 2000,
            $"Classificar 500 paginas levou {stopwatch.Elapsed.TotalMilliseconds:0} ms (limite: 2000 ms).");
    }

    // =======================================================================
    // Evidencia: levantamento de todo o corpus
    // =======================================================================

    /// <summary>
    /// Gera `artifacts/analysis/classification/levantamento.md` — a tabela que
    /// sustenta a revisao manual do DoD ("todo PDF do corpus classificado
    /// corretamente").
    /// </summary>
    [Fact]
    public void Levantamento_DeTodasAsAmostras()
    {
        var classifier = Classifier;
        var report = new StringBuilder();

        report.AppendLine("| amostra | pag | classe | conf | txt vis | txt invis | img | path | cobertura | OCR | motivo |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");

        foreach (var file in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(file));
            var index = new PageClassificationIndex(classifier);

            foreach (var page in model.Pages)
            {
                var c = index.Get(page);
                report.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"| {Path.GetFileName(file)} | {c.PageIndex} | {c.Kind} | {c.Confidence:0.00} | " +
                    $"{c.TextBlockCount} | {c.InvisibleTextBlockCount} | {c.ImageCount} | {c.VectorCount} | " +
                    $"{c.ImageCoverageRatio:P1} | {(c.RequiresOcr ? "sim" : "nao")} | {c.Reason} |"));
            }
        }

        var directory = Path.Combine(AnalysisTestSupport.ArtifactsDirectory, "classification");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "levantamento.md"), report.ToString());

        _output.WriteLine(report.ToString());
    }

    // =======================================================================
    // Construtores de PageModel para os casos que o corpus nao cobre
    // =======================================================================

    private static PageModel Page(
        int index = 0,
        IEnumerable<TextObject>? texts = null,
        IEnumerable<ImageObject>? images = null,
        IEnumerable<VectorPath>? paths = null,
        int widgets = 0,
        bool acroForm = false,
        bool failed = false) => new()
        {
            PageIndex = index,
            WidthPt = 595,
            HeightPt = 842,
            Rotation = 0,
            MediaBox = new ModelBounds(0, 0, 595, 842),
            CropBox = new ModelBounds(0, 0, 595, 842),
            TextObjects = texts?.ToList() ?? [],
            ImageObjects = images?.ToList() ?? [],
            VectorPaths = paths?.ToList() ?? [],
            FormWidgetCount = widgets,
            HasAcroForm = acroForm,
            AnalysisFailed = failed,
        };

    private static TextObject Text(
        int page,
        string id,
        double left,
        double bottom,
        double width,
        double height,
        bool invisible = false,
        double confidence = 1.0) => new()
        {
            Id = id,
            PageIndex = page,
            BoundingBox = new ModelBounds(left, bottom, width, height),
            OriginalText = "texto",
            CurrentText = "texto",
            TextRenderMode = invisible ? TextRenderMode.Invisible : TextRenderMode.Fill,
            Confidence = confidence,
        };

    private static ImageObject Image(
        int page,
        string id,
        double left,
        double bottom,
        double width,
        double height) => new()
        {
            Id = id,
            PageIndex = page,
            BoundingBox = new ModelBounds(left, bottom, width, height),
        };
}
