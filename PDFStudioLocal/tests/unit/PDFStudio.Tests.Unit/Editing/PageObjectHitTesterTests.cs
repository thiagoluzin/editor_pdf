using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S14c — <see cref="PageObjectHitTester"/>: quem esta sob o ponto quando a
/// pagina tem texto <b>e</b> imagem.
/// </summary>
/// <remarks>
/// <para>
/// <b>O arquivo que obriga a decisao e <c>hard-15</c>.</b> Medido em
/// 2026-09-15: a imagem <c>p0/i0</c> tem o range <c>[23..31)</c> e os cinco
/// blocos de texto tem <c>[56..91)</c> em diante, todos na mesma stream
/// <c>p0/c0</c> — e <b>as cinco caixas de texto caem dentro da caixa da
/// imagem</b>. Sem a comparacao de ordem de desenho, um clique sobre o texto
/// selecionaria a imagem.
/// </para>
/// <para>
/// <b>Cada teste de "vence o texto" afirma tambem que a imagem teria vencido
/// sozinha.</b> Sem essa metade, o teste passaria mesmo que o ponto estivesse
/// fora da imagem — ou seja, mediria o vazio em vez da decisao. E o mesmo
/// cuidado que o teste do losango precisou.
/// </para>
/// </remarks>
public sealed class PageObjectHitTesterTests
{
    private const string Arquivo = "hard-15-misto-imagem-texto.pdf";

    private static (PageModel Page, PageGeometry Geometry) Cenario()
    {
        var page = Analysis.AnalysisTestSupport.Analyze(Arquivo).Pages[0];
        return (page, TextObjectHitTester.DisplayGeometry(page, scale: 1));
    }

    private static (double X, double Y) Px(PageGeometry geometry, double xPt, double yPt)
    {
        var p = geometry.ToPixels(xPt, yPt);
        return (p.X, p.Y);
    }

    /// <summary>Centro da caixa de um bloco de texto, em pontos da pagina.</summary>
    private static (double X, double Y) CentroDe(TextObject texto) =>
        (texto.BoundingBox.Left + (texto.BoundingBox.Width / 2),
         texto.BoundingBox.Bottom + (texto.BoundingBox.Height / 2));

    // ===================== A. texto por cima da imagem ====================

    /// <summary>
    /// Um clique sobre o texto que esta desenhado por cima da imagem devolve o
    /// <b>texto</b>.
    /// </summary>
    /// <remarks>
    /// <b>O teste que sustenta a sessao.</b> Ele afirma as duas metades: o texto
    /// responde, <b>e</b> a imagem tambem responderia naquele ponto. Sem a
    /// segunda, um hit-test que ignorasse imagem passaria.
    /// </remarks>
    [Fact]
    public void Texto_Desenhado_Por_Cima_Da_Imagem_Vence()
    {
        var (page, geometry) = Cenario();
        var texto = page.TextObjects[0];
        var imagem = page.ImageObjects[0];

        var (xPt, yPt) = CentroDe(texto);

        // A imagem cobre este ponto: e o que faz a decisao existir.
        Assert.True(
            ImageObjectHitTester.DisplayQuad(imagem).Contains(xPt, yPt),
            $"o ponto ({xPt:0.#}, {yPt:0.#}) tem de estar DENTRO da imagem");

        var (x, y) = Px(geometry, xPt, yPt);
        var achado = PageObjectHitTester.Pick(page, geometry, x, y);

        Assert.False(achado.IsEmpty);
        Assert.NotNull(achado.Text);
        Assert.Null(achado.Image);
        Assert.Equal(texto.Id, achado.ObjectId);
    }

    /// <summary>
    /// Todos os cinco blocos de texto do <c>hard-15</c> vencem a imagem — nao so
    /// o primeiro.
    /// </summary>
    /// <remarks>
    /// Um so caso passaria por coincidencia de ordem da lista. Os cinco passam
    /// porque a comparacao e por <c>Range.Start</c>.
    /// </remarks>
    [Fact]
    public void Todos_Os_Textos_Do_Hard15_Vencem_A_Imagem()
    {
        var (page, geometry) = Cenario();
        var imagem = page.ImageObjects[0];

        Assert.Equal(5, page.TextObjects.Count);

        foreach (var texto in page.TextObjects)
        {
            var (xPt, yPt) = CentroDe(texto);
            Assert.True(ImageObjectHitTester.DisplayQuad(imagem).Contains(xPt, yPt));

            var (x, y) = Px(geometry, xPt, yPt);
            Assert.Equal(texto.Id, PageObjectHitTester.Pick(page, geometry, x, y).ObjectId);
        }
    }

    // ==================== B. a imagem fora do texto ======================

    /// <summary>
    /// Um clique na imagem <b>fora</b> das caixas de texto devolve a
    /// <b>imagem</b>.
    /// </summary>
    /// <remarks>
    /// O outro lado da moeda: sem este, "vence o texto" poderia ser implementado
    /// como "imagem nunca e selecionavel" e o recurso inteiro nao existiria.
    /// O ponto escolhido e comprovadamente dentro da imagem e fora de todos os
    /// textos.
    /// </remarks>
    [Fact]
    public void Imagem_Fora_Dos_Textos_Seleciona_A_Imagem()
    {
        var (page, geometry) = Cenario();
        var imagem = page.ImageObjects[0];

        // (350, 400): dentro da imagem (x 20..420, y 40..800) e abaixo de todos
        // os textos (o mais baixo termina em y=589).
        const double xPt = 350;
        const double yPt = 400;

        Assert.True(ImageObjectHitTester.DisplayQuad(imagem).Contains(xPt, yPt));

        foreach (var texto in page.TextObjects)
        {
            Assert.False(
                texto.Quad.Contains(xPt, yPt),
                $"{texto.Id} nao podia cobrir o ponto — o teste mediria outra coisa");
        }

        var (x, y) = Px(geometry, xPt, yPt);
        var achado = PageObjectHitTester.Pick(page, geometry, x, y);

        Assert.False(achado.IsEmpty);
        Assert.Null(achado.Text);
        Assert.NotNull(achado.Image);
        Assert.Equal(imagem.Id, achado.ObjectId);
    }

    // ============================ C. o vazio =============================

    /// <summary>Ponto fora de tudo nao devolve objeto.</summary>
    /// <remarks>
    /// <c>(550, 400)</c> esta a direita da imagem (que termina em x=420) e fora
    /// dos textos. E o lado que impede o picker de "sempre achar alguma coisa".
    /// </remarks>
    [Fact]
    public void Ponto_No_Vazio_Nao_Seleciona()
    {
        var (page, geometry) = Cenario();

        var (x, y) = Px(geometry, 550, 400);
        var achado = PageObjectHitTester.Pick(page, geometry, x, y);

        Assert.True(achado.IsEmpty);
        Assert.Null(achado.ObjectId);
    }

    // ================== D. a pagina so com texto (controle) ===============

    /// <summary>
    /// Numa pagina <b>sem</b> imagem o picker se comporta como a selecao de
    /// texto que ja existia.
    /// </summary>
    /// <remarks>
    /// <b>Acrescentar imagem nao pode mudar o que ja funcionava.</b> Este e o
    /// controle da sessao: o caminho antigo continua dando o mesmo resultado.
    /// </remarks>
    [Fact]
    public void Pagina_Sem_Imagem_Mantem_A_Selecao_De_Texto()
    {
        var page = Analysis.AnalysisTestSupport.Analyze("hard-09-fontes-std14-subset.pdf").Pages[0];
        Assert.Empty(page.ImageObjects);

        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1);
        var texto = page.TextObjects[0];
        var (xPt, yPt) = CentroDe(texto);
        var (x, y) = Px(geometry, xPt, yPt);

        var achado = PageObjectHitTester.Pick(page, geometry, x, y);

        Assert.Equal(texto.Id, achado.ObjectId);
        Assert.NotNull(achado.Text);
    }

    /// <summary>
    /// O picker concorda com o hit-test de texto da S09 em todo objeto da
    /// pagina, quando nao ha imagem.
    /// </summary>
    /// <remarks>
    /// <b>A prova de que a sessao nao regrediu a S09.</b> Compara o resultado
    /// novo com o antigo, objeto por objeto, em vez de afirmar um caso escolhido
    /// a mao.
    /// </remarks>
    [Theory]
    [InlineData("hard-09-fontes-std14-subset.pdf")]
    [InlineData("hard-12-vetorial-sem-texto.pdf")]
    [InlineData("hard-14-tabela-grade.pdf")]
    public void Sem_Imagem_O_Picker_Concorda_Com_A_S09(string arquivo)
    {
        var page = Analysis.AnalysisTestSupport.Analyze(arquivo).Pages[0];
        var geometry = TextObjectHitTester.DisplayGeometry(page, scale: 1);

        foreach (var texto in page.TextObjects)
        {
            var (xPt, yPt) = CentroDe(texto);
            var (x, y) = Px(geometry, xPt, yPt);

            var antigo = TextObjectHitTester.HitTest(page, geometry, x, y);
            var novo = PageObjectHitTester.Pick(page, geometry, x, y);

            Assert.Equal(antigo?.Id, novo.ObjectId);
        }
    }
}
