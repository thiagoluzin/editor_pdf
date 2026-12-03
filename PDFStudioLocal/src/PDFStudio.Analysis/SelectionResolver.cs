using System.Text;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Analysis;

/// <summary>Posicao de uma palavra no documento.</summary>
public readonly record struct TextAnchor(int Page, int Word)
{
    /// <summary>Ordem de leitura: pagina antes, palavra depois.</summary>
    public static bool operator <(TextAnchor left, TextAnchor right) =>
        left.Page != right.Page ? left.Page < right.Page : left.Word < right.Word;

    /// <summary>Inverso de <see cref="op_LessThan"/>.</summary>
    public static bool operator >(TextAnchor left, TextAnchor right) =>
        left.Page != right.Page ? left.Page > right.Page : left.Word > right.Word;
}

/// <summary>Um retangulo de destaque em uma pagina, no espaco do controle.</summary>
/// <param name="Page">Indice zero-based da pagina.</param>
/// <param name="Rect">Retangulo em DIPs relativos ao canto da pagina.</param>
public readonly record struct PageHighlight(int Page, PdfRect Rect, PdfRect SourceBounds = default, WordSlice? Slice = null);

/// <summary>Resultado de uma selecao: os retangulos e o texto escolhido.</summary>
public sealed class SelectionResult
{
    public SelectionResult(IReadOnlyList<PageHighlight> highlights, string text, bool isCharacterSelection = false)
    {
        Highlights = highlights;
        Text = text;
        IsCharacterSelection = isCharacterSelection;
    }

    public IReadOnlyList<PageHighlight> Highlights { get; }

    public string Text { get; }

    public bool IsCharacterSelection { get; }

    public bool IsEmpty => Highlights.Count == 0 && Text.Length == 0;
}

/// <summary>
/// Transforma um intervalo (palavra inicial, palavra final) nos retangulos e
/// no texto correspondentes.
/// </summary>
/// <remarks>
/// <para>
/// Aqui nao ha WPF nem PDFium: entra um provedor de texto, uma geometria por
/// pagina e duas ancoras. Isso mantem a regra testavel — e a regra de selecao
/// (ordem de leitura, quebra de linha) e exatamente o que costuma errar.
/// </para>
/// <para>
/// A selecao e <b>por palavra</b>, nao por caractere: e o que o destaque em
/// PDFs reais faz e evita inventar subdivisao de glifos. O texto sai com
/// quebras de linha quando a linha de base muda, que e o que o usuario espera
/// ao colar.
/// </para>
/// </remarks>
public static class SelectionResolver
{
    public sealed record DocumentSelection(string Text, IReadOnlyList<PdfRect[]> PageBounds);

    public static DocumentSelection ReadDocument(string path, CancellationToken token)
    {
        using var extractor = new PdfPigTextExtractor(path);
        var pages = new PdfRect[extractor.PageCount][];
        var text = new StringBuilder();
        for (int index = 0; index < pages.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var page = extractor.Extract(index, out var geometry);
            var bounds = pages[index] = new PdfRect[page.Words.Count];
            if (bounds.Length == 0) continue;
            if (text.Length > 0) text.AppendLine();
            AppendWords(text, page.Words);
            for (int w = 0; w < bounds.Length; w++)
                bounds[w] = geometry.ToPixels(page.Words[w].Bounds);
        }
        return new(text.ToString(), pages);
    }

    public static SelectionResult ResolveColumn(PageText page, PageGeometry geometry, PdfRect bounds)
    {
        var highlights = new List<PageHighlight>();
        var text = new StringBuilder();
        var selected = page.Words.Where(word => !bounds.Intersect(word.Bounds).IsEmpty).ToArray();
        foreach (var word in selected)
            highlights.Add(new PageHighlight(page.PageIndex, geometry.ToPixels(word.Bounds), word.Bounds));
        AppendWords(text, selected);
        return new SelectionResult(highlights, text.ToString());
    }

    /// <summary>
    /// Resolve o intervalo entre duas ancoras (em qualquer ordem).
    /// </summary>
    /// <param name="provider">Fonte do texto por pagina.</param>
    /// <param name="geometry">Geometria da pagina (traz zoom e rotacao).</param>
    public static SelectionResult Resolve(
        IPageTextProvider provider,
        Func<int, PageGeometry> geometry,
        TextAnchor a,
        TextAnchor b)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(geometry);

        var start = a > b ? b : a;
        var end = a > b ? a : b;

        var highlights = new List<PageHighlight>();
        var text = new StringBuilder();

        for (var page = start.Page; page <= end.Page; page++)
        {
            var pageText = provider.GetPageText(page);
            if (pageText.Words.Count == 0)
            {
                continue;
            }

            var g = geometry(page);
            var from = page == start.Page ? Math.Max(0, start.Word) : 0;
            var to = page == end.Page ? Math.Min(pageText.Words.Count - 1, end.Word) : pageText.Words.Count - 1;

            var selected = pageText.Words.Skip(from).Take(to - from + 1).ToArray();
            foreach (var word in selected)
                highlights.Add(new PageHighlight(page, g.ToPixels(word.Bounds), word.Bounds));
            if (text.Length > 0 && selected.Length > 0) text.AppendLine();
            AppendWords(text, selected);
        }

        return new SelectionResult(highlights, text.ToString());
    }

    /// <summary>
    /// Palavra mais proxima de um ponto, em coordenadas do controle (DIPs).
    /// </summary>
    /// <remarks>
    /// Primeiro tenta a palavra que contem o ponto; se nenhuma contem (o
    /// usuario clicou no espaco entre linhas), cai na de menor distancia. Sem
    /// essa segunda etapa clicar no meio do espaco em branco nao selecionaria
    /// nada, o que parece bug.
    /// </remarks>
    public static int FindWordAt(PageText pageText, PageGeometry geometry, double xDip, double yDip)
    {
        var point = geometry.ToPoints(xDip, yDip);

        var best = -1;
        var bestDistance = double.MaxValue;

        for (var i = 0; i < pageText.Words.Count; i++)
        {
            var rect = pageText.Words[i].Bounds;
            if (rect.Contains(point.X, point.Y))
            {
                return i;
            }

            var distance = DistanceTo(rect, point);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }

    private static double DistanceTo(PdfRect rect, PdfPoint point)
    {
        var dx = Math.Max(rect.Left - point.X, Math.Max(0, point.X - rect.Right));
        var dy = Math.Max(rect.Top - point.Y, Math.Max(0, point.Y - rect.Bottom));
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    internal static void AppendWords(StringBuilder text, IReadOnlyList<WordBox> selected)
    {
        var words = SelectionReplacement.Apply(selected);
        for (int i = 0; i < words.Count; i++)
        {
            if (i > 0) text.Append(IsNewLine(words[i - 1].Bounds, words[i].Bounds) ? Environment.NewLine : " ");
            text.Append(words[i].Text);
        }
    }

    internal static bool IsNewLine(PdfRect previous, PdfRect current)
    {
        var tolerance = Math.Max(previous.Height, current.Height) * 0.5;

        return Math.Abs(previous.Bottom - current.Bottom) > tolerance;
    }
}
