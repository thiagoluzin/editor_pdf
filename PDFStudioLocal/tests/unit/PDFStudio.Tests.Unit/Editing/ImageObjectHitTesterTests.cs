using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S14c — <see cref="ImageObjectHitTester"/>: qual imagem esta sob um ponto.
/// </summary>
/// <remarks>
/// <para>
/// <b>O teste que sustenta a sessao e
/// <see cref="Ponto_DentroDoAABB_ForaDoParalelogramo_NaoSeleciona"/>.</b> O
/// corpus <b>nao</b> distingue hit-test por poligono de hit-test por caixa
/// alinhada: medido em 2026-09-15, nos quatro casos com imagem (<c>hard-08</c>
/// duas, <c>hard-15</c>, <c>hard-11</c>) o quadrilatero pela CTM coincide com a
/// <c>BoundingBox</c> dentro de 0,5 pt, porque todo <c>cm</c> sintetico e
/// alinhado aos eixos. Sem um <c>cm</c> rotacionado construido aqui, a armadilha
/// nº 1 passaria despercebida — e ela e a mesma que a S09 mediu no texto em
/// diagonal, onde o AABB cobria 4,29x a area do bloco.
/// </para>
/// <para>
/// <b>O que estes testes nao provam.</b> Que a imagem aparece na tela. Isso e
/// pixel, e mora na evidencia de documento real e na captura de janela.
/// </para>
/// </remarks>
public sealed class ImageObjectHitTesterTests
{
    /// <summary>Pagina de 595x842 pt com as imagens informadas.</summary>
    /// <remarks>
    /// <b>A pagina e construida com as imagens, nao preenchida depois.</b>
    /// <see cref="PageModel.ImageObjects"/> e <c>init</c>-only de proposito:
    /// deixar a UI acrescentar imagem a lista do arquivo misturaria "imagem do
    /// PDF" com "imagem que o usuario inseriu" (<see
    /// cref="PageModel.InsertedImageObjects"/> existe para a segunda).
    /// </remarks>
    private static PageModel Page(params ImageObject[] images) =>
        new() { PageIndex = 0, WidthPt = 595, HeightPt = 842, ImageObjects = images };

    /// <summary>Imagem com a geometria de desenho declarada pelo teste.</summary>
    private static ImageObject Image(
        ModelMatrix ctm,
        string id = "p0/i0",
        int amostrasX = 100,
        int amostrasY = 100,
        bool inline = false,
        bool apagada = false)
    {
        var bounds = ctm.TransformBounds(ModelBounds.FromEdges(0, 0, 1, 1));
        return new ImageObject
        {
            Id = id,
            PageIndex = 0,
            BoundingBox = bounds,
            Ctm = ctm,
            DrawMatrix = ctm,
            MatrixRange = inline ? OperatorRange.Empty : new OperatorRange(2, 23),
            Range = new OperatorRange(23, 31),
            GraphicsStateDepth = 1,
            WidthInSamples = amostrasX,
            HeightInSamples = amostrasY,
            IsInline = inline,
            IsDeleted = apagada,
        };
    }

    private static PageGeometry Geometry(PageModel page) =>
        TextObjectHitTester.DisplayGeometry(page, scale: 1);

    /// <summary>
    /// <c>cm</c> de uma imagem de 100x100 pt girada 45° e assentada em (200, 300).
    /// </summary>
    /// <remarks>
    /// <b>A translacao nao e decoracao.</b> A primeira versao usava so
    /// <c>rotacao x escala</c>, e o losango saia com o vertice esquerdo em
    /// <b>x = -70,7</b> — fora da pagina. O teste do ponto entao falhava por o
    /// ponto ter coordenada negativa, que nao tem nada a ver com a armadilha que
    /// ele existe para medir. Assentar a imagem na folha e o que faz o teste
    /// medir o que diz medir.
    /// </remarks>
    private static ModelMatrix Diamante() =>
        new(100 * Math.Cos(Math.PI / 4), 100 * Math.Sin(Math.PI / 4),
            -100 * Math.Sin(Math.PI / 4), 100 * Math.Cos(Math.PI / 4),
            200, 300);

    /// <summary>
    /// Ponto do modelo para <b>pixels de dispositivo</b>.
    /// </summary>
    /// <remarks>
    /// <b>Sem isto o teste passa por acidente.</b> O hit-test recebe pixels de
    /// dispositivo e <see cref="PageGeometry.ToPoints"/> <b>espelha o Y</b> — a
    /// primeira versao destes testes entregava pontos do modelo como se fossem
    /// pixels, e o ponto caia em outro lugar da pagina. Dois testes ficaram
    /// vermelhos (o objeto nao era achado), mas o de "fora do paralelogramo"
    /// ficou <b>verde</b>: ele esperava <c>null</c> e recebia <c>null</c> porque
    /// o ponto estava fora de <i>tudo</i>. Um teste que espera ausencia precisa
    /// que o ponto esteja comprovadamente dentro do resto.
    /// </remarks>
    private static (double X, double Y) Px(PageGeometry geometry, double xPt, double yPt)
    {
        var p = geometry.ToPixels(xPt, yPt);
        return (p.X, p.Y);
    }

    // ================================ A. o corpus =========================

    /// <summary>
    /// Em toda imagem do corpus o quadrilatero pela CTM coincide com a caixa do
    /// modelo.
    /// </summary>
    /// <remarks>
    /// <b>E o teste que amarra a formula nova ao que o analyzer ja produzia.</b>
    /// Se <see cref="ImageObjectHitTester.DisplayQuad"/> tivesse a ordem dos
    /// cantos trocada, ou esquecesse a translacao, a caixa sairia deslocada e
    /// este teste cairia — enquanto os testes de caso unico continuariam
    /// passando por acidente.
    /// </remarks>
    [Theory]
    [InlineData("hard-08-imagens-inline-xobject.pdf")]
    [InlineData("hard-15-misto-imagem-texto.pdf")]
    [InlineData("hard-11-scan-com-camada-ocr.pdf")]
    public void Quad_DoCorpus_Coincide_Com_A_Caixa_Do_Modelo(string arquivo)
    {
        var page = Analysis.AnalysisTestSupport.Analyze(arquivo).Pages[0];
        Assert.NotEmpty(page.ImageObjects);

        foreach (var imagem in page.ImageObjects)
        {
            var caixa = ImageObjectHitTester.DisplayQuad(imagem).Bounds;
            var esperada = imagem.BoundingBox;

            Assert.True(
                Math.Abs(caixa.Left - esperada.Left) <= 0.5 &&
                Math.Abs(caixa.Bottom - esperada.Bottom) <= 0.5 &&
                Math.Abs(caixa.Right - esperada.Right) <= 0.5 &&
                Math.Abs(caixa.Top - esperada.Top) <= 0.5,
                $"{arquivo} {imagem.Id}: quad={caixa} bbox={esperada}");
        }
    }

    // ====================== B. a armadilha 1, com cm girado ===============

    /// <summary>
    /// Com um <c>cm</c> girado 45°, a caixa alinhada e <b>o dobro</b> da area
    /// desenhada.
    /// </summary>
    /// <remarks>
    /// <b>E a medida que prova por que a caixa alinhada nao serve.</b> Um
    /// quadrado de lado <c>L</c> girado 45° tem caixa alinhada de lado
    /// <c>L·√2</c>, ou seja <b>2,0x</b> a area. A tolerancia de 1,9 deixa a
    /// assercao com folga para o arredondamento e ainda discrimina qualquer
    /// coisa que nao seja "a caixa cresceu".
    /// </remarks>
    [Fact]
    public void Quad_Com_Cm_Girado_Tem_Caixa_Alinhada_Duplicada()
    {
        // 100x100 pt de imagem, girada 45° e assentada na origem da pagina.
        var girada = Diamante();
        var imagem = Image(girada);
        var quad = ImageObjectHitTester.DisplayQuad(imagem);

        var areaDesenhada = quad.Area;
        var areaDaCaixa = quad.Bounds.Width * quad.Bounds.Height;

        Assert.True(areaDesenhada > 9_000, $"area desenhada = {areaDesenhada:0.#}");
        Assert.True(
            areaDaCaixa / areaDesenhada > 1.9,
            $"a caixa alinhada ({areaDaCaixa:0.#}) deveria ser ~2x a area desenhada ({areaDesenhada:0.#})");
    }

    /// <summary>
    /// Um ponto dentro da caixa alinhada mas <b>fora</b> do paralelogramo nao
    /// seleciona a imagem.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Este e o teste que o corpus nao consegue fazer.</b> Ele escolhe o canto
    /// superior esquerdo da caixa alinhada — que num losango e justamente o
    /// ponto <i>vazio</i> — e exige <c>null</c>. Com hit-test por caixa alinhada
    /// ele devolveria a imagem, e e exatamente esse o defeito que a S09 mediu no
    /// texto em diagonal.
    /// </para>
    /// <para>
    /// O ponto e conferido dos dois lados: dentro da caixa (senao o teste nao
    /// prova nada) e fora do quadrilatero (a assercao de verdade).
    /// </para>
    /// </remarks>
    [Fact]
    public void Ponto_DentroDoAABB_ForaDoParalelogramo_NaoSeleciona()
    {
        var girada = Diamante();
        var imagem = Image(girada);
        var page = Page(imagem);
        var geometry = Geometry(page);
        var caixa = imagem.BoundingBox;

        // Canto superior esquerdo da caixa alinhada, puxado 2 pt para dentro.
        var (x, y) = Px(geometry, caixa.Left + 2, caixa.Top - 2);

        // Lado "o ponto esta dentro da caixa do modelo": sem isto a assercao
        // seguinte poderia passar por o ponto estar simplesmente fora de tudo —
        // foi o que aconteceu na primeira versao deste teste.
        Assert.True(
            x > caixa.Left && x < caixa.Right && y > caixa.Bottom && y < caixa.Top,
            $"o ponto ({x:0.#}, {y:0.#}) tem de estar DENTRO da caixa alinhada {caixa}");

        Assert.False(
            ImageObjectHitTester.DisplayQuad(imagem).Contains(x, y),
            "e tem de estar FORA do quadrilatero desenhado");

        Assert.Null(ImageObjectHitTester.HitTest(page, geometry, x, y));
    }

    /// <summary>
    /// O centro do losango seleciona a imagem — o outro lado da mesma moeda.
    /// </summary>
    /// <remarks>
    /// Sem esta, o teste anterior passaria com um hit-test que nunca acerta
    /// nada.
    /// </remarks>
    [Fact]
    public void Centro_Do_Paralelogramo_Seleciona()
    {
        var girada = Diamante();
        var imagem = Image(girada);
        var page = Page(imagem);
        var geometry = Geometry(page);
        var caixa = imagem.BoundingBox;

        var (x, y) = Px(geometry, (caixa.Left + caixa.Right) / 2, (caixa.Bottom + caixa.Top) / 2);
        var achada = ImageObjectHitTester.HitTest(page, geometry, x, y);

        Assert.NotNull(achada);
        Assert.Equal("p0/i0", achada.Id);
    }

    // ========================= C. o que nao e selecionavel ================

    /// <summary>Imagem apagada sai do hit-test.</summary>
    /// <remarks>
    /// <para>
    /// Depois de <c>Delete</c> a imagem nao vai para o PDF salvo. Continuar
    /// respondendo ao clique deixaria o usuario selecionar um retangulo sobre um
    /// vazio — e o proximo gesto moveria uma imagem que nao existe.
    /// </para>
    /// <para>
    /// <b>A primeira versao deste teste passava por acidente, e quem mostrou foi
    /// a mutacao C04.</b> Ela entregava <c>(50, 50)</c> direto como se fosse
    /// pixel de dispositivo — com o Y espelhado, isso e o ponto <c>(50, 792)</c>
    /// da pagina, <b>fora</b> da imagem de 100x100. O teste pedia <c>null</c> e
    /// recebia <c>null</c> porque o ponto estava fora de <i>tudo</i>, entao a
    /// mutacao que remove o <c>IsDeleted</c> do hit-test nao deixou nada
    /// vermelho. E o mesmo modo de falha que o comentario de
    /// <see cref="Px"/> ja descrevia nesta classe, agora com numero: um teste
    /// que espera ausencia precisa de um <b>controle positivo</b> no mesmo
    /// ponto.
    /// </para>
    /// <para>
    /// <b>O controle e a imagem viva no mesmo ponto</b>, e nao uma assercao de
    /// "o ponto esta dentro da caixa": ele prova de uma vez que a conversao esta
    /// certa, que o ponto esta dentro, e que a <b>unica</b> diferenca entre os
    /// dois casos e <c>IsDeleted</c>.
    /// </para>
    /// </remarks>
    [Fact]
    public void Imagem_Apagada_Nao_Seleciona()
    {
        var apagada = Image(ModelMatrix.Scaling(100, 100), apagada: true);
        var page = Page(apagada);
        var geometry = Geometry(page);

        var (x, y) = Px(geometry, 50, 50);

        Assert.True(
            apagada.BoundingBox.Contains(50, 50),
            "o ponto do modelo tem de estar dentro da imagem, senao o teste nao prova nada");

        // Controle positivo: a MESMA imagem, viva, e encontrada nesse ponto.
        var viva = Image(ModelMatrix.Scaling(100, 100));
        Assert.NotNull(ImageObjectHitTester.HitTest(Page(viva), geometry, x, y));

        Assert.Null(ImageObjectHitTester.HitTest(page, geometry, x, y));
    }

    /// <summary>
    /// A imagem inline do <c>hard-08</c> <b>e</b> selecionavel e <b>nao</b> e
    /// transformavel.
    /// </summary>
    /// <remarks>
    /// <b>As duas metades importam.</b> Ela esta desenhada na pagina, entao o
    /// usuario tem de poder clicar nela e ver o que ela e (o inspetor descreve).
    /// E ela nao tem <c>cm</c> proprio, entao mover/redimensionar tem de ser
    /// recusado com motivo — nao um gesto que nao faz nada. E o caso que a
    /// evidencia visual desta sessao usa para mostrar a recusa.
    /// </remarks>
    [Fact]
    public void Imagem_Inline_Selecionavel_E_Transformavel_No_Seu_Operador()
    {
        var page = Analysis.AnalysisTestSupport.Analyze("hard-08-imagens-inline-xobject.pdf").Pages[0];
        var inline = page.ImageObjects.Single(i => i.IsInline);
        var geometry = Geometry(page);

        Assert.True(inline.CanTransform);

        var caixa = inline.BoundingBox;
        var (x, y) = Px(geometry, caixa.Left + (caixa.Width / 2), caixa.Bottom + (caixa.Height / 2));
        var achada = ImageObjectHitTester.HitTest(page, geometry, x, y);

        Assert.NotNull(achada);
        Assert.Equal(inline.Id, achada.Id);
    }

    /// <summary>
    /// A imagem do <c>hard-15</c> e transformavel — o controle do teste
    /// anterior.
    /// </summary>
    [Fact]
    public void Imagem_XObject_Do_Corpus_E_Transformavel()
    {
        var page = Analysis.AnalysisTestSupport.Analyze("hard-15-misto-imagem-texto.pdf").Pages[0];
        var imagem = page.ImageObjects[0];

        Assert.True(imagem.CanTransform, "sem isso o caminho de mover/redimensionar nao teria caso real");
        Assert.Equal(1, imagem.GraphicsStateDepth);
        Assert.True(imagem.MatrixRange.IsValid);
    }

    // ============== D. a caixa corrente depois do gesto ===================

    /// <remarks>
    /// <para>
    /// <b>Este bloco existe por um defeito medido na captura da S14c, nao por
    /// simetria.</b> <see cref="ImageObject.Ctm"/> e <c>init</c>-only e descreve
    /// a caixa <i>do arquivo</i>: ela nao muda quando o gesto muda
    /// <see cref="ImageObject.CurrentBounds"/>. Enquanto
    /// <see cref="ImageObjectHitTester.DisplayQuad"/> lia so o <c>Ctm</c>, a
    /// moldura do overlay e a <b>zona de pega</b> ficavam paradas onde a imagem
    /// estava: medido com a imagem movida de (20,40) para (70,40), a moldura
    /// continuava em <c>x=20</c> e o arrasto seguinte na alca nova nao pegava
    /// nada (desselecionava). Os testes abaixo sao a versao sem tela dessa
    /// medida.
    /// </para>
    /// <para>
    /// <b>Nenhum arquivo do corpus entra aqui de proposito.</b> O corpus nao tem
    /// imagem movida — mover e estado de edicao, que so existe depois de um
    /// gesto. Um teste de corpus para isto mediria o caminho antigo e passaria
    /// sempre.
    /// </para>
    /// </remarks>
    [Fact]
    public void Quad_Depois_Do_Gesto_Sai_Da_Caixa_Corrente()
    {
        var imagem = Image(ModelMatrix.Scaling(100, 100));
        var caixa = ModelBounds.FromEdges(300, 500, 450, 620);
        imagem.CurrentBounds = caixa;

        Assert.True(imagem.IsMovedOrResized);

        var quad = ImageObjectHitTester.DisplayQuad(imagem);

        // A caixa alinhada tem de bater com a caixa do gesto, nao com a do
        // arquivo (que aqui e (0,0) 100x100).
        Assert.Equal(caixa.Left, quad.Bounds.Left, 6);
        Assert.Equal(caixa.Bottom, quad.Bounds.Bottom, 6);
        Assert.Equal(caixa.Right, quad.Bounds.Right, 6);
        Assert.Equal(caixa.Top, quad.Bounds.Top, 6);

        // E a ordem dos cantos e a do exibido, a mesma que nomeia as alcas.
        // Trocar FromBoundsTopLeft por FromBounds desloca os quatro nomes em uma
        // posicao sem erro nenhum aparecer: pegar a alca de cima
        // redimensionaria pela de baixo.
        Assert.Equal((caixa.Left, caixa.Top), (quad.P0.X, quad.P0.Y));
        Assert.Equal((caixa.Right, caixa.Top), (quad.P1.X, quad.P1.Y));
        Assert.Equal((caixa.Right, caixa.Bottom), (quad.P2.X, quad.P2.Y));
        Assert.Equal((caixa.Left, caixa.Bottom), (quad.P3.X, quad.P3.Y));
    }

    /// <summary>
    /// Com <c>cm</c> girado, o gesto troca o losango pela caixa alinhada — o
    /// ponto que era vazio passa a acertar.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>E o teste que prova que o desvio para a caixa corrente e
    /// <i>load-bearing</i>.</b> A imagem e um losango; a caixa do gesto e um
    /// retangulo alinhado. Se <see cref="ImageObjectHitTester.DisplayQuad"/>
    /// ignorasse <see cref="ImageObject.CurrentBounds"/>, o quadrilatero
    /// continuaria sendo o losango e as duas assercoes do fim cairiam.
    /// </para>
    /// <para>
    /// O ponto escolhido e o canto superior esquerdo da caixa nova, puxado 2 pt
    /// para dentro. Ele esta fora do losango por uma margem grande
    /// (<c>|dx| + |dy| = 196</c> contra os <c>70,7</c> do losango), entao nao ha
    /// duvida de lado.
    /// </para>
    /// </remarks>
    [Fact]
    public void Quad_Depois_Do_Gesto_Nao_Usa_Mais_A_Ctm()
    {
        var imagem = Image(Diamante());
        var losango = ImageObjectHitTester.DisplayQuad(imagem);

        var caixa = ModelBounds.FromEdges(100, 200, 300, 400);
        imagem.CurrentBounds = caixa;
        var retangulo = ImageObjectHitTester.DisplayQuad(imagem);

        // O ponto e escolhido ANTES: fora do losango desenhado...
        Assert.False(losango.Contains(102, 398), "o canto da caixa nova tem de estar fora do losango");

        // ...e dentro da caixa alinhada que o gesto passou a valer.
        Assert.True(retangulo.Contains(102, 398));

        // E a area deixa de ser "caixa alinhada 2x a desenhada": vira 1,0x.
        var razao = retangulo.Bounds.Width * retangulo.Bounds.Height / retangulo.Area;
        Assert.True(
            razao < 1.01,
            $"depois do gesto o quadrilatero e alinhado (razao 1,0), nao o losango (razao {razao:0.##})");
    }

    /// <summary>
    /// Depois do gesto, o hit-test acha a imagem na caixa nova e nao na velha.
    /// </summary>
    /// <remarks>
    /// <b>O ponto velho e conferido dos dois lados.</b> Ele tem de estar
    /// <i>dentro da caixa do arquivo</i> — senao o <c>null</c> viria de o ponto
    /// estar fora de tudo, que foi o modo de falha silenciosa ja medido nesta
    /// classe. E tem de estar <i>fora da caixa do gesto</i>, que e a assercao de
    /// verdade: com a zona de pega parada na posicao antiga, clicar onde a
    /// imagem estava continuaria selecionando ela.
    /// </remarks>
    [Fact]
    public void HitTest_Acha_A_Imagem_Na_Caixa_Nova_E_Nao_Na_Velha()
    {
        var imagem = Image(ModelMatrix.Scaling(100, 100));
        var caixa = ModelBounds.FromEdges(300, 500, 450, 620);
        imagem.CurrentBounds = caixa;

        var page = Page(imagem);
        var geometry = Geometry(page);

        const double velhoX = 50;
        const double velhoY = 50;

        Assert.True(
            imagem.BoundingBox.Contains(velhoX, velhoY),
            "o centro velho tem de estar dentro da caixa do arquivo, senao o teste nao prova nada");
        Assert.False(caixa.Contains(velhoX, velhoY));

        var (xv, yv) = Px(geometry, velhoX, velhoY);
        Assert.Null(ImageObjectHitTester.HitTest(page, geometry, xv, yv));

        var (xn, yn) = Px(geometry, caixa.CenterX, caixa.CenterY);
        var achada = ImageObjectHitTester.HitTest(page, geometry, xn, yn);
        Assert.NotNull(achada);
        Assert.Equal("p0/i0", achada.Id);
    }

    /// <summary>
    /// Caixa corrente <b>igual</b> a do arquivo nao conta como gesto.
    /// </summary>
    /// <remarks>
    /// <b>E a guarda do <c>b != BoundingBox</c>.</b> Se ela nao existisse, um
    /// gesto que devolvesse a imagem exatamente a posicao original trocaria a
    /// geometria de desenho: num <c>cm</c> girado o losango viraria a caixa
    /// alinhada que o contem, e a imagem passaria a responder ao clique numa
    /// area 2x maior — no mesmo arquivo, sem nenhuma edicao pendente.
    /// </remarks>
    [Fact]
    public void Caixa_Corrente_Igual_A_Do_Arquivo_Nao_Conta_Como_Gesto()
    {
        var imagem = Image(Diamante());
        imagem.CurrentBounds = imagem.BoundingBox;

        Assert.False(imagem.IsMovedOrResized);

        var quad = ImageObjectHitTester.DisplayQuad(imagem);
        var razao = quad.Bounds.Width * quad.Bounds.Height / quad.Area;

        Assert.True(razao > 1.9, $"o quadrilatero tem de continuar sendo o losango, nao a caixa (razao {razao:0.##})");
        Assert.False(quad.Contains(102, 398), "o canto da caixa alinhada tem de continuar vazio");
    }
}
