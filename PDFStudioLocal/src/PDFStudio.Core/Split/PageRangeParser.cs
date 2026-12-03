using System.Globalization;

namespace PDFStudio.Core.Split;

/// <summary>Um token que o parser recusou.</summary>
/// <param name="TokenIndex">Posição do token na entrada (1-based), como o usuário conta.</param>
/// <param name="Token">O texto do token, como foi digitado.</param>
/// <param name="Message">Motivo legível, com o número da página e o total do documento.</param>
public sealed record PageRangeError(int TokenIndex, string Token, string Message)
{
    public override string ToString() =>
        FormattableString.Invariant($"token {TokenIndex} ('{Token}'): {Message}");
}

/// <summary>
/// Uma faixa contígua de páginas (1-based, inclusive).
/// </summary>
public sealed record PageRange(int From, int To)
{
    public int Count => To - From + 1;

    public IReadOnlyList<int> Pages => Enumerable.Range(From, Count).ToList();

    public override string ToString() =>
        From == To
            ? From.ToString(CultureInfo.InvariantCulture)
            : FormattableString.Invariant($"{From}-{To}");
}

/// <summary>Resultado do parser: faixas aceitas, páginas aceitas e tokens recusados.</summary>
public sealed record PageRangeParseResult(
    IReadOnlyList<PageRange> Ranges,
    IReadOnlyList<int> Pages,
    IReadOnlyList<PageRangeError> Errors)
{
    public bool HasErrors => Errors.Count > 0;

    /// <summary>Faixas normalizadas (a sobreposição já foi resolvida).</summary>
    public string Normalized => string.Join(',', Ranges.Select(r => r.ToString()));
}

/// <summary>
/// Parser de faixas de página: <c>1-10, 15, 32-74</c>.
/// </summary>
/// <remarks>
/// <b>Armadilha nº 1 da S17.</b> Um parser permissivo é pior que um que recusa:
/// aceitar <c>74-32</c> ou <c>501</c> num documento de 500 páginas e gerar um
/// PDF vazio — ou metade de um — é o desfecho que faz o usuário perder
/// trabalho. Cada token é validado e o erro diz <b>onde</b> (a posição) e
/// <b>por quê</b> (o número da página e o total do documento).
/// <para>
/// A sobreposição <c>1-10,5-15</c> <b>não</b> é erro: é normalizada para
/// 1–15 (união ordenada). Inverter a faixa é que é recusado, porque ali a
/// intenção é ambígua e silenciosamente perder páginas é inaceitável.
/// </para>
/// </remarks>
public static class PageRangeParser
{
    /// <summary>Lê as faixas na ordem de montagem, mantendo cada página uma vez.</summary>
    public static PageRangeParseResult ParseInOrder(string spec, int pageCount) => Parse(spec, pageCount, true);

    private static PageRangeParseResult InOrder(List<PageRange> input, List<PageRangeError> errors)
    {
        var seen = new HashSet<int>();
        var ranges = new List<PageRange>();
        var pages = new List<int>();
        foreach (var part in input)
        {
            foreach (int page in Enumerable.Range(part.From, part.Count))
            {
                if (!seen.Add(page)) continue;
                pages.Add(page);
            }
        }
        for (int start = 0; start < pages.Count;)
        {
            int end = start;
            while (end + 1 < pages.Count && pages[end + 1] - pages[end] == 1) end++;
            ranges.Add(new(pages[start], pages[end]));
            start = end + 1;
        }
        return new(ranges, pages, errors);
    }

    /// <summary>
    /// Interpreta a entrada do usuário contra um documento de
    /// <paramref name="pageCount"/> páginas.
    /// </summary>
    public static PageRangeParseResult Parse(string? spec, int pageCount)
        => Parse(spec, pageCount, false);

    private static PageRangeParseResult Parse(string? spec, int pageCount, bool keepOrder)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageCount);

        var errors = new List<PageRangeError>();

        if (string.IsNullOrWhiteSpace(spec))
        {
            errors.Add(new PageRangeError(1, spec ?? string.Empty,
                "informe as páginas (por exemplo: 1-10, 15, 32-74)."));
            return new PageRangeParseResult([], [], errors);
        }

        var rawRanges = new List<PageRange>();
        var tokens = spec.Split(',');

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var position = i + 1;

            if (string.IsNullOrWhiteSpace(token))
            {
                errors.Add(new PageRangeError(position, token, "faixa vazia."));
                continue;
            }

            var text = token.Trim();
            var dash = text.IndexOf('-', StringComparison.Ordinal);

            if (dash < 0)
            {
                if (!TryReadNumber(text, out var single))
                {
                    errors.Add(new PageRangeError(position, text, $"'{text}' não é um número de página."));
                    continue;
                }

                if (Validate(single, pageCount, position, text, errors))
                {
                    rawRanges.Add(new PageRange(single, single));
                }

                continue;
            }

            var left = text[..dash].Trim();
            var right = text[(dash + 1)..].Trim();

            if (!TryReadNumber(left, out var from) || !TryReadNumber(right, out var to))
            {
                errors.Add(new PageRangeError(position, text,
                    $"'{text}' não é uma faixa válida (use INÍCIO-FIM, por exemplo 1-10)."));
                continue;
            }

            if (from > to)
            {
                errors.Add(new PageRangeError(position, text,
                    FormattableString.Invariant(
                        $"faixa invertida ({from}-{to}): a primeira página tem de ser menor ou igual à última.")));
                continue;
            }

            if (!Validate(from, pageCount, position, text, errors) ||
                !Validate(to, pageCount, position, text, errors))
            {
                continue;
            }

            rawRanges.Add(new PageRange(from, to));
        }

        if (keepOrder) return InOrder(rawRanges, errors);
        var ranges = MergeOverlapping(rawRanges);
        var pages = new SortedSet<int>();
        foreach (var range in ranges)
        {
            for (var page = range.From; page <= range.To; page++)
            {
                pages.Add(page);
            }
        }

        return new PageRangeParseResult(ranges, pages.Count == 0 ? [] : pages.ToList(), errors);
    }

    /// <summary>
    /// Une o que se sobrepõe (<c>1-10,5-15</c> → <c>1-15</c>) e mantém separado
    /// o que é só vizinho (<c>1-10,11-20</c> continua duas faixas).
    /// </summary>
    /// <remarks>
    /// Vizinhas não se fundem de propósito: cada faixa vira <b>um</b> arquivo
    /// no split, e juntar duas que o usuário digitou separado mudaria o
    /// resultado sem ele pedir.
    /// </remarks>
    private static List<PageRange> MergeOverlapping(List<PageRange> ranges)
    {
        if (ranges.Count <= 1)
        {
            return ranges;
        }

        var ordered = ranges.OrderBy(r => r.From).ThenBy(r => r.To).ToList();
        var merged = new List<PageRange>(ordered.Count) { ordered[0] };

        foreach (var range in ordered.Skip(1))
        {
            var last = merged[^1];
            if (range.From <= last.To)
            {
                merged[^1] = new PageRange(last.From, Math.Max(last.To, range.To));
                continue;
            }

            merged.Add(range);
        }

        return merged;
    }

    /// <summary>
    /// Número inteiro estrito: sem sinal, sem separador de milhar, sem
    /// cultura. <c>" 12 "</c> serve; <c>"1a"</c>, <c>"1.5"</c> e
    /// <c>"99999999999999999999"</c> não.
    /// </summary>
    private static bool TryReadNumber(string text, out int value)
    {
        value = 0;

        if (text.Length == 0)
        {
            return false;
        }

        // Número grande demais para int também é "página que não existe", mas
        // estouraria o TryParse: lê como long e limita ao teto do int.
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var wide) ||
            wide > int.MaxValue)
        {
            return false;
        }

        value = (int)wide;
        return true;
    }

    private static bool Validate(
        int page, int pageCount, int position, string text, List<PageRangeError> errors)
    {
        if (page < 1)
        {
            errors.Add(new PageRangeError(position, text,
                "página 0 não existe: a numeração começa em 1."));
            return false;
        }

        if (page > pageCount)
        {
            errors.Add(new PageRangeError(position, text,
                FormattableString.Invariant(
                    $"página {page} não existe: o documento tem {pageCount} página(s).")));
            return false;
        }

        return true;
    }
}
