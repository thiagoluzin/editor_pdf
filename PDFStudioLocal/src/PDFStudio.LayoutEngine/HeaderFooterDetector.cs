using System.Text;

namespace PDFStudio.Layout;

/// <summary>
/// Separa cabecalho e rodape do corpo do texto.
/// </summary>
/// <remarks>
/// <para>
/// <b>Posicao sozinha nao decide.</b> Uma linha na faixa superior pode ser
/// cabecalho — ou pode ser o titulo do documento, que tambem fica perto do topo.
/// Medido em <c>real-02-word.pdf</c>: o titulo esta a <c>90 pt</c> do topo de
/// uma pagina de <c>842 pt</c>. O que separa os dois casos e a <b>repeticao</b>:
/// cabecalho aparece em toda pagina, titulo aparece uma vez.
/// </para>
/// <para>
/// <b>A faixa tem piso de uma polegada.</b> Dez por cento de uma pagina A4 da
/// <c>84 pt</c>, e o titulo do Word ficaria a 6 pt de entrar na faixa. Com o
/// piso de <c>72 pt</c> a margem e maior, e um cabecalho de verdade — que vive
/// na area da margem, a <c>36..54 pt</c> do topo — continua dentro.
/// </para>
/// <para>
/// <b>O numero de pagina varia, e mesmo assim e rodape.</b> Comparar texto cru
/// faria "Pagina 1 de 3" e "Pagina 2 de 3" serem coisas diferentes. Os digitos
/// sao normalizados antes da comparacao, e a forma ("Pagina # de #") e o que
/// precisa repetir.
/// </para>
/// </remarks>
internal static class HeaderFooterDetector
{
    /// <summary>Classifica os blocos de todas as paginas e os move para fora das colunas.</summary>
    public static void Classify(IReadOnlyList<LayoutEngine.PageDraft> pages, LayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(options);

        if (pages.Count < options.HeaderMinPages)
        {
            return;
        }

        var headers = new Dictionary<string, int>(StringComparer.Ordinal);
        var footers = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var page in pages)
        {
            var band = Math.Max(options.HeaderBandFraction * page.HeightPt, options.HeaderBandMinPt);

            foreach (var block in page.Columns.SelectMany(c => c.Blocks))
            {
                if (block.Kind != LayoutBlockKind.Paragraph)
                {
                    continue;
                }

                if (block.Box.Bottom >= page.HeightPt - band)
                {
                    Count(headers, block.Text);
                }
                else if (block.Box.Top <= band)
                {
                    Count(footers, block.Text);
                }
            }
        }

        foreach (var page in pages)
        {
            var band = Math.Max(options.HeaderBandFraction * page.HeightPt, options.HeaderBandMinPt);

            foreach (var column in page.Columns)
            {
                var moved = column.Blocks
                    .Where(b => b.Kind == LayoutBlockKind.Paragraph &&
                                IsRepeated(b, headers, footers, page.HeightPt, band, options))
                    .ToList();

                foreach (var block in moved)
                {
                    column.Blocks.Remove(block);
                    var isHeader = block.Box.Bottom >= page.HeightPt - band;
                    var marked = new LayoutBlock
                    {
                        Kind = isHeader ? LayoutBlockKind.Header : LayoutBlockKind.Footer,
                        PageIndex = block.PageIndex,
                        Box = block.Box,
                        Spans = block.Spans,
                        Confidence = block.Confidence,
                        Alignment = block.Alignment,
                    };

                    if (isHeader)
                    {
                        page.Headers.Add(marked);
                    }
                    else
                    {
                        page.Footers.Add(marked);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Normaliza o texto para comparar repeticoes entre paginas.
    /// </summary>
    /// <remarks>
    /// Digitos viram <c>#</c> e espacos viram um so: "Pagina 1 de 3" e
    /// "Pagina 12 de 3" tem a mesma forma, e "Relatorio  de  2026" casa com
    /// "Relatorio de 2026".
    /// </remarks>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        var inDigits = false;
        var lastWasSpace = false;

        foreach (var c in text.Trim())
        {
            if (char.IsDigit(c))
            {
                if (!inDigits)
                {
                    sb.Append('#');
                    inDigits = true;
                    lastWasSpace = false;
                }

                continue;
            }

            inDigits = false;

            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            sb.Append(char.ToLowerInvariant(c));
            lastWasSpace = false;
        }

        return sb.ToString().Trim();
    }

    private static void Count(Dictionary<string, int> counts, string text)
    {
        var key = Normalize(text);
        if (key.Length == 0)
        {
            return;
        }

        counts[key] = counts.TryGetValue(key, out var current) ? current + 1 : 1;
    }

    private static bool IsRepeated(
        LayoutBlock block,
        Dictionary<string, int> headers,
        Dictionary<string, int> footers,
        double pageHeight,
        double band,
        LayoutOptions options)
    {
        var key = Normalize(block.Text);
        if (key.Length == 0)
        {
            return false;
        }

        if (block.Box.Bottom >= pageHeight - band)
        {
            return headers.TryGetValue(key, out var h) && h >= options.HeaderMinPages;
        }

        if (block.Box.Top <= band)
        {
            return footers.TryGetValue(key, out var f) && f >= options.HeaderMinPages;
        }

        return false;
    }
}
