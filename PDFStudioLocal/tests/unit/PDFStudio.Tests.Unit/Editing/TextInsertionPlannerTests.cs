using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S11d — <b>o planejador do bloco de texto novo</b>: a caixa arrastada, o id do
/// bloco e a resposta do motor.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto e testado fora da UI.</b> O projeto de teste de unidade nao
/// referencia <c>PDFStudio.UI</c>, entao uma regra escrita no painel nasce sem
/// teste. Foi a armadilha nº 8 da S09, e a S11c a repetiu do lado do shell (a
/// composicao da barra de status so foi verificada por captura). Aqui a decisao
/// mora no Core justamente para poder ser medida.
/// </para>
/// <para>
/// <b>A guarda de vacuidade.</b> Os testes de previa consultam o motor de
/// verdade, que exige uma familia instalada com arquivo. Sem a guarda, eles
/// passariam num host com a fonte e falhariam noutro — ou pior, "passariam" sem
/// exercitar nada. <c>LocateOrSkip</c> falha alto quando a fonte nao existe.
/// </para>
/// </remarks>
public sealed class TextInsertionPlannerTests
{
    private static readonly ModelColor Red = new(255, 255, 0, 0);

    private static void EnsureFont(string family)
    {
        var path = new WindowsFontFileLocator().Locate(family);
        Assert.True(
            !string.IsNullOrEmpty(path),
            $"guarda de vacuidade: '{family}' nao esta instalada neste host");
    }

    private static PageModel Page(int index = 0, params string[] insertedIds)
    {
        var page = new PageModel { PageIndex = index, WidthPt = 595, HeightPt = 842 };

        foreach (var id in insertedIds)
        {
            page.InsertedTextObjects.Add(new TextObject { Id = id, PageIndex = index });
        }

        return page;
    }

    /// <summary>
    /// Pagina com texto <b>analisado do arquivo</b> ja no modelo.
    /// </summary>
    /// <remarks>
    /// <b><c>TextObjects</c> so tem <c>init</c>.</b> Ele descreve o arquivo, e
    /// quem o preenche e a analise — nao a sessao de edicao (para isso existe
    /// <c>InsertedTextObjects</c>, que e mutavel). Por isso estes testes
    /// <i>constroem</i> a pagina com o texto dentro, em vez de acrescentar depois:
    /// tentar <c>Add</c> ali nao compila (CS1061), e a tentacao de trocar o
    /// <c>init</c> por um setter so para o teste passar abriria a porta para a UI
    /// mexer no texto do arquivo.
    /// </remarks>
    private static PageModel PageWithAnalyzed(int index, params string[] analyzedIds) =>
        new()
        {
            PageIndex = index,
            WidthPt = 595,
            HeightPt = 842,
            TextObjects = analyzedIds
                .Select(id => new TextObject { Id = id, PageIndex = index })
                .ToArray(),
        };

    private static TextInsertionDraft Draft(
        string? text = "Bloco novo",
        string family = "Arial",
        double sizePt = 12,
        TextAlignment alignment = TextAlignment.Left,
        double lineSpacingPt = 0) =>
        new(text, family, sizePt, ModelColor.Black, alignment, lineSpacingPt);

    // ============================================ A. a caixa ----

    [Fact]
    public void Caixa_ArrastoInvertido_DaOMesmoRetangulo()
    {
        // Arrastar da direita para a esquerda e de baixo para cima e o caso
        // comum (encaixar a caixa contra algo). Sem ordenar os cantos a largura
        // sai negativa e o motor recusa por um motivo que nao descreve o gesto.
        var direta = TextInsertionPlanner.NormalizeBox(100, 400, 300, 500);
        var invertida = TextInsertionPlanner.NormalizeBox(300, 500, 100, 400);

        Assert.Equal(direta, invertida);
        Assert.Equal(100, invertida.Left, 6);
        Assert.Equal(400, invertida.Bottom, 6);
        Assert.Equal(200, invertida.Width, 6);
        Assert.Equal(100, invertida.Height, 6);
        Assert.False(invertida.IsEmpty);
    }

    [Fact]
    public void Caixa_Estreita_RecusaComMotivoLegivel()
    {
        var motivo = TextInsertionPlanner.BoxProblem(new ModelBounds(10, 10, 5, 40));

        Assert.NotNull(motivo);
        Assert.Contains("largura", motivo, StringComparison.Ordinal);
        Assert.Contains("24", motivo, StringComparison.Ordinal);
    }

    [Fact]
    public void Caixa_Baixa_RecusaComMotivoLegivel()
    {
        var motivo = TextInsertionPlanner.BoxProblem(new ModelBounds(10, 10, 200, 3));

        Assert.NotNull(motivo);
        Assert.Contains("altura", motivo, StringComparison.Ordinal);
        Assert.Contains("8", motivo, StringComparison.Ordinal);
    }

    [Fact]
    public void Caixa_NoLimiteExato_EhAceita()
    {
        // O limite e "menor que", nao "menor ou igual": uma caixa exatamente no
        // minimo serve. Trocar o operador desligaria o caminho no ponto em que
        // ele existe para valer.
        var noLimite = new ModelBounds(
            10, 10, TextInsertionPlanner.MinimumBoxWidthPt, TextInsertionPlanner.MinimumBoxHeightPt);

        Assert.Null(TextInsertionPlanner.BoxProblem(noLimite));
    }

    // ======================================= B. o id do bloco ----

    [Fact]
    public void Sequencia_PaginaVazia_ComecaEmUm()
    {
        Assert.Equal(1, TextInsertionPlanner.NextSequence(Page()));
        Assert.Equal("p0/new1", TextInsertionPlanner.NextId(Page()));
    }

    [Fact]
    public void Sequencia_UsaOIndiceDaPagina()
    {
        Assert.Equal("p3/new1", TextInsertionPlanner.NextId(Page(index: 3)));
    }

    [Fact]
    public void Sequencia_SegundoBlocoNaoColideComOPrimeiro()
    {
        // <b>A promessa central desta sessao.</b> Ate a S11d nenhum chamador
        // calculava a sequencia (os testes passavam 1 na mao). Dois blocos com o
        // mesmo id quebram a selecao (selecionar um seleciona os dois) e tornam
        // o journal ambiguo.
        var page = Page();

        var primeiro = TextInsertionPlanner.BuildBlock(
            page, new ModelBounds(100, 400, 200, 40), Draft());
        Assert.Equal("p0/new1", primeiro.Id);

        page.InsertedTextObjects.Add(primeiro);

        var segundo = TextInsertionPlanner.BuildBlock(
            page, new ModelBounds(100, 300, 200, 40), Draft());

        Assert.Equal("p0/new2", segundo.Id);
        Assert.NotEqual(primeiro.Id, segundo.Id);
    }

    [Fact]
    public void Sequencia_ContinuaDeOndeParou_ComBuracos()
    {
        // O maior manda, nao a contagem: apagar o bloco 2 de tres nao pode fazer
        // a proxima insercao reusar o id do 3.
        var page = Page(0, "p0/new1", "p0/new3");

        Assert.Equal(4, TextInsertionPlanner.NextSequence(page));
    }

    [Fact]
    public void Sequencia_IgnoraOIdDoTextoAnalisado()
    {
        // Os objetos do arquivo sao p{page}/t{n}. Se eles contassem como
        // sequencia, inserir numa pagina com 12 objetos de texto comecaria em
        // new13 sem motivo nenhum.
        var page = PageWithAnalyzed(0, "p0/t1", "p0/t12");

        Assert.Equal(1, TextInsertionPlanner.NextSequence(page));
    }

    [Fact]
    public void Sequencia_ContaIdDeBlocoNovoNoTextoAnalisado()
    {
        // Defensivo: um arquivo estranho (ou um golden futuro) com id
        // p0/new3 na lista de texto analisado nao pode colidir com a insercao
        // nova. O id e a identidade no overlay e no journal.
        var page = PageWithAnalyzed(0, "p0/new3");

        Assert.Equal(4, TextInsertionPlanner.NextSequence(page));
    }

    [Fact]
    public void Sequencia_IdForaDoFormato_NaoConta()
    {
        // <b>Formato estrito, e os casos abaixo provam cada metade da escolha.</b>
        // "p0/new" e "p0/newx" nao tem sufixo; "p0/new0" tem sufixo zero (o id
        // comeca em 1, entao zero e lixo). Mas os dois ultimos sao os que
        // importam: " 7" e "+8" <i>sao</i> numeros para o
        // <c>NumberStyles.Integer</c> (o padrao de <c>int.TryParse</c>), que
        // aceita espaco e sinal. Com o padrao, este bloco de ids daria sequencia
        // 9 em vez de 3 — e o comentario do <c>SequenceOf</c> fica sem prova.
        // Por isso eles levam numeros MAIORES que o maior valido: se algum
        // entrar na conta, a sequencia pula na hora.
        var page = Page(
            0, "p0/new", "p0/newx", "p0/new0", "p0/new1.5", "p0/new 7", "p0/new+8", "p0/new2");

        Assert.Equal(3, TextInsertionPlanner.NextSequence(page));
    }

    [Fact]
    public void Sequencia_IdDeOutraPagina_NaoConta()
    {
        var page = Page(1, "p0/new9");

        Assert.Equal("p1/new1", TextInsertionPlanner.NextId(page));
    }

    // ========================================== C. a previa ----

    [Fact]
    public void Previa_SemTexto_EhNadaAInserir_NaoRecusa()
    {
        // "Nada a inserir" nao e recusa: o botao fica desabilitado e o painel
        // nao pinta vermelho. Mesma distincao que o TextStylePreview faz.
        var previa = TextInsertionPlanner.Preview(
            Page(), new ModelBounds(100, 400, 200, 40), Draft(text: "   "), new TextEngine());

        Assert.True(previa.IsNoOp);
        Assert.False(previa.IsRefused);
        Assert.False(previa.CanApply);
        Assert.Null(previa.Message);
        Assert.Null(previa.Block);
    }

    [Fact]
    public void Previa_SemTexto_NaoConsultaOMotor()
    {
        var previa = TextInsertionPlanner.Preview(
            Page(), new ModelBounds(100, 400, 200, 40), Draft(text: ""), new MotorProibido());

        Assert.True(previa.IsNoOp);
    }

    [Fact]
    public void Previa_CaixaPequena_NaoConsultaOMotor()
    {
        // A caixa e checada antes do motor porque ela descreve o GESTO do
        // usuario. Consultar o motor primeiro devolveria "texto vazio" ou uma
        // recusa de fonte para quem so arrastou torto.
        var previa = TextInsertionPlanner.Preview(
            Page(), new ModelBounds(100, 400, 4, 4), Draft(), new MotorProibido());

        Assert.True(previa.IsRefused);
        Assert.Contains("largura", previa.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public void Previa_CaixaPequenaSemTexto_RecusaPelaCaixaENaoPedeTexto()
    {
        // <b>A caixa e do GESTO, e nao do texto.</b> Um clique solto no modo de
        // insercao, sem nada digitado, tem de responder "arraste pelo menos 24
        // pt". Se "nada digitado" viesse primeiro, o usuario leria "nada a
        // inserir", digitaria o texto e so entao receberia uma recusa que ja
        // valia antes de digitar — e a armadilha nº 4 da sessao ("um clique sem
        // arrasto nao pode virar um motivo que nao descreve o gesto") ficaria de
        // pe justamente no caso mais comum.
        var previa = TextInsertionPlanner.Preview(
            Page(), new ModelBounds(100, 400, 3, 3), Draft(text: "  "), new MotorProibido());

        Assert.True(previa.IsRefused);
        Assert.False(previa.IsNoOp);
        Assert.Contains("largura", previa.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public void Previa_TextoValido_AceitaEDescreve()
    {
        EnsureFont("Arial");

        var previa = TextInsertionPlanner.Preview(
            Page(), new ModelBounds(100, 400, 200, 40), Draft("Bloco novo"), new TextEngine());

        Assert.True(previa.CanApply, previa.Message);
        Assert.False(previa.IsNoOp);
        Assert.False(previa.IsRefused);
        Assert.Equal(1, previa.LineCount);
        Assert.NotNull(previa.Block);

        Assert.Contains("Inserir 'Bloco novo'", previa.Description, StringComparison.Ordinal);
        Assert.Contains("1 linha", previa.Description, StringComparison.Ordinal);
        Assert.Contains("Arial", previa.Description, StringComparison.Ordinal);
        Assert.Contains("#000000", previa.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Previa_QuebraEmVariasLinhas_ContaAsLinhas()
    {
        EnsureFont("Arial");

        var previa = TextInsertionPlanner.Preview(
            Page(),
            new ModelBounds(100, 400, 120, 60),
            Draft("um texto um pouco mais longo que a caixa estreita"),
            new TextEngine());

        Assert.True(previa.CanApply, previa.Message);
        Assert.True(previa.LineCount > 1, $"esperava mais de uma linha, veio {previa.LineCount}");
        Assert.Contains($"{previa.LineCount} linhas", previa.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Previa_PalavraMaiorQueACaixa_Recusa()
    {
        EnsureFont("Arial");

        // Unidade indivisivel maior que a caixa: o InsertionLayout recusa em vez
        // de quebrar no meio da palavra (o texto que o usuario nao escreveu).
        var previa = TextInsertionPlanner.Preview(
            Page(),
            new ModelBounds(100, 400, 30, 40),
            Draft("incompreensibilidade"),
            new TextEngine());

        Assert.True(previa.IsRefused);
        Assert.NotNull(previa.Message);
        Assert.Contains("incompreensibilidade", previa.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Previa_FamiliaInexistente_RecusaComOMotivoDoMotor()
    {
        var previa = TextInsertionPlanner.Preview(
            Page(),
            new ModelBounds(100, 400, 200, 40),
            Draft(family: "FamiliaQueNaoExiste123"),
            new TextEngine());

        Assert.True(previa.IsRefused);
        Assert.Contains("FamiliaQueNaoExiste123", previa.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public void Previa_CorpoZero_Recusa()
    {
        EnsureFont("Arial");

        var previa = TextInsertionPlanner.Preview(
            Page(),
            new ModelBounds(100, 400, 200, 40),
            Draft(sizePt: 0),
            new TextEngine());

        Assert.True(previa.IsRefused);
        Assert.NotNull(previa.Message);
    }

    [Fact]
    public void Previa_NaoTocaNoModelo()
    {
        // A previa roda a cada mudanca de campo; se ela tocasse no modelo, o
        // bloco apareceria na pagina antes de o usuario clicar em Aplicar.
        EnsureFont("Arial");

        var page = Page();

        _ = TextInsertionPlanner.Preview(
            page, new ModelBounds(100, 400, 200, 40), Draft(), new TextEngine());

        Assert.Empty(page.InsertedTextObjects);
    }

    [Fact]
    public void Previa_DeixaOIdLivreParaOAplicar()
    {
        EnsureFont("Arial");

        var page = Page();
        var previa = TextInsertionPlanner.Preview(
            page, new ModelBounds(100, 400, 200, 40), Draft(), new TextEngine());

        Assert.Equal("p0/new1", previa.Block!.Id);

        // E o Aplicar, com o mesmo estado, monta o MESMO id — a previa e o
        // comando usam a mesma construcao, senao mostrariam coisas diferentes.
        var aplicado = TextInsertionPlanner.BuildBlock(
            page, new ModelBounds(100, 400, 200, 40), Draft());

        Assert.Equal(previa.Block.Id, aplicado.Id);
    }

    // =================================== D. a familia inicial ----

    [Fact]
    public void FamiliaPadrao_PrefereEmbutivelRegular()
    {
        // A fonte vai INTEIRA para o arquivo (570.448 bytes medidos na S14).
        // Escolher "a primeira da lista" faria o primeiro Aplicar do usuario ser
        // uma recusa por um motivo que ele nao escolheu.
        var escolhas = new List<FontChoice>
        {
            new("SemArquivo", null, IsInstalled: false, IsFromDocument: true),
            new("Arial Bold", @"C:\f\arialbd.ttf", IsInstalled: true, IsFromDocument: false, IsBold: true),
            new("Arial", @"C:\f\arial.ttf", IsInstalled: true, IsFromDocument: false),
        };

        // O arquivo tem de existir para CanEmbed; o teste usa um real.
        var real = new WindowsFontFileLocator().Locate("Arial");
        Assert.True(!string.IsNullOrEmpty(real), "guarda de vacuidade: 'Arial' nao instalada");

        escolhas[2] = escolhas[2] with { FilePath = real };
        escolhas[1] = escolhas[1] with { FilePath = real };

        Assert.Equal("Arial", TextInsertionPlanner.DefaultFamily(escolhas));
    }

    [Fact]
    public void FamiliaPadrao_SoNegritoEmbutivel_AceitaONegrito()
    {
        var real = new WindowsFontFileLocator().Locate("Arial");
        Assert.True(!string.IsNullOrEmpty(real), "guarda de vacuidade: 'Arial' nao instalada");

        var escolhas = new List<FontChoice>
        {
            new("SemArquivo", null, IsInstalled: false, IsFromDocument: true),
            new("Arial Bold", real, IsInstalled: true, IsFromDocument: false, IsBold: true),
        };

        Assert.Equal("Arial Bold", TextInsertionPlanner.DefaultFamily(escolhas));
    }

    [Fact]
    public void FamiliaPadrao_NenhumaEmbutivel_DevolveNulo()
    {
        var escolhas = new List<FontChoice>
        {
            new("SemArquivo", null, IsInstalled: false, IsFromDocument: true),
            new("Outra", @"C:\nao\existe.ttf", IsInstalled: true, IsFromDocument: false),
        };

        Assert.Null(TextInsertionPlanner.DefaultFamily(escolhas));
    }

    [Fact]
    public void FamiliaPadrao_ListaVazia_DevolveNulo()
    {
        Assert.Null(TextInsertionPlanner.DefaultFamily([]));
    }

    // ========================================== E. a descricao ----

    [Fact]
    public void Descricao_TextoLongo_TruncaSemQuebrarLinha()
    {
        var texto = new string('a', 40);
        var descricao = TextInsertionPlanner.Describe(
            Draft(texto), new ModelBounds(0, 0, 100, 20), 1);

        Assert.Contains("\u2026", descricao, StringComparison.Ordinal);
        Assert.DoesNotContain(texto, descricao, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", descricao, StringComparison.Ordinal);
    }

    [Fact]
    public void Descricao_Multilinha_NaoVazaQuebraDeLinha()
    {
        // A descricao vai para uma linha do painel; um \n dentro dela deixaria a
        // linha do meio sem rotulo.
        var descricao = TextInsertionPlanner.Describe(
            Draft("primeira\nsegunda"), new ModelBounds(0, 0, 100, 20), 2);

        Assert.DoesNotContain("\n", descricao, StringComparison.Ordinal);
        Assert.Contains("2 linhas", descricao, StringComparison.Ordinal);
    }

    /// <summary>
    /// Pagina com objetos de texto <b>analisados</b> ja no modelo.
    /// </summary>
    private static PageModel PageWithObjects(params TextObject[] objects) =>
        new()
        {
            PageIndex = 0,
            WidthPt = 595,
            HeightPt = 842,
            TextObjects = objects,
        };

    /// <summary>Retangulo alinhado aos eixos, como quadrilatero.</summary>
    private static ModelQuad Rect(double left, double bottom, double right, double top) =>
        new(
            new ModelPoint(left, top),
            new ModelPoint(right, top),
            new ModelPoint(right, bottom),
            new ModelPoint(left, bottom));

    // ======================================= F. o arrasto ----

    [Fact]
    public void Arrasto_CaiNoMesmoEspacoQueODesenhoDoTexto()
    {
        // <b>O teste que amarra o gesto ao modelo.</b> O arrasto le pixels e
        // devolve pontos da pagina; o overlay do texto faz o caminho inverso. Se
        // as duas conversoes nao forem a mesma, a caixa desenhada pelo usuario
        // nao fica sobre o texto que ele viu — e o bloco nasce deslocado.
        // Aqui o arrasto e feito exatamente sobre as quinas de um objeto, com a
        // MESMA geometria que o viewer usa, e o centro da caixa tem de voltar
        // apontando para o objeto.
        var alvo = new TextObject
        {
            Id = "p0/t1",
            PageIndex = 0,
            BoundingBox = new ModelBounds(50, 100, 50, 30),
            Quad = Rect(50, 100, 100, 130),
        };

        var page = PageWithObjects(alvo);
        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 2.0);

        var a = geometry.ToPixels(50, 100);
        var b = geometry.ToPixels(100, 130);

        var caixa = TextInsertionPlanner.BoxFromDrag(geometry, a.X, a.Y, b.X, b.Y);

        Assert.Equal(50, caixa.Left, 6);
        Assert.Equal(100, caixa.Bottom, 6);
        Assert.Equal(50, caixa.Width, 6);
        Assert.Equal(30, caixa.Height, 6);

        var centro = geometry.ToPixels(caixa.CenterX, caixa.CenterY);
        Assert.Same(alvo, TextObjectHitTester.HitTest(page, geometry, centro.X, centro.Y));
    }

    [Fact]
    public void Arrasto_Invertido_DaAMesmaCaixa()
    {
        var page = PageWithObjects();
        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1.5);

        var a = geometry.ToPixels(50, 100);
        var b = geometry.ToPixels(100, 130);

        var direta = TextInsertionPlanner.BoxFromDrag(geometry, a.X, a.Y, b.X, b.Y);
        var invertida = TextInsertionPlanner.BoxFromDrag(geometry, b.X, b.Y, a.X, a.Y);

        Assert.Equal(direta, invertida);
        Assert.Equal(50, invertida.Width, 6);
        Assert.Equal(30, invertida.Height, 6);
    }

    [Fact]
    public void Arrasto_PaginaGirada_TrocaOsEixos()
    {
        // <b>O que este teste discrimina.</b> Nao e a ordem entre converter e
        // ordenar — essa comuta nas quatro rotacoes (cada componente de ToPoints
        // e monotona numa unica coordenada de dispositivo), e um comentario meu
        // chegou a afirmar o contrario antes de eu conferir. O que ele pega e a
        // conversao que <b>ignora a rotacao</b>: feita a mao, sem passar por
        // PageGeometry, este mesmo arrasto daria (0,0,300,200) — largura e
        // altura trocadas — em vez de (0,0,200,300).
        var geometry = new PageGeometry(200, 300, rotation: 90, scale: 1);

        // O bitmap girado tem 300 x 200 pixels.
        Assert.Equal(300, geometry.PixelWidth, 6);
        Assert.Equal(200, geometry.PixelHeight, 6);

        var caixa = TextInsertionPlanner.BoxFromDrag(geometry, 0, 0, 300, 200);

        Assert.Equal(0, caixa.Left, 6);
        Assert.Equal(0, caixa.Bottom, 6);
        Assert.Equal(200, caixa.Width, 6);
        Assert.Equal(300, caixa.Height, 6);

        // E o resultado NAO e o do arrasto em pixels: se fosse, a conversao nao
        // teria trocado eixo nenhum e o teste passaria sem provar nada.
        Assert.NotEqual(300, caixa.Width);

        var invertida = TextInsertionPlanner.BoxFromDrag(geometry, 300, 200, 0, 0);
        Assert.Equal(caixa, invertida);
    }

    [Fact]
    public void Arrasto_RespeitaOZoom()
    {
        // O mesmo gesto em tela, com o dobro do zoom, vale a METADE em pontos:
        // a conversao divide pela escala, e nao usa a escala duas vezes nem a
        // ignora. E o defeito que a S11c pagou caro para achar.
        var page = PageWithObjects();

        var em100 = TextInsertionPlanner.BoxFromDrag(
            TextObjectHitTester.DisplayGeometry(page, scale: 1.0), 0, 0, 100, 60);
        var em200 = TextInsertionPlanner.BoxFromDrag(
            TextObjectHitTester.DisplayGeometry(page, scale: 2.0), 0, 0, 100, 60);

        Assert.Equal(100, em100.Width, 6);
        Assert.Equal(50, em200.Width, 6);
        Assert.Equal(em100.Width, em200.Width * 2, 6);
    }

    [Fact]
    public void Arrasto_CliqueSemArrasto_ViraCaixaSemArea()
    {
        // Um clique solto no modo de insercao: a caixa sai com zero de area e o
        // motivo legivel ja existe (BoxProblem). O que NAO pode acontecer e o
        // bloco nascer com largura zero e o usuario ler "caixa sem largura",
        // que descreve o texto e nao o gesto.
        var page = PageWithObjects();
        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1.0);

        var caixa = TextInsertionPlanner.BoxFromDrag(geometry, 120, 400, 120, 400);

        Assert.True(caixa.IsEmpty);
        Assert.Contains("largura", TextInsertionPlanner.BoxProblem(caixa)!, StringComparison.Ordinal);
    }

    // ========================= F2. o que o usuario precisa saber ----

    [Fact]
    public void Alinhamentos_Oferecidos_NaoIncluemDesconhecido()
    {
        // "Desconhecido" descreve um texto LIDO cujo alinhamento nao foi
        // determinado. Num bloco que o usuario esta criando nao ha o que
        // desconhecer, e oferecer a opcao mandaria um pedido sem significado ao
        // InsertionLayout.
        Assert.Equal(4, TextInsertionPlanner.Alignments.Count);
        Assert.DoesNotContain(TextAlignment.Unknown, TextInsertionPlanner.Alignments);
        Assert.Contains(TextAlignment.Left, TextInsertionPlanner.Alignments);
        Assert.Contains(TextAlignment.Justified, TextInsertionPlanner.Alignments);
    }

    [Fact]
    public void Alinhamentos_TodosTemRotuloLegivel()
    {
        // O controle e uma lista de texto: um alinhamento sem rotulo viraria
        // uma linha em branco na caixa de selecao.
        foreach (var alinhamento in TextInsertionPlanner.Alignments)
        {
            var rotulo = TextInsertionPlanner.AlignmentLabel(alinhamento);

            Assert.False(string.IsNullOrWhiteSpace(rotulo), $"'{alinhamento}' ficou sem rotulo");
            Assert.NotEqual(alinhamento.ToString(), rotulo);
        }
    }

    [Fact]
    public void Aviso_DizOCustoDaFonteEQueOBitmapNaoMuda()
    {
        // <b>Os dois avisos sao obrigatorios</b> (tarefa 8 da sessao): a fonte
        // vai inteira (570.448 bytes medidos na S14) e o desenho da pagina so
        // muda depois de Salvar.
        //
        // <b>O numero e LITERAL aqui de proposito.</b> A primeira versao deste
        // teste comparava o aviso com a propria constante
        // (FullFontBytesMeasured.ToString("N0")), e isso nao prova nada: mudar a
        // constante para qualquer valor manteria o teste verde, e o comentario
        // do codigo prometia "o numero nao pode ser suavizado sem um teste
        // reclamar". Agora reclamaria. Remedir exige mexer nos dois lugares.
        Assert.Equal(570_448, TextInsertionPlanner.FullFontBytesMeasured);

        var aviso = TextInsertionPlanner.Notice;

        Assert.Contains("570,448", aviso, StringComparison.Ordinal);
        Assert.Contains("bytes", aviso, StringComparison.Ordinal);
        Assert.Contains("Salvar", aviso, StringComparison.Ordinal);
        Assert.Contains("inteira", aviso, StringComparison.Ordinal);
    }

    /// <summary>Motor que falha se for consultado — prova que a previa nao chamou.</summary>
    /// <remarks>
    /// <b><c>PlanInsertion</c> e sobrescrito tambem.</b> O padrao da interface
    /// delega para <c>Edit</c>, entao hoje um override so do <c>Edit</c> bastaria
    /// — mas o teste passaria a depender da cadeia de delegacao, e trocar aquele
    /// padrao desligaria a guarda em silencio (mesma licao que a S11c registrou
    /// no <c>MotorProibido</c> dela).
    /// </remarks>
    private sealed class MotorProibido : ITextEngine
    {
        public TextEditPlan Edit(TextObject obj, string newText) =>
            throw new InvalidOperationException("o motor foi consultado onde nao devia");

        public TextEditPlan PlanInsertion(TextInsertionRequest request, IGlyphMeasurer? measurer = null) =>
            throw new InvalidOperationException("o motor foi consultado onde nao devia");
    }
}
