using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.Security;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Pdf;

public sealed record EmbeddedIndexPage(int PageNumber, int WordCount, string Text);

public sealed record EmbeddedSearchIndexPayload(
    int Version,
    string CreatedUtc,
    int PageCount,
    bool IncludeNumbers,
    bool IgnoreShortWords,
    IReadOnlyList<EmbeddedIndexPage> Pages,
    IReadOnlyDictionary<string, int[]> InvertedTerms);

public sealed record EmbeddedIndexHit(int PageNumber, int MatchCount, string Snippet);

/// <summary>
/// Constrói, incorpora, lê, consulta e remove um índice de pesquisa textual embutido no próprio PDF
/// via anexo JSON gerenciado por qpdf.
/// </summary>
public static partial class EmbeddedSearchIndex
{
    public const string AttachmentKey = "__pdfstudio_search_index.json";
    public const string AttachmentFileName = "pdfstudio-search-index.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static EmbeddedSearchIndexPayload BuildFromPdf(
        string pdfPath,
        bool includeNumbers = true,
        bool ignoreShortWords = false,
        CancellationToken ct = default)
    {
        var fullPath = Path.GetFullPath(pdfPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("PDF não encontrado.", fullPath);

        var pages = new List<EmbeddedIndexPage>();
        var terms = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);

        using var doc = PdfDocument.Open(fullPath, PdfReadOptions.Create());
        for (int p = 1; p <= doc.NumberOfPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var page = doc.GetPage(p);
            var words = page.GetWords().Select(w => w.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
            var text = words.Length > 0 ? string.Join(" ", words) : (page.Text ?? "");
            pages.Add(new EmbeddedIndexPage(p, words.Length, text));

            foreach (Match match in TokenRegex().Matches(text))
            {
                var raw = match.Value;
                if (!includeNumbers && raw.All(char.IsDigit))
                    continue;
                if (ignoreShortWords && raw.Length < 3)
                    continue;

                var normalized = raw.ToLowerInvariant();
                if (!terms.TryGetValue(normalized, out var pageSet))
                {
                    pageSet = [];
                    terms[normalized] = pageSet;
                }
                pageSet.Add(p);
            }
        }

        var inverted = terms.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.ToArray(),
            StringComparer.Ordinal);

        return new EmbeddedSearchIndexPayload(
            Version: 1,
            CreatedUtc: DateTimeOffset.UtcNow.ToString("O"),
            PageCount: pages.Count,
            IncludeNumbers: includeNumbers,
            IgnoreShortWords: ignoreShortWords,
            Pages: pages,
            InvertedTerms: inverted);
    }

    public static async Task<EmbeddedSearchIndexPayload> EmbedIntoCopyAsync(
        string sourcePdf,
        string destinationPdf,
        bool includeNumbers = true,
        bool ignoreShortWords = false,
        CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDestination = Path.GetFullPath(destinationPdf);
        if (string.Equals(fullSource, fullDestination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um arquivo de destino diferente da origem.");

        var payload = await Task.Run(() => BuildFromPdf(fullSource, includeNumbers, ignoreShortWords, ct), ct).ConfigureAwait(false);
        var stageDir = Directory.CreateTempSubdirectory("pdfstudio-embidx-");
        try
        {
            var jsonPath = Path.Combine(stageDir.FullName, AttachmentFileName);
            var stagedPdf = Path.Combine(stageDir.FullName, "indexed.pdf");
            await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, ct).ConfigureAwait(false);

            var qpdf = new QpdfTool();
            var result = qpdf.Run(
                [
                    fullSource,
                    "--add-attachment",
                    jsonPath,
                    "--key=" + AttachmentKey,
                    "--filename=" + AttachmentFileName,
                    "--mimetype=application/json",
                    "--description=PDF Studio Embedded Full-Text Search Index",
                    "--replace",
                    "--",
                    stagedPdf
                ],
                ct);

            if (!result.Success)
                throw new IOException(string.IsNullOrWhiteSpace(result.StandardError) ? "Falha ao incorporar índice no PDF." : result.StandardError.Trim());

            var destDir = Path.GetDirectoryName(fullDestination);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(stagedPdf, fullDestination, overwrite: true);
            return payload;
        }
        finally
        {
            try { stageDir.Delete(recursive: true); } catch { }
        }
    }

    public static EmbeddedSearchIndexPayload? TryRead(string pdfPath, CancellationToken ct = default)
    {
        var fullPath = Path.GetFullPath(pdfPath);
        if (!File.Exists(fullPath)) return null;

        var qpdf = new QpdfTool();
        var listing = qpdf.Run(["--json", "--json-key=attachments", fullPath], ct);
        if (!listing.Success || string.IsNullOrWhiteSpace(listing.StandardOutput))
            return null;

        var node = JsonNode.Parse(listing.StandardOutput);
        if (node?["attachments"]?[AttachmentKey] is null)
            return null;

        var show = qpdf.Run(["--show-attachment=" + AttachmentKey, fullPath], ct);
        if (!show.Success || string.IsNullOrWhiteSpace(show.StandardOutput))
            return null;

        return JsonSerializer.Deserialize<EmbeddedSearchIndexPayload>(show.StandardOutput);
    }

    public static Task RemoveFromCopyAsync(
        string sourcePdf,
        string destinationPdf,
        CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDestination = Path.GetFullPath(destinationPdf);
        if (string.Equals(fullSource, fullDestination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um arquivo de destino diferente da origem.");

        return Task.Run(() =>
        {
            var destDir = Path.GetDirectoryName(fullDestination);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

            var qpdf = new QpdfTool();
            var listing = qpdf.Run(["--json", "--json-key=attachments", fullSource], ct);
            var hasIndex = listing.Success &&
                           !string.IsNullOrWhiteSpace(listing.StandardOutput) &&
                           JsonNode.Parse(listing.StandardOutput)?["attachments"]?[AttachmentKey] is not null;

            if (!hasIndex)
            {
                File.Copy(fullSource, fullDestination, overwrite: true);
                return;
            }

            var stagePdf = fullDestination + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var removed = qpdf.Run([fullSource, "--remove-attachment=" + AttachmentKey, stagePdf], ct);
                if (!removed.Success)
                    throw new IOException(string.IsNullOrWhiteSpace(removed.StandardError) ? "Falha ao remover índice incorporado." : removed.StandardError.Trim());
                File.Move(stagePdf, fullDestination, overwrite: true);
            }
            finally
            {
                if (File.Exists(stagePdf)) File.Delete(stagePdf);
            }
        }, ct);
    }

    public static IReadOnlyList<EmbeddedIndexHit> Search(
        EmbeddedSearchIndexPayload index,
        string query,
        bool matchCase = false,
        bool wholeWords = false)
    {
        ArgumentNullException.ThrowIfNull(index);
        if (string.IsNullOrWhiteSpace(query)) return [];

        var trimmed = query.Trim();
        var tokens = TokenRegex().Matches(trimmed).Select(m => m.Value).ToArray();

        IEnumerable<EmbeddedIndexPage> candidates = index.Pages;
        if (tokens.Length > 0 && tokens.All(t => index.InvertedTerms.ContainsKey(t.ToLowerInvariant())))
        {
            HashSet<int>? intersect = null;
            foreach (var token in tokens)
            {
                var pages = index.InvertedTerms[token.ToLowerInvariant()];
                if (intersect is null)
                    intersect = [.. pages];
                else
                    intersect.IntersectWith(pages);
            }
            if (intersect is not null)
                candidates = index.Pages.Where(p => intersect.Contains(p.PageNumber));
        }

        var options = matchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
        var pattern = wholeWords
            ? $@"\b{Regex.Escape(trimmed)}\b"
            : Regex.Escape(trimmed);
        var regex = new Regex(pattern, options);

        var hits = new List<EmbeddedIndexHit>();
        foreach (var page in candidates)
        {
            var matches = regex.Matches(page.Text);
            if (matches.Count == 0) continue;

            var first = matches[0];
            int start = Math.Max(0, first.Index - 28);
            int len = Math.Min(page.Text.Length - start, first.Length + 64);
            var snippet = page.Text.Substring(start, len).Trim();
            if (start > 0) snippet = "…" + snippet;
            if (start + len < page.Text.Length) snippet += "…";

            hits.Add(new EmbeddedIndexHit(page.PageNumber, matches.Count, snippet));
        }

        return hits;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex TokenRegex();
}
