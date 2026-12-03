using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S11b — quebra, alinhamento e entrelinha do bloco de texto <b>novo</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Medidor sintetico, de proposito.</b> O
/// <see cref="HalfEmMeasurer"/> faz cada caractere valer <b>meio em</b>: a conta
/// fica conferivel de cabeca e a quebra nao depende de nenhuma fonte instalada
/// no host. Se o layout so fosse testavel com Arial presente, o teste passaria a
/// medir a maquina em vez do codigo — e falharia em CI por motivo nenhum.
/// </para>
/// <para>
/// <b>O numero do teste nao vem do codigo.</b> Larguras e caixas sao literais
/// escritos aqui (meio em por caractere, 10 pt de corpo), nao o resultado de
/// chamar o proprio motor: um teste que pergunta ao codigo qual e a resposta
/// concorda com ele sempre.
/// </para>
/// </remarks>
public sealed class InsertionLayoutTests
{
    /// <summary>Cada caractere vale 0,5 em — 5 pt num corpo de 10 pt.</summary>
    private sealed class HalfEmMeasurer : IGlyphMeasurer
    {
        public double MeasureEm(string text) => text.Length * 0.5;
    }

    private static readonly HalfEmMeasurer Measurer = new();

    private static TextInsertionRequest Request(
        string text,
        double boxWidthPt,
        TextAlignment alignment = TextAlignment.Left,
        double fontSizePt = 10,
        double lineSpacingPt = 0) =>
        new(
            PageIndex: 0,
            BaselineX: 100,
            BaselineY: 700,
            BoxWidthPt: boxWidthPt,
            Text: text,
            Family: "Arial",
            FontSizePt: fontSizePt,
            FillColor: ModelColor.Black,
            Alignment: alignment,
            LineSpacingPt: lineSpacingPt);

    [Fact]
    public void Quebra_QuandoNaoCabeNaCaixa()
    {
        // "aaaa bbbb" = 9 caracteres = 45 pt; com " cccc" vai a 70 pt > 60.
        var result = InsertionLayout.Layout(Request("aaaa bbbb cccc", boxWidthPt: 60), Measurer);

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("aaaa bbbb", result.Lines[0].Text);
        Assert.Equal("cccc", result.Lines[1].Text);
        Assert.Equal(45, result.Lines[0].WidthPt, 6);
        Assert.Equal(20, result.Lines[1].WidthPt, 6);
    }

    [Fact]
    public void QuebraExplicita_CriaLinhaNovaSemJuntar()
    {
        var result = InsertionLayout.Layout(Request("aa\nbb", boxWidthPt: 200), Measurer);

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("aa", result.Lines[0].Text);
        Assert.Equal("bb", result.Lines[1].Text);
    }

    [Fact]
    public void Entrelinha_DeclaradaUsaOValorPedido()
    {
        var result = InsertionLayout.Layout(
            Request("aa bb cc", boxWidthPt: 200, lineSpacingPt: 25), Measurer);

        Assert.Equal(25, result.LineStepPt, 6);
    }

    [Fact]
    public void Entrelinha_NaoDeclaradaUsa1e2Em()
    {
        var result = InsertionLayout.Layout(Request("aa", boxWidthPt: 200), Measurer);

        Assert.Equal(12, result.LineStepPt, 6);
    }

    [Fact]
    public void Centro_DeslocaMetadeDaSobra()
    {
        // "aa" = 10 pt numa caixa de 100 pt: sobra 90, metade = 45.
        var result = InsertionLayout.Layout(
            Request("aa", boxWidthPt: 100, alignment: TextAlignment.Center), Measurer);

        Assert.Equal(45, result.Lines[0].XOffsetPt, 6);
    }

    [Fact]
    public void Direita_EncostaNaBordaDaCaixa()
    {
        var result = InsertionLayout.Layout(
            Request("aa", boxWidthPt: 100, alignment: TextAlignment.Right), Measurer);

        Assert.Equal(90, result.Lines[0].XOffsetPt, 6);
    }

    [Fact]
    public void Justificado_DistribuiSobraNosEspacosEIgnoraAUltimaLinha()
    {
        // Caixa 75 pt: "aaaa bbbb cccc" (70 pt) + " dddd" (95) nao cabe.
        // Sobra da 1a linha = 5 pt em 2 espacos = 2,5 pt por espaco.
        var result = InsertionLayout.Layout(
            Request("aaaa bbbb cccc dddd", boxWidthPt: 75, alignment: TextAlignment.Justified),
            Measurer);

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(2, result.Lines.Count);

        Assert.Equal(2.5, result.Lines[0].WordSpacingPt, 6);
        Assert.False(result.Lines[0].IsLastOfParagraph);
        Assert.False(result.JustificationFellBack);

        // A ultima linha do paragrafo nunca e justificada — esticar a linha
        // final e o erro classico de quem justifica tudo.
        Assert.Equal(0, result.Lines[1].WordSpacingPt, 6);
        Assert.True(result.Lines[1].IsLastOfParagraph);
    }

    [Fact]
    public void Justificado_LinhaSemEspaco_RecuaParaEsquerdaEAvisa()
    {
        // "aaaaaaaaaa" = 50 pt, sem nenhum espaco: nao ha onde distribuir.
        var result = InsertionLayout.Layout(
            Request("aaaaaaaaaa bbbb", boxWidthPt: 60, alignment: TextAlignment.Justified),
            Measurer);

        Assert.True(result.CanApply, result.Reason);
        Assert.True(result.JustificationFellBack);
        Assert.Equal(0, result.Lines[0].WordSpacingPt, 6);
        Assert.Equal(0, result.Lines[0].XOffsetPt, 6);
    }

    [Fact]
    public void Justificado_SobraGrandeDemais_RecuaParaEsquerdaEAvisa()
    {
        // Caixa 35 pt: "aa bb" (25 pt) cabe, "aa bb cc" (40 pt) nao. Sobra de
        // 10 pt num unico espaco = 10 pt por espaco, acima do teto de meio em
        // (5 pt). Esticar daria um buraco maior que as proprias palavras.
        var result = InsertionLayout.Layout(
            Request("aa bb cc", boxWidthPt: 35, alignment: TextAlignment.Justified), Measurer);

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(2, result.Lines.Count);
        Assert.True(result.JustificationFellBack);
        Assert.Equal(0, result.Lines[0].WordSpacingPt, 6);
    }

    [Fact]
    public void PalavraMaisLargaQueACaixa_RecusaComMotivo()
    {
        var result = InsertionLayout.Layout(Request("aaaaaaaa", boxWidthPt: 30), Measurer);

        Assert.False(result.CanApply);
        Assert.Contains("nao cabe", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void CaixaSemLargura_Recusa()
    {
        var result = InsertionLayout.Layout(Request("aa", boxWidthPt: 0), Measurer);

        Assert.False(result.CanApply);
        Assert.Contains("largura zero", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void TextoVazio_Recusa()
    {
        var result = InsertionLayout.Layout(Request(string.Empty, boxWidthPt: 100), Measurer);

        Assert.False(result.CanApply);
        Assert.Contains("vazio", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void LeadingRepeatedAndTrailingSpacesKeepTheirWidthsWhenTheParagraphFits()
    {
        const string text = "  item    total  ";
        var result = InsertionLayout.Layout(Request(text, boxWidthPt: 200), Measurer);
        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(text, Assert.Single(result.Lines).Text);
    }

    [Fact]
    public void Cjk_QuebraPorCaractereENaoPorEspaco()
    {
        // Chines nao usa espaco entre palavras: quebrar por espaco devolveria
        // uma linha unica maior que a caixa.
        var result = InsertionLayout.Layout(Request("你好世界", boxWidthPt: 12), Measurer);

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("你好", result.Lines[0].Text);
        Assert.Equal("世界", result.Lines[1].Text);
    }

    [Fact]
    public void AlturaDoBloco_ContaTodasAsLinhas()
    {
        var result = InsertionLayout.Layout(Request("aa\nbb\ncc", boxWidthPt: 200), Measurer);

        // 3 linhas, passo 12 pt, corpo 10 pt: 2*12 + 10 = 34.
        Assert.Equal(34, result.BlockHeightPt, 6);
    }
}
