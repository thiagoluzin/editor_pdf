using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using Xunit;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S13 — reflow (nível 2): quebra de linha, classe de escrita, redução de
/// fonte com piso e recusa por colisão.
/// </summary>
/// <remarks>
/// <b>Medidor sintético de propósito.</b> O Skia depende da fonte instalada no
/// host; usar a fonte real aqui faria o número de linhas variar de máquina para
/// máquina e o teste deixaria de ser uma régua. Aqui 1 caractere = 0,5 em
/// (500/1000), então com corpo 10 a largura é exatamente 5 pt por caractere —
/// e cada esperado abaixo é aritmético, não empírico.
/// </remarks>
public class LayoutEngineTests
{
    /// <summary>
    /// Meio em por caractere. <see cref="IGlyphMeasurer.MeasureEm"/> devolve
    /// <b>fraque</b> do em (1.0 = um em), nao milesimos — devolver 500 aqui
    /// faria cada linha parecer 1000x mais larga.
    /// </summary>
    private const double EmPerChar = 0.5;
    private const double FontSize = 10;
    private const double PtPerChar = EmPerChar * FontSize; // 5 pt

    private sealed class CharMeasurer : IGlyphMeasurer
    {
        public double MeasureEm(string text) => text.Length * EmPerChar;
    }

    private static TextObject Obj(
        double boxWidth,
        double boxHeight = 20,
        string sourceStreamId = "p0/c0",
        double lineSpacing = 0)
    {
        // Matriz [fs 0 0 fs x y]: avanço horizontal, sem rotação nem escala.
        // A origem da baseline fica 2 pt acima da base da caixa.
        return new TextObject
        {
            Id = "p0/t0",
            PageIndex = 0,
            BoundingBox = new ModelBounds(0, 0, boxWidth, boxHeight),
            TransformMatrix = ModelMatrix.FromValues(FontSize, 0, 0, FontSize, 0, 2),
            SourceStreamId = sourceStreamId,
            LineSpacing = lineSpacing,
            OriginalText = "x",
            CurrentText = "x",
            Confidence = 1.0,
            EditCapability = EditCapability.Native,
            Encoding = "WinAnsiEncoding",
        };
    }

    private static string Words(int count) =>
        string.Join(" ", Enumerable.Repeat("aaaa", count));

    // ------------------------------------------------------------- quebra --

    [Fact]
    public void Quebra_DezPalavrasEmCaixaDe200pt_DuasLinhas()
    {
        // 8 palavras por linha: 8*20 (glifos) + 7*5 (espaços) = 195 <= 200.
        // A nona palavra daria 220 > 200. 10 palavras => 2 linhas.
        var result = LayoutEngine.Reflow(Obj(200), Words(10), null, new CharMeasurer());

        Assert.True(result.CanApply, result.Reason);
        var layout = Assert.IsType<ReflowLayout>(result.Layout);
        Assert.Equal(2, layout.Lines.Count);
        Assert.All(layout.Lines, l => Assert.True(l.WidthPt <= 200, $"linha com {l.WidthPt} pt"));
    }

    [Fact]
    public void UmaLinha_QueCabe_NaoQuebra()
    {
        var result = LayoutEngine.Reflow(Obj(200), Words(4), null, new CharMeasurer());

        Assert.True(result.CanApply, result.Reason);
        Assert.Single(result.Layout!.Lines);
        Assert.Equal(1.0, result.Layout.FontScale);
    }

    // ---------------------------------------------------- classe de escrita --

    [Fact]
    public void Cjk_QuebraPorCaractere_NaoPorEspaco()
    {
        // 5 caracteres CJK, caixa de 12 pt => 2 por linha (10 pt), 3 não cabem.
        // Se o reflow tratasse CJK como latim, os 5 seriam uma "palavra" só
        // de 25 pt, não caberia em 12 pt e o caso seria recusado.
        var result = LayoutEngine.Reflow(Obj(12), "中文字测试", null, new CharMeasurer());

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(3, result.Layout!.Lines.Count);
    }

    [Fact]
    public void Rtl_ERecusado_ComMensagem()
    {
        var result = LayoutEngine.Reflow(Obj(200), "שלום עולם", null, new CharMeasurer());

        Assert.False(result.CanApply);
        Assert.Contains("RTL", result.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.Layout);
    }

    // ------------------------------------------------------- redução de fonte --

    [Fact]
    public void PalavraQueNaoCabe_ReduzAteOSuficiente()
    {
        // 45 caracteres = 225 pt. A 90% dá 202,5 (não cabe); a 85% dá 191,25.
        var word = new string('a', 45);
        var result = LayoutEngine.Reflow(Obj(200), word, null, new CharMeasurer());

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(0.85, result.Layout!.FontScale, 6);
    }

    [Fact]
    public void PalavraQueNaoCabeNemNoPiso_Recusa()
    {
        // 60 caracteres = 300 pt; a 80% (piso) ainda dá 240 pt > 200.
        // A especificação manda parar e recusar, não encolher indefinidamente.
        var word = new string('a', 60);
        var result = LayoutEngine.Reflow(Obj(200), word, null, new CharMeasurer());

        Assert.False(result.CanApply);
        Assert.Contains("80", result.Reason);
        Assert.Null(result.Layout);
    }

    // ------------------------------------------------------------- colisão --

    [Fact]
    public void BlocoQueInvadeVizinho_Recusa()
    {
        // 24 palavras => 3 linhas. O bloco desce 2 * 12 pt = 24 pt abaixo da
        // baseline, invadindo a faixa do vizinho. Mesmo a 80% ainda invade.
        var obstacles = new[] { new ModelBounds(0, -30, 200, 20) };
        var result = LayoutEngine.Reflow(Obj(200), Words(24), obstacles, new CharMeasurer());

        Assert.False(result.CanApply);
        Assert.Contains("invadir", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BlocoQueNaoInvadeVizinho_Aplica()
    {
        // Mesma configuração, mas o vizinho está longe: tem de aplicar.
        var obstacles = new[] { new ModelBounds(0, 200, 200, 20) };
        var result = LayoutEngine.Reflow(Obj(200), Words(24), obstacles, new CharMeasurer());

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(3, result.Layout!.Lines.Count);
    }

    // ------------------------------------------------------------- XObject --

    [Fact]
    public void TextoDentroDeFormXObject_RecusaComNome()
    {
        var result = LayoutEngine.Reflow(Obj(200, sourceStreamId: "p0/c0/Fm1"), Words(2), null, new CharMeasurer());

        Assert.False(result.CanApply);
        Assert.Contains("Fm1", result.Reason);
        Assert.Contains("XObject", result.Reason);
    }

    // ------------------------------------------------------------ entrelinha --

    [Fact]
    public void EntrelinhaDeclarada_TL_EUsada()
    {
        // TL = 20 explícito. Sem TL seria 1,2 * 10 = 12.
        var result = LayoutEngine.Reflow(Obj(200, lineSpacing: 20), Words(10), null, new CharMeasurer());

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(20, result.Layout!.LineStepPt, 6);
    }

    [Fact]
    public void SemEntrelinhaDeclarada_UsaFatorPadrao()
    {
        var result = LayoutEngine.Reflow(Obj(200), Words(10), null, new CharMeasurer());

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(FontSize * LayoutEngine.DefaultLineHeightFactor, result.Layout!.LineStepPt, 6);
    }

    // ------------------------------------------------------ largura medida --

    [Fact]
    public void LarguraDaLinha_NaoEhFontSizeVezesN()
    {
        // Prova da armadilha 1: contar "fontSize * n" daria 4 * 10 = 40 pt para
        // "aaaa", mas o avanço medido é 4 * 5 = 20 pt por causa do em por glifo.
        var result = LayoutEngine.Reflow(Obj(200), "aaaa", null, new CharMeasurer());

        Assert.True(result.CanApply, result.Reason);
        Assert.Equal(4 * PtPerChar, result.Layout!.Lines[0].WidthPt, 6);
        Assert.NotEqual(4 * FontSize, result.Layout.Lines[0].WidthPt);
    }
}
