namespace PDFStudio.Layout;

/// <summary>
/// Decide o que e titulo e em que nivel.
/// </summary>
/// <remarks>
/// <para>
/// <b>O corpo do documento e a referencia, nao um numero fixo.</b> "Titulo e
/// tudo acima de 14 pt" acerta um documento e erra o proximo. O que existe e o
/// corpo do <i>texto</i> da pagina, e titulo e o que se destaca dele.
/// </para>
/// <para>
/// <b>O corpo e medido por volume de caracteres, nao por frequencia.</b> Uma
/// pagina com vinte notas de rodape de 8 pt e um paragrafo de 12 pt tem mais
/// <i>objetos</i> de 8 pt; o corpo dela, porem, e 12 pt. Contar objetos daria o
/// corpo errado e transformaria o texto normal em titulo.
/// </para>
/// <para>
/// <b>Nivel por ordem de tamanho.</b> Nao ha como saber do PDF se um titulo e
/// "Titulo 1" ou "Titulo 2"; o que ha e a hierarquia visual. Os tamanhos
/// distintos acima do corpo, ordenados do maior para o menor, viram nivel 1, 2,
/// 3... — a mesma convencao que o Word usa ao aplicar "Titulo 1"/"Titulo 2".
/// </para>
/// </remarks>
internal static class HeadingDetector
{
    /// <summary>
    /// Corpo do texto da pagina: o tamanho que ocupa mais caracteres.
    /// </summary>
    public static double BodyFontSize(IReadOnlyList<LayoutLine> lines)
    {
        var bySize = lines
            .Where(l => !l.IsBlank)
            .GroupBy(l => Math.Round(l.FontSizePt, 2))
            .Select(g => (Size: g.Key, Characters: g.Sum(l => l.Text.Length)))
            .OrderByDescending(g => g.Characters)
            .ThenByDescending(g => g.Size)
            .ToList();

        return bySize.Count == 0 ? 12 : bySize[0].Size;
    }

    /// <summary>O tamanho da linha e grande o bastante para ser titulo?</summary>
    public static bool IsHeading(LayoutLine line, double body, LayoutOptions options) =>
        !line.IsBlank && line.FontSizePt >= options.HeadingSizeFactor * body;

    /// <summary>
    /// Nivel de cada tamanho de titulo da pagina, do maior para o menor.
    /// </summary>
    /// <remarks>
    /// Uma pagina de um titulo so tem nivel 1. Uma pagina com titulo e secoes
    /// tem nivel 1 para o maior e 2 para o seguinte — mesmo que os dois aparecam
    /// varias vezes.
    /// </remarks>
    public static IReadOnlyDictionary<double, int> Levels(
        IReadOnlyList<LayoutLine> lines,
        double body,
        LayoutOptions options)
    {
        var sizes = lines
            .Where(l => IsHeading(l, body, options))
            .Select(l => Math.Round(l.FontSizePt, 2))
            .Distinct()
            .OrderByDescending(s => s)
            .ToList();

        var levels = new Dictionary<double, int>();
        for (var i = 0; i < sizes.Count; i++)
        {
            levels[sizes[i]] = Math.Min(i + 1, 6);
        }

        return levels;
    }
}
