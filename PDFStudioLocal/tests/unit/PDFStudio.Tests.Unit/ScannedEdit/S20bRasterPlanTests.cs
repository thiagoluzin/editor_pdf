using PDFStudio.DocumentModel;
using PDFStudio.ScannedEdit;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// O plano de raster do OCR escaneado (S20b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Este e o elo que faltava na Fase 5.</b> O
/// <see cref="ScannedEditPlanner"/> so aceita a pagina quando o bitmap do OCR
/// tem as <b>mesmas dimensoes</b> da imagem do arquivo (tolerancia de 1 px) —
/// mas o bitmap nasce de um render, e nada no sistema dizia em que escala
/// renderizar. Os testes da S20 nunca sentiram falta porque <b>desenham</b> o
/// scan (<see cref="S20Support.Desenhar"/>) e nunca renderizam um PDF de
/// verdade; e o furo so aparece na tela, que nao tem teste.
/// </para>
/// <para>
/// O que se prova aqui e a <b>decisao</b> (qual imagem, qual escala, e quando
/// recusar antes de gastar o render), que e a parte que da para testar sem
/// PDFium.
/// </para>
/// </remarks>
public sealed class S20bRasterPlanTests
{
    /// <summary>300x400 pt com 600x800 px = 144 dpi, o caso do proprio S20.</summary>
    private const double LarguraPt = S20Support.LarguraPaginaPt;
    private const double AlturaPt = S20Support.AlturaPaginaPt;

    [Fact]
    public void EscalaPara_ConverteAmostrasDaImagemEmFatorDeRender()
    {
        // 600 amostras numa pagina de 300 pt: cada ponto vira 2 pixels (144 dpi).
        Assert.Equal(2.0, OcrRasterPlan.EscalaPara(600, 300));

        // Metade da resolucao: 72 dpi, 1 pixel por ponto.
        Assert.Equal(1.0, OcrRasterPlan.EscalaPara(300, 300));
    }

    [Fact]
    public void EscalaPara_RecusaImagemSemAmostrasOuPaginaSemLargura()
    {
        // Dividir por zero devolveria infinito e o render estouraria a memoria
        // com uma escala absurda; a excecao e mais barata que o bitmap.
        Assert.Throws<ArgumentOutOfRangeException>(() => OcrRasterPlan.EscalaPara(0, 300));
        Assert.Throws<ArgumentOutOfRangeException>(() => OcrRasterPlan.EscalaPara(600, 0));
    }

    [Fact]
    public void Escolher_PaginaEImagemNaMesmaProporcao_DaOPlanoNaGrade()
    {
        var plano = OcrRasterPlan.Escolher(Pagina(), [Imagem()]);

        Assert.True(plano.Ok, plano.Motivo);
        Assert.Equal(2.0, plano.Escala);
        Assert.Equal(S20Support.Largura, plano.LarguraEsperada);
        Assert.Equal(S20Support.Altura, plano.AlturaEsperada);
        Assert.True(plano.BateComAGrade, plano.Motivo);

        // O motivo tem de trazer os numeros: "renderizar a 144 dpi" e a unica
        // pista de por que o render vai custar caro nesta pagina.
        Assert.Contains("144 dpi", plano.Motivo);
    }

    [Fact]
    public void Escolher_PrefereAMaiorImagem_IndependenteDaOrdem()
    {
        // Num scan de pagina inteira o carimbo e o logo tambem estao na pagina,
        // e sao menores. A correlacao do planejador e por dimensao: escolher o
        // logo daria uma escala de 14 dpi e o OCR nao leria nada.
        var logo = Imagem(60, 80, objeto: 6);
        var scan = Imagem(600, 800, objeto: 5);

        var comLogoPrimeiro = OcrRasterPlan.Escolher(Pagina(), [logo, scan]);
        var comScanPrimeiro = OcrRasterPlan.Escolher(Pagina(), [scan, logo]);

        Assert.True(comLogoPrimeiro.Ok, comLogoPrimeiro.Motivo);
        Assert.Same(scan, comLogoPrimeiro.Imagem);
        Assert.Same(scan, comScanPrimeiro.Imagem);
    }

    [Fact]
    public void Escolher_RecusaImagemInline()
    {
        var plano = OcrRasterPlan.Escolher(Pagina(), [Imagem(inline: true)]);

        Assert.False(plano.Ok);
        Assert.Null(plano.Imagem);
        Assert.Equal(0, plano.Escala);

        // Sem dizer que o problema e "nao pode ser redefinida", a mensagem nao
        // distingue "sem imagem" de "imagem que nao da para trocar".
        Assert.Contains("redefinida", plano.Motivo);
    }

    [Fact]
    public void Escolher_RecusaImagemDentroDeFormXObject()
    {
        var plano = OcrRasterPlan.Escolher(Pagina(), [Imagem(emForm: true)]);

        Assert.False(plano.Ok);
        Assert.Contains("redefinida", plano.Motivo);
    }

    [Fact]
    public void Escolher_RecusaImagemSemObjetoIndireto()
    {
        var plano = OcrRasterPlan.Escolher(Pagina(), [Imagem(objeto: 0)]);

        Assert.False(plano.Ok);
        Assert.Contains("redefinida", plano.Motivo);
    }

    [Fact]
    public void Escolher_RecusaPaginaSemImagem()
    {
        var plano = OcrRasterPlan.Escolher(Pagina(), []);

        Assert.False(plano.Ok);
        Assert.Contains("nao tem imagem nenhuma", plano.Motivo);
    }

    [Fact]
    public void Escolher_RecusaPaginaSemDimensaoEmPontos()
    {
        // So a LARGURA esta zerada, de proposito: com os dois eixos zerados,
        // um `||` virado em `&&` continuaria recusando e o mutante passaria por
        // um teste sem lacuna nenhuma. Um eixo invalido basta para a escala nao
        // existir.
        var plano = OcrRasterPlan.Escolher(Pagina(larguraPt: 0, alturaPt: AlturaPt), [Imagem()]);

        Assert.False(plano.Ok);
        Assert.Contains("pt", plano.Motivo);
        Assert.Equal(0, plano.LarguraEsperada);
    }

    [Fact]
    public void Escolher_RecusaQuandoPaginaEImagemTemProporcoesDiferentes()
    {
        // A pagina e 3:4 e a imagem 6:7. Renderizar na largura da imagem da
        // 600x800, e a grade da imagem e 600x700: 100 px de diferenca, muito
        // acima da tolerancia de 1 px do planejador.
        var plano = OcrRasterPlan.Escolher(Pagina(), [Imagem(600, 700)]);

        Assert.False(plano.Ok);
        Assert.False(plano.BateComAGrade);

        // O ponto da mensagem: as duas grades aparecem. "A resolucao nao bate"
        // obriga quem depura a abrir o PDF e medir os dois lados de novo.
        Assert.Contains("600x800", plano.Motivo);
        Assert.Contains("600x700", plano.Motivo);
    }

    [Fact]
    public void Escolher_AceitaDiferencaDeUmPixel_DentroDaTolerancia()
    {
        // O arredondamento do render nao e exato: 801 contra os 800 esperados
        // cabe na tolerancia do planejador e nao pode virar recusa.
        var plano = OcrRasterPlan.Escolher(Pagina(), [Imagem(600, 801)]);

        Assert.True(plano.Ok, plano.Motivo);
        Assert.True(plano.BateComAGrade, plano.Motivo);
    }

    [Fact]
    public void Escolher_RecusaDiferencaDeDoisPixels_AcimaDaTolerancia()
    {
        var plano = OcrRasterPlan.Escolher(Pagina(), [Imagem(600, 802)]);

        Assert.False(plano.Ok);
        Assert.False(plano.BateComAGrade);
    }

    [Fact]
    public void BateComAGrade_SemImagem_EhFalso()
    {
        var plano = new OcrRasterPlan(false, null, 0, 0, 0, "sem imagem");

        Assert.False(plano.BateComAGrade);
    }

    private static PageModel Pagina(double larguraPt = LarguraPt, double alturaPt = AlturaPt) =>
        new() { PageIndex = 0, WidthPt = larguraPt, HeightPt = alturaPt };

    private static ImageObject Imagem(
        int largura = S20Support.Largura,
        int altura = S20Support.Altura,
        int objeto = 5,
        bool inline = false,
        bool emForm = false) =>
        new()
        {
            Id = "p0/i0",
            PageIndex = 0,
            WidthInSamples = largura,
            HeightInSamples = altura,
            BitsPerComponent = 8,
            XObjectObjectNumber = objeto,
            IsInline = inline,
            InsideFormXObject = emForm,
        };
}
