using PDFStudio.DocumentModel;
using PDFStudio.Layout;

namespace PDFStudio.Tests.Unit.Layout;

/// <summary>
/// S21 — <b>"esta linha foi quebrada pela largura da coluna?"</b>, a pergunta que
/// decide se a linha seguinte e o mesmo paragrafo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Teste da regra, e nao do PDF.</b> As linhas sao construidas a mao, com a
/// medida do <c>real-04-word-2paginas.pdf</c> — o PDF de Word que expos o defeito.
/// Assim o teste continua dizendo <i>o que</i> a regra promete quando o corpus
/// mudar, e um numero diferente no limiar aparece aqui como falha nomeada em vez
/// de virar um paragrafo partido em algum DOCX.
/// </para>
/// <para>
/// <b>A medida e do PDF de verdade</b> (<c>85,75..502,08</c>; largura
/// <c>416,33 pt</c> para corpo 12). Os valores de borda direita usados sao os
/// medidos naquele arquivo.
/// </para>
/// </remarks>
public class S21WrappedLineTests
{
    private const double MedidaEsquerda = 85.75;
    private const double MedidaDireita = 502.08;

    /// <summary>Uma linha de corpo 12 com a borda direita pedida.</summary>
    private static LayoutLine Linha(double direita, double corpo = 12) => new()
    {
        PageIndex = 0,
        BaselineY = 700,
        Box = ModelBounds.FromEdges(MedidaEsquerda, 690, direita, 710),
        Spans = [new LayoutSpan("texto de teste", new LayoutTextStyle(null, corpo, false, false, ModelColor.Black))],
        FontSizePt = corpo,
    };

    private static bool Quebrada(LayoutLine linha) =>
        ParagraphBuilder.WasWrapped(linha, MedidaEsquerda, MedidaDireita, LayoutOptions.Default);

    [Fact]
    public void LinhaQueEncheAMedida_FoiQuebrada()
    {
        // 488,48 e a borda direita medida na linha 5 do real-04: enche 96,7% da
        // medida. A regra antiga (folga <= 12 pt) dizia que NAO — e partia o
        // paragrafo.
        Assert.True(Quebrada(Linha(488.48)));
    }

    [Fact]
    public void LinhaComFolgaDeUmaPalavra_FoiQuebrada()
    {
        // 477,54 (linha 9 do real-04): a folga ate a margem e 24,5 pt, que e a
        // largura da palavra que nao coube. E o caso que a regra antiga errava.
        Assert.True(Quebrada(Linha(477.54)));
    }

    [Fact]
    public void LinhaCurta_NaoFoiQuebrada()
    {
        // 345,47 (linha 20 do real-04): 62% da medida. A frase acabou aqui.
        Assert.False(Quebrada(Linha(345.47)));

        // 125,9 (linha 12): uma palavra so, fim de paragrafo evidente.
        Assert.False(Quebrada(Linha(125.90)));
    }

    [Fact]
    public void OLimiar_E85PorCentoDaMedida()
    {
        // O limiar e em FRACAO, nao em pontos: 85% de 416,33 = 353,88 pt de
        // largura preenchida, ou seja, borda direita em 439,63.
        const double limiar = MedidaEsquerda + (0.85 * (MedidaDireita - MedidaEsquerda));

        Assert.True(Quebrada(Linha(limiar)));
        Assert.False(Quebrada(Linha(limiar - 0.5)));
    }

    [Fact]
    public void CorpoMaior_ApertaOLimiarEmPontosMasNaoEmFracao()
    {
        // O mesmo limiar relativo vale para corpo 20: 85% da medida continua
        // sendo 85%, e o que muda e o valor em pontos. Um limiar fixo em pontos
        // acertaria um corpo e erraria o outro.
        Assert.True(Quebrada(Linha(470, corpo: 20)));
        Assert.False(Quebrada(Linha(400, corpo: 20)));
    }

    [Fact]
    public void MedidaDegenerada_CaiNaToleranciaAbsoluta()
    {
        // Sem largura util nao ha fracao. O caminho de excecao e a tolerancia
        // absoluta antiga: folga de ate um corpo.
        var linha = Linha(95);

        Assert.True(ParagraphBuilder.WasWrapped(linha, 100, 100, LayoutOptions.Default));
        Assert.False(ParagraphBuilder.WasWrapped(Linha(80), 100, 100, LayoutOptions.Default));
    }

    [Fact]
    public void Continua_SoComLinhaQuebradaOuPontuacaoDeContinuacao()
    {
        var opcoes = LayoutOptions.Default;

        // Linha cheia: continua.
        Assert.True(ParagraphBuilder.Continues(
            Linha(488.48), Linha(490, corpo: 12), MedidaEsquerda, MedidaDireita, opcoes));

        // Linha curta sem pontuacao: acabou o paragrafo.
        Assert.False(ParagraphBuilder.Continues(
            Linha(345.47), Linha(490, corpo: 12), MedidaEsquerda, MedidaDireita, opcoes));

        // Linha curta com virgula: continua (o autor nao terminou a frase).
        var comVirgula = new LayoutLine
        {
            PageIndex = 0,
            BaselineY = 700,
            Box = ModelBounds.FromEdges(MedidaEsquerda, 690, 345.47, 710),
            Spans = [new LayoutSpan("linha curta,", new LayoutTextStyle(null, 12, false, false, ModelColor.Black))],
            FontSizePt = 12,
        };

        Assert.True(ParagraphBuilder.Continues(
            comVirgula, Linha(490, corpo: 12), MedidaEsquerda, MedidaDireita, opcoes));
    }
}
