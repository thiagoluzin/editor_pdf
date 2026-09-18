using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S14c — <see cref="ImageDragPlanner"/>: que caixa sai do gesto de imagem.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a conta saiu da UI.</b> O projeto de teste de unidade nao
/// referencia <c>PDFStudio.UI</c>: uma conta escrita no code-behind do controle
/// nasce sem teste. Aqui ela tem teste de <b>conteudo</b> — o canto que fica
/// parado, a normalizacao, o piso de tamanho e o clique sem arrasto.
/// </para>
/// <para>
/// <b>O que estes testes nao provam.</b> Que o retangulo na tela acompanha o
/// ponteiro. Isso e captura de janela.
/// </para>
/// </remarks>
public sealed class ImageDragPlannerTests
{
    /// <summary>Imagem de 200x80 pt em (60, 700) — a geometria do <c>hard-08</c>.</summary>
    private static readonly ModelBounds Original = new(60, 700, 200, 80);

    /// <summary>Tolerancia de acerto da alca, em pontos.</summary>
    private const double Tolerancia = 6.0;

    // ============================== A. mover =============================

    /// <summary>Mover translada a caixa e nao muda o tamanho.</summary>
    /// <remarks>
    /// Se o gesto de mover passasse pelo caminho de redimensionar, um arrasto
    /// diagonal mudaria o tamanho da imagem — e o usuario veria a imagem
    /// esticar quando so queria empurrar.
    /// </remarks>
    [Fact]
    public void Mover_Translada_Sem_Mudar_O_Tamanho()
    {
        var nova = ImageDragPlanner.BoundsFromDrag(Original, handle: null, dxPt: 30, dyPt: -25);

        Assert.Equal(90, nova.Left, 6);
        Assert.Equal(675, nova.Bottom, 6);
        Assert.Equal(200, nova.Width, 6);
        Assert.Equal(80, nova.Height, 6);
    }

    /// <summary>Mover para longe nao degenera a caixa.</summary>
    [Fact]
    public void Mover_Nao_Muda_A_Area()
    {
        var nova = ImageDragPlanner.BoundsFromDrag(Original, null, 1234.5, -987.25);

        Assert.Equal(Original.Width * Original.Height, nova.Width * nova.Height, 6);
    }

    // =========================== B. as quatro alcas =======================

    /// <summary>
    /// Cada alca move o <b>proprio</b> canto e deixa o canto <b>oposto</b>
    /// parado.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>E o que faz a imagem crescer para o lado que o usuario esta
    /// puxando.</b> Se as duas arestas do eixo andassem juntas, puxar o canto
    /// superior esquerdo moveria a imagem inteira em vez de estica-la.
    /// </para>
    /// <para>
    /// A assercao e sobre o canto oposto e nao sobre a largura: a largura mudar
    /// tambem aconteceria com um gesto que arrastasse os dois cantos.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(ImageResizeHandle.TopLeft, 60.0, 780.0)]
    [InlineData(ImageResizeHandle.TopRight, 260.0, 780.0)]
    [InlineData(ImageResizeHandle.BottomRight, 260.0, 700.0)]
    [InlineData(ImageResizeHandle.BottomLeft, 60.0, 700.0)]
    public void Alca_Move_O_Proprio_Canto_E_Deixa_O_Oposto_Parado(
        ImageResizeHandle alca, double cantoX, double cantoY)
    {
        var nova = ImageDragPlanner.BoundsFromDrag(Original, alca, dxPt: 20, dyPt: 15);

        // O canto oposto nao se mexe.
        var (opostoX, opostoY) = alca switch
        {
            ImageResizeHandle.TopLeft => (Original.Right, Original.Bottom),
            ImageResizeHandle.TopRight => (Original.Left, Original.Bottom),
            ImageResizeHandle.BottomRight => (Original.Left, Original.Top),
            _ => (Original.Right, Original.Top),
        };

        Assert.Equal(opostoX, ContemX(nova, opostoX), 6);
        Assert.Equal(opostoY, ContemY(nova, opostoY), 6);

        // O canto pego andou exatamente o deslocamento.
        Assert.Equal(cantoX + 20, CantoX(nova, alca), 6);
        Assert.Equal(cantoY + 15, CantoY(nova, alca), 6);
    }

    private static double ContemX(ModelBounds b, double x) =>
        Math.Abs(b.Left - x) < Math.Abs(b.Right - x) ? b.Left : b.Right;

    private static double ContemY(ModelBounds b, double y) =>
        Math.Abs(b.Bottom - y) < Math.Abs(b.Top - y) ? b.Bottom : b.Top;

    private static double CantoX(ModelBounds b, ImageResizeHandle alca) =>
        alca is ImageResizeHandle.TopLeft or ImageResizeHandle.BottomLeft ? b.Left : b.Right;

    private static double CantoY(ModelBounds b, ImageResizeHandle alca) =>
        alca is ImageResizeHandle.TopLeft or ImageResizeHandle.TopRight ? b.Top : b.Bottom;

    // ========================= C. arrasto invertido ======================

    /// <summary>
    /// Puxar a alca superior esquerda para <b>alem</b> da inferior direita
    /// produz uma caixa normalizada — e nao uma caixa negativa.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Sem normalizar, a caixa sai com largura e altura negativas</b> e
    /// <c>ImageEngine.PlanTransform</c> recusa por "a caixa nova nao tem area" —
    /// um motivo que nao faz sentido para quem acabou de arrastar. Mesma licao
    /// da S11d, do lado da caixa de texto.
    /// </para>
    /// <para>
    /// <b>A assercao e sobre os numeros, e nao sobre "e igual ao arrasto pelo
    /// canto oposto".</b> A primeira versao deste teste comparava com um arrasto
    /// do canto inferior direito e estava <i>errada</i>: quem redimensiona pela
    /// alca superior esquerda mantem o canto <b>inferior direito</b> parado em
    /// (260, 700), e nao existe arrasto do canto oposto que produza a mesma
    /// caixa — o canto que ficaria parado seria outro. O retangulo que sai e o
    /// de cantos (260, 700) e (360, 680), normalizado.
    /// </para>
    /// </remarks>
    [Fact]
    public void Alca_Invertida_Normaliza_A_Caixa()
    {
        // Puxa o canto superior esquerdo 300 pt para a direita e 100 pt para
        // baixo: passa da base e da direita.
        var invertida = ImageDragPlanner.BoundsFromDrag(
            Original, ImageResizeHandle.TopLeft, dxPt: 300, dyPt: -100);

        // O canto parado e o inferior direito (260, 700); o pego foi para
        // (360, 680). A caixa e o retangulo desses dois cantos, normalizado.
        Assert.Equal(260, invertida.Left, 6);
        Assert.Equal(680, invertida.Bottom, 6);
        Assert.Equal(360, invertida.Right, 6);
        Assert.Equal(700, invertida.Top, 6);

        Assert.True(invertida.Width > 0, $"largura = {invertida.Width}");
        Assert.True(invertida.Height > 0, $"altura = {invertida.Height}");
    }

    // ===================== D. o que o gesto recusa =======================

    /// <summary>Um clique sem arrasto nao produz caixa nova.</summary>
    /// <remarks>
    /// <b>O construtor de <c>ImageBoundsCommand</c> recusa com excecao</b> quando
    /// a caixa de destino e a de origem ("Nao ha o que ajustar"). A interface nao
    /// pode descobrir isso por excecao nem empilhar um comando que nao muda nada
    /// — por isso o motivo e calculado <b>antes</b>.
    /// </remarks>
    [Fact]
    public void Clique_Sem_Arrasto_Tem_Motivo()
    {
        var igual = ImageDragPlanner.BoundsFromDrag(Original, null, 0, 0);

        var motivo = ImageDragPlanner.Problem(Original, igual);

        Assert.NotNull(motivo);
        Assert.Contains("arraste", motivo, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Redimensionar abaixo do piso e recusado com o numero na mensagem.
    /// </summary>
    /// <remarks>
    /// O piso e de <b>usabilidade</b>, nao do motor: <c>PlanTransform</c> so
    /// recusa caixa sem area. Uma imagem de 0,3 pt e gravavel e impossivel de
    /// pegar de volta com o mouse.
    /// </remarks>
    [Fact]
    public void Redimensionar_Abaixo_Do_Piso_Tem_Motivo_Com_O_Numero()
    {
        var minuscula = ImageDragPlanner.BoundsFromDrag(
            Original, ImageResizeHandle.TopRight, dxPt: -198, dyPt: -78);

        var motivo = ImageDragPlanner.Problem(Original, minuscula);

        Assert.NotNull(motivo);
        Assert.Contains("8", motivo);
        Assert.Contains("lado minimo", motivo);
    }

    /// <summary>Uma caixa que passou no piso nao tem motivo.</summary>
    /// <remarks>
    /// O controle de <see cref="Redimensionar_Abaixo_Do_Piso_Tem_Motivo_Com_O_Numero"/>:
    /// sem ele, um <c>Problem</c> que sempre recusasse passaria nos dois testes
    /// de recusa e o gesto nunca funcionaria.
    /// </remarks>
    [Fact]
    public void Caixa_Valida_Nao_Tem_Motivo()
    {
        var nova = ImageDragPlanner.BoundsFromDrag(Original, ImageResizeHandle.TopRight, 40, 20);

        Assert.Null(ImageDragPlanner.Problem(Original, nova));
    }

    // =========================== E. achar a alca =========================

    /// <summary>Os quatro cantos sao encontrados dentro da tolerancia.</summary>
    [Theory]
    [InlineData(ImageResizeHandle.TopLeft)]
    [InlineData(ImageResizeHandle.TopRight)]
    [InlineData(ImageResizeHandle.BottomRight)]
    [InlineData(ImageResizeHandle.BottomLeft)]
    public void HandleAt_Acha_Os_Quatro_Cantos(ImageResizeHandle esperada)
    {
        var (x, y) = esperada switch
        {
            ImageResizeHandle.TopLeft => (Original.Left, Original.Top),
            ImageResizeHandle.TopRight => (Original.Right, Original.Top),
            ImageResizeHandle.BottomRight => (Original.Right, Original.Bottom),
            _ => (Original.Left, Original.Bottom),
        };

        Assert.Equal(esperada, ImageDragPlanner.HandleAt(Original, x, y, Tolerancia));
    }

    /// <summary>O centro da imagem nao e alca nenhuma.</summary>
    /// <remarks>
    /// Sem esta, um <c>HandleAt</c> que devolvesse sempre a primeira alca
    /// passaria no teste dos cantos e transformaria todo arrasto em
    /// redimensionamento.
    /// </remarks>
    [Fact]
    public void HandleAt_No_Centro_Nao_Acha_Alca()
    {
        var centroX = Original.Left + (Original.Width / 2);
        var centroY = Original.Bottom + (Original.Height / 2);

        Assert.Null(ImageDragPlanner.HandleAt(Original, centroX, centroY, Tolerancia));
    }

    /// <summary>Justamente fora da tolerancia nao acha alca.</summary>
    [Fact]
    public void HandleAt_Fora_Da_Tolerancia_Nao_Acha()
    {
        var x = Original.Left + Tolerancia + 1;
        var y = Original.Top;

        Assert.Null(ImageDragPlanner.HandleAt(Original, x, y, Tolerancia));
    }

    /// <summary>Caixa vazia ou tolerancia zero nao acham alca.</summary>
    /// <remarks>
    /// Tolerancia zero acharia alca em todo canto <i>exato</i> — e como o
    /// ponteiro nunca cai no exato, o gesto ficaria inalcancavel. O guarda
    /// existe para o parametro invalido nao virar "alca sempre".
    /// </remarks>
    [Fact]
    public void HandleAt_Com_Entrada_Invalida_Nao_Acha()
    {
        Assert.Null(ImageDragPlanner.HandleAt(ModelBounds.Empty, 0, 0, Tolerancia));
        Assert.Null(ImageDragPlanner.HandleAt(Original, Original.Left, Original.Top, 0));
    }

    /// <summary>Alca desconhecida e erro de programacao, nao recusa silenciosa.</summary>
    [Fact]
    public void Alca_Desconhecida_Lanca()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImageDragPlanner.BoundsFromDrag(Original, (ImageResizeHandle)99, 1, 1));
    }

    // =================== F. a alca do quadrilatero exibido ================

    /// <summary>
    /// Losango de cantos conhecidos: um quadrado de 100 pt de lado girado 45°.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Os cantos sao escritos a mao, e nao por matriz.</b> Uma matriz de
    /// rotacao esconderia o que o teste mede atras de <c>cos</c> e <c>sin</c>: o
    /// que importa aqui e que os quatro cantos <b>nao</b> coincidem com os da
    /// caixa alinhada.
    /// </para>
    /// <para>
    /// Ordem igual a de <c>ImageObjectHitTester.DisplayQuad</c>: P0 topo-esquerda,
    /// P1 topo-direita, P2 base-direita, P3 base-esquerda.
    /// </para>
    /// </remarks>
    private static readonly ModelQuad Losango = new(
        new ModelPoint(100, 300),
        new ModelPoint(200, 250),
        new ModelPoint(100, 200),
        new ModelPoint(0, 250));

    /// <summary>Os quatro cantos do quadrilatero exibido sao encontrados.</summary>
    [Theory]
    [InlineData(ImageResizeHandle.TopLeft, 100, 300)]
    [InlineData(ImageResizeHandle.TopRight, 200, 250)]
    [InlineData(ImageResizeHandle.BottomRight, 100, 200)]
    [InlineData(ImageResizeHandle.BottomLeft, 0, 250)]
    public void HandleAt_No_Quadrilatero_Acha_O_Canto_Certo(
        ImageResizeHandle esperada, double x, double y)
    {
        Assert.Equal(esperada, ImageDragPlanner.HandleAt(Losango, x, y, Tolerancia));
    }

    /// <summary>
    /// O canto da caixa alinhada que <b>nao</b> e canto do quadrilatero nao pega
    /// alca nenhuma.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>E o teste que carrega a sessao.</b> A alca e desenhada no canto do
    /// quadrilatero; com um <c>cm</c> girado, o canto da caixa alinhada cai no
    /// <i>vazio</i> ao lado da imagem. Pegar por ali daria uma zona de pega
    /// flutuando fora da imagem — e, pior, sobre o que estiver desenhado embaixo.
    /// </para>
    /// <para>
    /// A segunda assercao e a diferenca entre as duas sobrecargas: a mesma
    /// coordenada, na caixa alinhada, <b>e</b> um canto. Sem ela, um teste que so
    /// afirmasse <c>null</c> passaria tambem se a sobrecarga de quadrilatero
    /// estivesse simplesmente quebrada.
    /// </para>
    /// </remarks>
    [Fact]
    public void HandleAt_No_Canto_Da_Caixa_Alinhada_Nao_Pega_No_Losango()
    {
        var caixaDoLosango = Losango.Bounds;

        Assert.Equal(0, caixaDoLosango.Left, 6);
        Assert.Equal(200, caixaDoLosango.Right, 6);
        Assert.Equal(200, caixaDoLosango.Bottom, 6);
        Assert.Equal(300, caixaDoLosango.Top, 6);

        // O canto superior-esquerdo da caixa alinhada nao pertence ao losango.
        Assert.Null(ImageDragPlanner.HandleAt(Losango, 0, 300, Tolerancia));

        // O mesmo ponto, medido pela caixa alinhada, e o canto de cima.
        Assert.Equal(
            ImageResizeHandle.TopLeft,
            ImageDragPlanner.HandleAt(caixaDoLosango, 0, 300, Tolerancia));
    }

    /// <summary>Quadrilatero degenerado nao pega alca.</summary>
    /// <remarks>
    /// Sem a guarda, todos os testes de lado empatam e <c>Contains</c>-like
    /// devolveria a primeira alca para <b>qualquer</b> ponto da pagina — o que
    /// faria todo clique virar redimensionamento.
    /// </remarks>
    [Fact]
    public void HandleAt_No_Quadrilatero_Degenerado_Nao_Acha()
    {
        Assert.Null(ImageDragPlanner.HandleAt(ModelQuad.Empty, 0, 0, Tolerancia));
        Assert.Null(ImageDragPlanner.HandleAt(Losango, 100, 300, 0));
    }

    /// <summary>
    /// Com a caixa alinhada, as duas sobrecargas concordam nos quatro cantos.
    /// </summary>
    /// <remarks>
    /// <b>Guarda de regressao da delegacao.</b> A sobrecarga de caixa passou a
    /// montar um quadrilatero e chamar a de quadrilatero; se a ordem dos cantos
    /// fosse trocada nessa montagem, os quatro nomes sairiam trocados — e pegar a
    /// alca de cima redimensionaria pela de baixo.
    /// </remarks>
    [Theory]
    [InlineData(ImageResizeHandle.TopLeft, 60, 780)]
    [InlineData(ImageResizeHandle.TopRight, 260, 780)]
    [InlineData(ImageResizeHandle.BottomRight, 260, 700)]
    [InlineData(ImageResizeHandle.BottomLeft, 60, 700)]
    public void As_Duas_Sobrecargas_Concordam_Na_Caixa_Alinhada(
        ImageResizeHandle esperada, double x, double y)
    {
        var pelaCaixa = ImageDragPlanner.HandleAt(Original, x, y, Tolerancia);
        var peloQuad = ImageDragPlanner.HandleAt(ExibidoDaCaixa(), x, y, Tolerancia);

        Assert.Equal(esperada, pelaCaixa);
        Assert.Equal(pelaCaixa, peloQuad);
    }

    /// <summary>
    /// <c>ModelQuad.FromBounds</c> <b>nao</b> serve como o quadrilatero exibido.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha medida, e nao suposta.</b> <c>FromBounds</c> comeca na
    /// base-esquerda; <c>DisplayQuad</c> comeca no topo-esquerda. Trocar um pelo
    /// outro desloca os quatro nomes de alca em uma posicao — pegar a alca de
    /// cima redimensionaria pela de baixo, sem erro nenhum aparecendo.
    /// </para>
    /// <para>
    /// Este teste existe para que uma "simplificacao" futura da sobrecarga de
    /// caixa (usar <c>FromBounds</c>, que e o obvio) quebre aqui, com nome
    /// legivel, em vez de virar defeito de campo.
    /// </para>
    /// </remarks>
    [Fact]
    public void ModelQuad_FromBounds_Tem_Outra_Ordem_Que_O_Exibido()
    {
        var porFromBounds = ModelQuad.FromBounds(Original);

        Assert.Equal(new ModelPoint(Original.Left, Original.Bottom), porFromBounds.P0);
        Assert.Equal(new ModelPoint(Original.Left, Original.Top), porFromBounds.P3);

        // O canto de baixo-esquerda, por FromBounds, e P0 — e a sobrecarga de
        // quadrilatero o chamaria de TopLeft.
        Assert.Equal(ImageResizeHandle.TopLeft, ImageDragPlanner.HandleAt(porFromBounds, 60, 700, Tolerancia));
        Assert.Equal(ImageResizeHandle.BottomLeft, ImageDragPlanner.HandleAt(ExibidoDaCaixa(), 60, 700, Tolerancia));
    }

    /// <summary>
    /// <c>ModelQuad.FromBoundsTopLeft</c> tem a ordem do exibido, e nao a do
    /// <c>FromBounds</c>.
    /// </summary>
    /// <remarks>
    /// <b>As duas fabricas da mesma forma, com ordens diferentes, e de
    /// proposito.</b> Esta e a que o hit-test e o overlay usam; a outra e a
    /// ordem de contorno generica. O teste fixa qual e qual para a escolha nao
    /// virar moeda jogada para o alto numa refatoracao.
    /// </remarks>
    [Fact]
    public void ModelQuad_FromBoundsTopLeft_Tem_A_Ordem_Do_Exibido()
    {
        var quad = ModelQuad.FromBoundsTopLeft(Original);

        Assert.Equal(new ModelPoint(Original.Left, Original.Top), quad.P0);
        Assert.Equal(new ModelPoint(Original.Right, Original.Top), quad.P1);
        Assert.Equal(new ModelPoint(Original.Right, Original.Bottom), quad.P2);
        Assert.Equal(new ModelPoint(Original.Left, Original.Bottom), quad.P3);
        Assert.Equal(quad, ExibidoDaCaixa());
    }

    /// <summary>
    /// A caixa alinhada como o overlay a desenha: cantos na ordem de
    /// <c>ImageObjectHitTester.DisplayQuad</c>.
    /// </summary>
    private static ModelQuad ExibidoDaCaixa() => ModelQuad.FromBoundsTopLeft(Original);
}
