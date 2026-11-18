using System.Globalization;
using System.Text;

namespace PDFStudio.Core.Shell;

public enum ShellPrintScope
{
    All,
    CurrentPage,
    CustomRange
}

public static class PrintRangeResolver
{
    /// <summary>
    /// Resolve índices de página 0-based ordenados e sem duplicatas para impressão.
    /// Aceita intervalos como <c>"1-3, 5"</c>.
    /// </summary>
    public static IReadOnlyList<int> ResolveZeroBasedPages(
        int totalPages,
        ShellPrintScope scope,
        int currentPageOneBased,
        string? customRange)
    {
        if (totalPages <= 0)
        {
            return Array.Empty<int>();
        }

        switch (scope)
        {
            case ShellPrintScope.All:
                return Enumerable.Range(0, totalPages).ToArray();

            case ShellPrintScope.CurrentPage:
                return [Math.Clamp(currentPageOneBased - 1, 0, totalPages - 1)];

            case ShellPrintScope.CustomRange:
                if (string.IsNullOrWhiteSpace(customRange))
                {
                    throw new ArgumentException("Informe ao menos uma página ou intervalo (ex.: 1-3, 5).", nameof(customRange));
                }

                var result = new SortedSet<int>();
                var parts = customRange.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length == 0)
                {
                    throw new ArgumentException("Intervalo de páginas vazio.", nameof(customRange));
                }

                foreach (var part in parts)
                {
                    var dash = part.IndexOf('-');
                    if (dash < 0)
                    {
                        if (!int.TryParse(part, out var single) || single < 1 || single > totalPages)
                        {
                            throw new ArgumentException($"Página '{part}' fora do intervalo válido (1..{totalPages}).", nameof(customRange));
                        }

                        result.Add(single - 1);
                    }
                    else
                    {
                        var leftText = part[..dash].Trim();
                        var rightText = part[(dash + 1)..].Trim();
                        if (!int.TryParse(leftText, out var start)
                            || !int.TryParse(rightText, out var end)
                            || start < 1
                            || end > totalPages
                            || start > end)
                        {
                            throw new ArgumentException($"Intervalo '{part}' inválido (1..{totalPages}).", nameof(customRange));
                        }

                        for (var p = start; p <= end; p++)
                        {
                            result.Add(p - 1);
                        }
                    }
                }

                return result.ToArray();

            default:
                throw new ArgumentOutOfRangeException(nameof(scope), scope, "Escopo de impressão desconhecido.");
        }
    }
}

public static class CommandPaletteMatcher
{
    public static bool MatchesAllTokens(string title, string category, string shortcut, string[] normalizedTokens)
    {
        var haystack = $"{Normalize(title)} {Normalize(category)} {Normalize(shortcut)}";
        foreach (var token in normalizedTokens)
        {
            if (!haystack.Contains(token, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static string[] Tokenize(string? query)
    {
        var normalized = Normalize(query);
        if (string.IsNullOrEmpty(normalized))
        {
            return Array.Empty<string>();
        }

        return normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }
}
