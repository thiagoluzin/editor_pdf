using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Uma linha do bloco novo, ja posicionada dentro da caixa.
/// </summary>
/// <param name="Text">Conteudo da linha, sem a quebra.</param>
/// <param name="WidthPt">Largura natural medida, em pontos (sem <c>Tw</c>).</param>
/// <param name="XOffsetPt">Deslocamento dentro da caixa, vindo do alinhamento.</param>
/// <param name="WordSpacingPt">
/// <c>Tw</c> a emitir para esta linha, em pontos. Zero em tudo que nao seja
/// linha justificada.
/// </param>
/// <param name="IsLastOfParagraph">Ultima linha do paragrafo — a que <b>nao</b> se justifica.</param>
public sealed record InsertionLineLayout(
    string Text,
    double WidthPt,
    double XOffsetPt,
    double WordSpacingPt,
    bool IsLastOfParagraph);

/// <summary>
/// Resultado do layout de um bloco novo.
/// </summary>
/// <param name="CanApply">Verdadeiro quando ha layout valido.</param>
/// <param name="Reason">Motivo legivel da recusa; nulo quando aplicavel.</param>
/// <param name="Lines">Linhas na ordem de leitura.</param>
/// <param name="LineStepPt">Distancia entre baselines, em pontos.</param>
/// <param name="JustificationFellBack">
/// O usuario pediu justificado e pelo menos uma linha saiu a esquerda. A
/// interface avisa; prometer justificacao que nao aconteceu seria mentir.
/// </param>
/// <param name="BlockWidthPt">Largura do bloco (a maior linha, ja justificada).</param>
/// <param name="BlockHeightPt">Altura do bloco, do topo da primeira linha a base da ultima.</param>
public sealed record InsertionLayoutResult(
    bool CanApply,
    string? Reason,
    IReadOnlyList<InsertionLineLayout> Lines,
    double LineStepPt,
    bool JustificationFellBack,
    double BlockWidthPt,
    double BlockHeightPt)
{
    internal static InsertionLayoutResult Refuse(string reason) =>
        new(false, reason, [], 0, false, 0, 0);
}

/// <summary>
/// Quebra e posiciona o texto de um bloco <b>novo</b> dentro da caixa que o
/// usuario desenhou (S11b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Puro e sem Skia.</b> Recebe um <see cref="IGlyphMeasurer"/> — o mesmo
/// contrato do <see cref="LayoutEngine"/> (S13) — para a quebra ser
/// deterministica e testavel sem depender de fonte instalada no host. E o mesmo
/// motivo pelo qual o reflow da S13 nao mede com <c>SKTypeface</c> direto.
/// </para>
/// <para>
/// <b>A largura nao e <c>corpo x n</c>.</b> Cada linha e medida com a fonte
/// escolhida; em fonte proporcional a diferenca passa de 40% num texto comum.
/// </para>
/// <para>
/// <b>Justificado e honesto.</b> Justificar e distribuir a sobra de largura nos
/// espacos, via <c>Tw</c>. Isso <b>so</b> funciona quando a linha tem espaco e
/// quando a sobra por espaco e pequena: numa linha de uma palavra so nao ha o que
/// distribuir, e numa linha curta a distribuicao abre buracos visiveis. Nos dois
/// casos a linha sai <b>a esquerda</b> e o resultado marca
/// <see cref="InsertionLayoutResult.JustificationFellBack"/> — a interface avisa
/// em vez de fingir.
/// </para>
/// <para>
/// <b>Unidade indivisivel maior que a caixa e recusa.</b> Quebrar no meio de uma
/// palavra produziria um texto que o usuario nao escreveu; a resposta util e
/// dizer qual palavra nao cabe e pedir caixa maior ou corpo menor.
/// </para>
/// </remarks>
public static class InsertionLayout
{
    /// <summary>Entrelinha quando o usuario nao declara uma (1,2 em).</summary>
    public const double DefaultLineHeightFactor = 1.2;

    /// <summary>
    /// Sobra maxima por espaco, em fracao do em, para a linha ainda poder ser
    /// justificada. Acima disso os buracos entre palavras ficam maiores que as
    /// proprias palavras e o resultado parece defeito.
    /// </summary>
    public const double MaxJustifyExtraEm = 0.5;

    internal static string? GeometryProblem(TextInsertionRequest request)
    {
        if (!double.IsFinite(request.FontSizePt) || request.FontSizePt <= 0)
            return "O corpo da fonte tem de ser um número finito maior que zero.";
        if (!double.IsFinite(request.LineSpacingPt))
            return "Informe uma entrelinha em pontos, ou zero para usar a entrelinha automática.";
        if (!double.IsFinite(request.BoxWidthPt) || !double.IsFinite(request.BaselineX) || !double.IsFinite(request.BaselineY))
            return "A posição e a largura da caixa precisam ser números finitos.";
        if (request.BoxWidthPt <= 0)
            return "a caixa tem largura zero: arraste uma caixa com largura para inserir texto.";
        return null;
    }

    public static InsertionLayoutResult Layout(TextInsertionRequest request, IGlyphMeasurer measurer)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(measurer);

        var text = request.Text ?? string.Empty;
        if (text.Length == 0)
        {
            return InsertionLayoutResult.Refuse("texto vazio: nao ha o que inserir.");
        }

        if (GeometryProblem(request) is { } problem)
            return InsertionLayoutResult.Refuse(problem);

        var step = request.LineSpacingPt > 0
            ? request.LineSpacingPt
            : request.FontSizePt * DefaultLineHeightFactor;

        var lines = new List<InsertionLineLayout>();
        var fellBack = false;

        foreach (var paragraph in SplitParagraphs(text))
        {
            var wrapped = WrapParagraph(paragraph, request, measurer);
            if (wrapped is null)
            {
                return InsertionLayoutResult.Refuse(
                    $"a palavra mais larga de \"{Shorten(paragraph)}\" nao cabe em " +
                    $"{request.BoxWidthPt:0.##} pt: aumente a caixa ou reduza o corpo.");
            }

            for (var i = 0; i < wrapped.Count; i++)
            {
                var line = wrapped[i];
                var isLast = i == wrapped.Count - 1;
                lines.Add(Place(line, request, measurer, isLast, ref fellBack));
            }
        }

        if (lines.Count == 0)
        {
            return InsertionLayoutResult.Refuse("texto sem conteudo depois da quebra de linhas.");
        }

        var blockWidth = lines.Max(l => l.WidthPt + (l.WordSpacingPt * Spaces(l.Text)));
        var blockHeight = ((lines.Count - 1) * step) + request.FontSizePt;

        return new InsertionLayoutResult(
            true, null, lines, step, fellBack, blockWidth, blockHeight);
    }

    /// <summary>
    /// Posiciona uma linha: alinhamento horizontal e <c>Tw</c> quando justificada.
    /// </summary>
    private static InsertionLineLayout Place(
        string line,
        TextInsertionRequest request,
        IGlyphMeasurer measurer,
        bool isLastOfParagraph,
        ref bool fellBack)
    {
        var width = MeasureLine(line, request.FontSizePt, measurer);

        if (request.Alignment != TextAlignment.Justified || isLastOfParagraph)
        {
            return new InsertionLineLayout(
                line, width, Offset(width, request), 0, isLastOfParagraph);
        }

        var spaces = Spaces(line);
        if (spaces == 0)
        {
            // Uma palavra so nao tem onde distribuir a sobra.
            fellBack = true;
            return new InsertionLineLayout(line, width, 0, 0, isLastOfParagraph);
        }

        var extra = (request.BoxWidthPt - width) / spaces;
        if (extra <= 0 || extra > (request.FontSizePt * MaxJustifyExtraEm))
        {
            fellBack = true;
            return new InsertionLineLayout(line, width, 0, 0, isLastOfParagraph);
        }

        return new InsertionLineLayout(line, width, 0, extra, isLastOfParagraph);
    }

    private static double Offset(double width, TextInsertionRequest request) =>
        request.Alignment switch
        {
            TextAlignment.Center => Math.Max(0, (request.BoxWidthPt - width) / 2),
            TextAlignment.Right => Math.Max(0, request.BoxWidthPt - width),
            _ => 0,
        };

    /// <summary>
    /// Quebra um paragrafo em linhas que caibam na caixa. Devolve <c>null</c>
    /// quando uma unidade indivisivel nao cabe nem sozinha.
    /// </summary>
    private static List<string>? WrapParagraph(
        string paragraph, TextInsertionRequest request, IGlyphMeasurer measurer)
    {
        var perCharacter = LayoutEngine.ContainsCjk(paragraph);
        var units = LayoutEngine.WrapUnits(paragraph, perCharacter);
        if (units.Count == 0)
        {
            // Paragrafo vazio: uma linha vazia, que preserva o espaco em branco
            // que o usuario digitou.
            return [string.Empty];
        }

        var lines = new List<string>();
        string? current = null;

        foreach (var unit in units)
        {
            var joined = current is null
                ? unit
                : perCharacter ? current + unit : current + " " + unit;

            if (current is null)
            {
                if (MeasureLine(joined, request.FontSizePt, measurer) > request.BoxWidthPt)
                {
                    return null;
                }

                current = joined;
                continue;
            }

            if (MeasureLine(joined, request.FontSizePt, measurer) <= request.BoxWidthPt)
            {
                current = joined;
                continue;
            }

            lines.Add(current);
            current = unit;

            if (MeasureLine(unit, request.FontSizePt, measurer) > request.BoxWidthPt)
            {
                return null;
            }
        }

        if (current is not null)
        {
            lines.Add(current);
        }

        return lines;
    }

    private static List<string> SplitParagraphs(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .ToList();

    /// <summary>Largura de uma linha com o medidor informado.</summary>
    internal static double MeasureLine(string line, double fontSizePt, IGlyphMeasurer measurer) =>
        measurer.MeasureEm(line) * fontSizePt;

    private static int Spaces(string line) => line.Count(c => c == ' ');

    private static string Shorten(string text) =>
        text.Length <= 24 ? text : text[..24] + "\u2026";
}
