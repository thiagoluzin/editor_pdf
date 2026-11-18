using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Automation;

public sealed record DocumentCitation(int OneBasedPageNumber, string Excerpt)
{
    public string DisplayLabel => $"[Pág. {OneBasedPageNumber}] {Excerpt}";
}

public sealed record LocalSummaryResult(
    string SummaryText,
    IReadOnlyList<DocumentCitation> Citations);

/// <summary>
/// Assistente Local 100% Offline (Fase 7): gera resumo extrativo e respostas sobre o PDF com citações clicáveis de página, sem rede/nuvem.
/// </summary>
public static partial class LocalDocumentSummarizer
{
    [GeneratedRegex(@"(?:\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b|\b\d{2}\.?\d{3}\.?\d{3}/?\d{4}-?\d{2}\b)", RegexOptions.Compiled)]
    private static partial Regex CpfCnpjRegex();

    [GeneratedRegex(@"R\$\s*[\d\.]+,\d{2}", RegexOptions.Compiled)]
    private static partial Regex CurrencyBrRegex();

    public static LocalSummaryResult Summarize(IReadOnlyList<PageModel> pages, string? documentTitle = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0)
        {
            return new LocalSummaryResult("Documento vazio (0 páginas).", []);
        }

        var citations = new List<DocumentCitation>();
        var totalWords = 0;
        var cpfCnpjCount = 0;
        var monetaryHits = new List<string>();

        foreach (var page in pages)
        {
            var lines = VisibleLines(page);
            var joined = string.Join(" ", lines);
            totalWords += joined.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

            cpfCnpjCount += CpfCnpjRegex().Matches(joined).Count;
            foreach (Match m in CurrencyBrRegex().Matches(joined))
            {
                if (monetaryHits.Count < 5)
                {
                    monetaryHits.Add(m.Value);
                }
            }

            if (lines.Count > 0)
            {
                var snippet = string.Join(" — ", lines.Take(2));
                if (snippet.Length > 120)
                {
                    snippet = snippet[..117] + "...";
                }
                citations.Add(new DocumentCitation(page.PageIndex + 1, snippet));
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Resumo Local Offline — {documentTitle ?? "Documento PDF"}");
        sb.AppendLine($"• Páginas: {pages.Count} | Palavras extraídas: {totalWords}");
        if (cpfCnpjCount > 0)
        {
            sb.AppendLine($"• Identificadores fiscais (CPF/CNPJ) encontrados: {cpfCnpjCount}");
        }
        if (monetaryHits.Count > 0)
        {
            sb.AppendLine($"• Valores monetários: {string.Join(", ", monetaryHits)}");
        }
        if (citations.Count > 0)
        {
            sb.AppendLine("• Principais pontos por página:");
            foreach (var c in citations.Take(5))
            {
                sb.AppendLine($"  - {c.DisplayLabel}");
            }
        }

        return new LocalSummaryResult(sb.ToString().TrimEnd(), citations);
    }

    public static LocalSummaryResult AnswerQuestion(IReadOnlyList<PageModel> pages, string question)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (string.IsNullOrWhiteSpace(question))
        {
            return Summarize(pages);
        }

        var terms = question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (terms.Length == 0)
        {
            return Summarize(pages);
        }

        var ranked = new List<(int Score, DocumentCitation Citation)>();
        foreach (var page in pages)
        {
            foreach (var line in VisibleLines(page))
            {
                var score = terms.Count(t => line.Contains(t, StringComparison.OrdinalIgnoreCase));
                if (score > 0)
                {
                    var excerpt = line.Length > 140 ? line[..137] + "..." : line;
                    ranked.Add((score, new DocumentCitation(page.PageIndex + 1, excerpt)));
                }
            }
        }

        var top = ranked
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Citation.OneBasedPageNumber)
            .Take(6)
            .Select(x => x.Citation)
            .ToList();

        if (top.Count == 0)
        {
            return new LocalSummaryResult($"Nenhum trecho correspondente encontrado para: '{question.Trim()}'.", []);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Respostas locais encontradas ({top.Count} trecho(s)):");
        foreach (var c in top)
        {
            sb.AppendLine($"• {c.DisplayLabel}");
        }

        return new LocalSummaryResult(sb.ToString().TrimEnd(), top);
    }

    private static List<string> VisibleLines(PageModel page) =>
        page.TextObjects
            .Where(t => !t.IsDeleted && !t.IsInvisible && !string.IsNullOrWhiteSpace(t.CurrentText))
            .Select(t => t.CurrentText.Trim())
            .Concat(page.InsertedTextObjects.Where(t => !string.IsNullOrWhiteSpace(t.CurrentText)).Select(t => t.CurrentText.Trim()))
            .ToList();
}
