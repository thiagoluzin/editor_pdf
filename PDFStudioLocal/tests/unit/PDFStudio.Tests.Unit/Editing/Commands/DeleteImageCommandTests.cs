using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.Unit.Editing.Commands;

/// <summary>
/// S14b — <see cref="DeleteImageCommand"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>O defeito que estes testes existem para pegar.</b> Apagar uma imagem pode
/// "funcionar" na tela e nao sair do PDF: se o comando tirasse a imagem da lista
/// em vez de marca-la, o <c>EditPlanBuilder</c> nao veria nada para gravar, o
/// <c>Do</c> ficaria no content stream e o Save responderia "ok" com a imagem
/// ainda la. Por isso o teste que importa nao e "a imagem sumiu da tela" — e
/// <see cref="A_gravacao_enxerga_a_imagem_apagada"/>, que olha a lista de planos
/// que a gravacao recebe.
/// </para>
/// <para>
/// <b>Nunca usar <c>AnalysisTestSupport.Analyze</c> aqui.</b> Ele devolve um
/// modelo do cache compartilhado, e o xUnit roda classes em paralelo: mutar
/// aquele objeto envenenaria os outros testes da suite. Estes testes analisam o
/// arquivo na hora (<see cref="FreshPage"/>).
/// </para>
/// <para>
/// <b>Guarda de vacuidade.</b> Todo teste confere que a pagina tem imagem e que
/// o bloco de texto existe antes de medir — sem isso, "0 imagens, 0 erros"
/// passaria como sucesso.
/// </para>
/// </remarks>
public sealed class DeleteImageCommandTests : IDisposable
{
    private const string MixedImageText = "hard-15-misto-imagem-texto.pdf";

    private readonly string _dir = Directory.CreateTempSubdirectory("s14b-delete-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario de teste: nao vale derrubar a suite por isso.
        }
    }

    // -------------------------------------------------------------------
    //  O efeito no modelo
    // -------------------------------------------------------------------

    [Fact]
    public void Execute_marca_a_imagem_como_apagada()
    {
        var (page, image) = FreshPage(MixedImageText);
        Assert.False(image.IsModified);

        new DeleteImageCommand(page, image).Execute();

        Assert.True(image.IsDeleted);
        Assert.True(image.IsModified);
    }

    [Fact]
    public void Apagar_nao_tira_a_imagem_da_lista()
    {
        var (page, image) = FreshPage(MixedImageText);
        var antes = page.ImageObjects.Count;

        new DeleteImageCommand(page, image).Execute();

        // A imagem FICA na lista. E o que permite o EditPlanBuilder ver que ela
        // foi apagada; tirando da lista, nenhum plano sairia e o Do continuaria
        // no arquivo (o defeito descrito no resumo da classe).
        Assert.Equal(antes, page.ImageObjects.Count);
        Assert.Same(image, page.ImageObjects.Single());
    }

    [Fact]
    public void Undo_desfaz_a_marca()
    {
        var (page, image) = FreshPage(MixedImageText);
        var cmd = new DeleteImageCommand(page, image);

        cmd.Execute();
        cmd.Undo();

        Assert.False(image.IsDeleted);
        Assert.False(image.IsModified);
    }

    [Fact]
    public void Par_execute_undo_volta_ao_estado_inicial()
    {
        var (page, image) = FreshPage(MixedImageText);
        var cmd = new DeleteImageCommand(page, image);

        // Redo: a pilha chama Execute de novo. Tem de ser idempotente.
        cmd.Execute();
        cmd.Undo();
        cmd.Execute();
        Assert.True(image.IsDeleted);

        cmd.Undo();
        Assert.False(image.IsDeleted);
        Assert.Equal(image.BoundingBox, image.CurrentBounds);
    }

    // -------------------------------------------------------------------
    //  O que a gravacao recebe (o teste que importa)
    // -------------------------------------------------------------------

    [Fact]
    public void A_gravacao_enxerga_a_imagem_apagada()
    {
        var (page, image) = FreshPage(MixedImageText);

        new DeleteImageCommand(page, image).Execute();

        var plans = EditPlanBuilder.CollectDirtyPlans([page], new TextEngine());

        var plano = Assert.Single(plans);
        var imagem = plano.Image;
        Assert.NotNull(imagem);
        Assert.Equal(ImageEditKind.Delete, imagem!.Kind);
        Assert.True(imagem.CanApply, imagem.Warning);

        // Apagar e "trocar o Do por nada", e o range tem de ser o do proprio Do
        // — nao o do cm, que precisa continuar na pagina para restaurar a CTM.
        Assert.Equal(image.Range, imagem.ReplaceRange);
        Assert.NotEqual(image.MatrixRange, imagem.ReplaceRange);
        Assert.Empty(imagem.ReplacementOperator);
    }

    [Fact]
    public void Antes_de_apagar_a_imagem_nao_gera_plano_nenhum()
    {
        var (page, _) = FreshPage(MixedImageText);

        // Guarda de vacuidade do teste acima: o plano unico so aparece DEPOIS de
        // apagar. Sem esta conferencia, um plano que viesse de outro lugar
        // (texto, por exemplo) faria o Assert.Single passar pelo motivo errado.
        Assert.Empty(EditPlanBuilder.CollectDirtyPlans([page], new TextEngine()));
    }

    [Fact]
    public void Imagem_apagada_sai_dos_obstaculos_do_texto()
    {
        var (page, image) = FreshPage(MixedImageText);

        var texto = page.TextObjects.FirstOrDefault();
        Assert.True(texto is not null, $"{MixedImageText} nao tem texto: nao haveria obstaculo a medir.");
        texto!.CurrentText = texto.OriginalText + " x";

        var antes = new RecordingEngine();
        EditPlanBuilder.CollectDirtyPlans([page], antes);

        var obstaculosAntes = Assert.Single(antes.Obstacles);
        Assert.Contains(image.BoundingBox, obstaculosAntes!);

        new DeleteImageCommand(page, image).Execute();

        var depois = new RecordingEngine();
        EditPlanBuilder.CollectDirtyPlans([page], depois);

        var obstaculosDepois = Assert.Single(depois.Obstacles);
        Assert.DoesNotContain(image.BoundingBox, obstaculosDepois!);

        // Guarda de vacuidade: a lista tem de continuar tendo ALGO (os outros
        // blocos de texto), senao "nao contem a imagem" passaria por lista vazia.
        Assert.NotEmpty(obstaculosDepois!);
    }

    // -------------------------------------------------------------------
    //  Recusas
    // -------------------------------------------------------------------

    [Fact]
    public void Apagar_duas_vezes_e_recusado()
    {
        var (page, image) = FreshPage(MixedImageText);
        new DeleteImageCommand(page, image).Execute();

        var ex = Assert.Throws<InvalidOperationException>(() => new DeleteImageCommand(page, image));
        Assert.Contains("ja esta apagada", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pagina_trocada_e_recusada()
    {
        var (_, image) = FreshPage(MixedImageText);

        var outraPagina = new PageModel { PageIndex = 7, ImageObjects = [image] };

        var ex = Assert.Throws<ArgumentException>(() => new DeleteImageCommand(outraPagina, image));
        Assert.Contains("a pagina informada e 7", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Imagem_sem_range_localizado_e_recusada()
    {
        var (page, image) = FreshPage(MixedImageText);

        // Estado que o analyzer nao produz: a imagem esta no modelo mas o Do nao
        // foi localizado no content stream (o arquivo mudou desde a analise).
        var fantasma = ImageVariants.With(image, range: OperatorRange.Empty);

        var ex = Assert.Throws<InvalidOperationException>(() => new DeleteImageCommand(page, fantasma));
        Assert.Contains("nao foi localizada", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Imagem_dentro_de_Form_XObject_e_recusada()
    {
        var pdf = Path.Combine(_dir, "form-com-imagem.pdf");
        File.WriteAllBytes(
            pdf,
            SyntheticPdf.BuildWithFormImage(
                SyntheticPdf.MakeJpeg(8, 4), SyntheticPdf.JpegDict(8, 4)));

        var page = new PdfAnalyzer().Analyze(pdf).Pages[0];
        var image = page.ImageObjects.SingleOrDefault();

        // Guarda de vacuidade: sem imagem o teste nao estaria medindo a recusa.
        Assert.NotNull(image);
        Assert.True(
            image!.InsideFormXObject,
            "a imagem deveria ter saido marcada como dentro do Form XObject.");

        // O stream do Form e compartilhado por todas as paginas que o invocam:
        // apagar ali apagaria em todas.
        var ex = Assert.Throws<InvalidOperationException>(() => new DeleteImageCommand(page, image));
        Assert.Contains("Form XObject", ex.Message, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------
    //  XObject compartilhado
    // -------------------------------------------------------------------

    [Fact]
    public void Apagar_uma_de_duas_referencias_libera_a_troca_da_que_sobrou()
    {
        var (page0, image0) = FreshPage(MixedImageText);
        Assert.True(image0.CanReplaceInPlace, "a imagem de hard-15 deveria ser um XObject redefinivel.");
        Assert.True(image0.XObjectObjectNumber > 0);

        // O MESMO XObject desenhado numa segunda pagina.
        var sobrevivente = ImageVariants.With(image0, pageIndex: 1);
        var page1 = new PageModel { PageIndex = 1, ImageObjects = [sobrevivente] };

        var novo = Path.Combine(_dir, "novo.jpg");
        File.WriteAllBytes(novo, SyntheticPdf.MakeJpeg(8, 4));
        sobrevivente.Replacement = new ImageReplacement(novo);

        // Antes: o objeto esta desenhado 2 vezes, entao a troca e recusada como
        // compartilhada. A recusa se observa pelo CollectImageWarnings, porque o
        // CollectDirtyPlans DESCARTA plano nao aplicavel (mesmo comportamento do
        // texto) — la a recusa seria invisivel.
        Assert.Contains(
            EditPlanBuilder.CollectImageWarnings([page0, page1]),
            a => a.Contains("2 vezes", StringComparison.Ordinal));
        Assert.DoesNotContain(
            EditPlanBuilder.CollectDirtyPlans([page0, page1], new TextEngine())
                .Select(p => p.Image)
                .OfType<ImageEditPlan>(),
            p => p.Kind == ImageEditKind.Replace);

        // Apagando a referencia da pagina 0, o Do dela sai do stream e a pagina 1
        // passa a ser a UNICA que desenha o objeto. A troca tem de ser liberada —
        // senao o usuario nao teria como trocar a unica imagem que sobrou.
        new DeleteImageCommand(page0, image0).Execute();

        Assert.DoesNotContain(
            EditPlanBuilder.CollectImageWarnings([page0, page1]),
            a => a.Contains("2 vezes", StringComparison.Ordinal));

        var troca = EditPlanBuilder.CollectDirtyPlans([page0, page1], new TextEngine())
            .Select(p => p.Image)
            .OfType<ImageEditPlan>()
            .Single(p => p.Kind == ImageEditKind.Replace);

        Assert.True(troca.CanApply, troca.Warning);
    }

    // -------------------------------------------------------------------
    //  Apoio
    // -------------------------------------------------------------------

    /// <summary>
    /// Analisa o arquivo <b>na hora</b> e devolve a pagina e a primeira imagem.
    /// </summary>
    /// <remarks>
    /// Deliberadamente nao passa pelo cache do <c>AnalysisTestSupport</c>: estes
    /// testes <b>mutam</b> o modelo (apagam a imagem), e o modelo cacheado e
    /// compartilhado entre classes que o xUnit roda em paralelo.
    /// </remarks>
    private static (PageModel Page, ImageObject Image) FreshPage(string file)
    {
        var model = new PdfAnalyzer().Analyze(AnalysisTestSupport.CorpusPath(file));
        var page = model.Pages[0];
        var image = page.ImageObjects.FirstOrDefault();

        Assert.True(image is not null, $"{file} nao tem imagem: o teste nao estaria medindo nada.");
        return (page, image!);
    }

    /// <summary>
    /// Motor de mentira que so <b>anota</b> as caixas que recebeu.
    /// </summary>
    /// <remarks>
    /// <b>Por que um motor falso e nao o real.</b> O que se quer provar e
    /// exatamente <i>qual lista de obstaculos o <c>EditPlanBuilder</c> entrega</i>.
    /// Com o motor real a resposta sairia misturada com medicao de fonte,
    /// tolerancia de encaixe e colisao entre os blocos de texto da pagina — e o
    /// teste passaria a depender de quantos blocos o <c>hard-15</c> tem e de onde
    /// cada um cai. O motor falso isola a pergunta.
    /// </remarks>
    private sealed class RecordingEngine : ITextEngine
    {
        public List<IReadOnlyList<ModelBounds>?> Obstacles { get; } = [];

        public TextEditPlan Edit(TextObject obj, string newText) =>
            throw new NotSupportedException("O teste passa pela sobrecarga com obstaculos.");

        public TextEditPlan EditWithStyle(
            TextObject obj,
            string newText,
            TextStyleRequest? style,
            IReadOnlyList<ModelBounds>? obstacles)
        {
            Obstacles.Add(obstacles);
            return new TextEditPlan(
                TextEditLevel.Native,
                CanApply: true,
                NewText: newText,
                State: new TextEditState(
                    obj.Id,
                    obj.SourceStreamId,
                    obj.OperatorRange,
                    FontBaseFont: null,
                    FontWeight: 400,
                    FontIsItalic: false,
                    FontSize: obj.FontSize,
                    HorizScale: 100,
                    Rise: 0,
                    RotationDegrees: 0,
                    BaselineX: 0,
                    BaselineY: 0,
                    FillColor: ModelColor.Black,
                    FillColorUnresolved: false),
                MissingGlyphs: [],
                Warning: null,
                Confidence: 1.0,
                EncodedBytes: [],
                EncodingKind: TextEncodingKind.Literal,
                MeasuredWidthPt: 0,
                AvailableWidthPt: 0,
                DropKerning: false);
        }
    }
}
