using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.Security;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Ai;

public sealed record AltTextSuggestion(
    int PageNumber,
    int FigureIndex,
    string ContextSnippet,
    string SuggestedAltText,
    bool Approved = false);

public sealed record RedactionSuggestion(
    int PageNumber,
    string Category,
    string MatchedText,
    string Reason,
    bool Approved = false);

/// <summary>
/// Sugere textos alternativos para figuras via provedor de IA e aplica apenas os aprovados pelo usuário.
/// </summary>
public static class AltTextSuggestionService
{
    public static async Task<IReadOnlyList<AltTextSuggestion>> SuggestForPdfAsync(
        string pdfPath,
        IAiProvider provider,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!provider.IsEnabled)
            throw new InvalidOperationException("Ative um provedor de IA antes de gerar sugestões de texto alternativo.");

        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var figureRequests = new JsonArray();
        var figureMeta = new List<(int Page, int FigureIndex, string Context)>();

        using (var doc = PdfDocument.Open(full, PdfReadOptions.Create()))
        {
            for (int p = 1; p <= doc.NumberOfPages; p++)
            {
                ct.ThrowIfCancellationRequested();
                var page = doc.GetPage(p);
                var images = page.GetImages().ToArray();
                if (images.Length == 0) continue;

                var pageText = string.Join(" ", page.GetWords().Select(w => w.Text));
                var snippet = pageText.Length > 140 ? pageText[..140].Trim() : pageText.Trim();

                for (int i = 0; i < images.Length; i++)
                {
                    var img = images[i];
                    figureRequests.Add(new JsonObject
                    {
                        ["page"] = p,
                        ["figureIndex"] = i + 1,
                        ["width"] = img.WidthInSamples,
                        ["height"] = img.HeightInSamples,
                        ["context"] = snippet
                    });
                    figureMeta.Add((p, i + 1, snippet));
                }
            }
        }

        if (figureRequests.Count == 0)
            return [];

        var reply = await provider.CompleteAsync(
            new AiCompletionRequest(
                "alt-text",
                "Responda apenas JSON array: [{\"page\":1,\"figureIndex\":1,\"altText\":\"...\"}].",
                figureRequests.ToJsonString()),
            ct).ConfigureAwait(false);

        var parsed = ParseJsonArrayLenient(reply.Content);
        var results = new List<AltTextSuggestion>();
        for (int i = 0; i < figureMeta.Count; i++)
        {
            var meta = figureMeta[i];
            var match = parsed.FirstOrDefault(n =>
                ((int?)n?["page"] ?? -1) == meta.Page &&
                ((int?)n?["figureIndex"] ?? -1) == meta.FigureIndex);
            var suggested = ((string?)match?["altText"])?.Trim();
            if (string.IsNullOrWhiteSpace(suggested))
                suggested = $"Imagem {meta.FigureIndex} da página {meta.Page}";

            results.Add(new AltTextSuggestion(meta.Page, meta.FigureIndex, meta.Context, suggested, Approved: false));
        }

        return results;
    }

    public static async Task ApplyApprovedAltTextsAsync(
        string sourcePdf,
        string destinationPdf,
        IReadOnlyList<AltTextSuggestion> suggestions,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        var approved = suggestions.Where(s => s.Approved && !string.IsNullOrWhiteSpace(s.SuggestedAltText)).ToArray();
        if (approved.Length == 0)
            throw new InvalidOperationException("Aprove pelo menos uma sugestão de texto alternativo antes de aplicar.");

        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um caminho de saída diferente do PDF original.");

        var destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

        using var session = new TaggedPdfSession(fullSource);
        try { await session.AutoTagAsync(ct).ConfigureAwait(false); }
        catch (InvalidDataException ex) when (ex.Message.Contains("já tem uma árvore de tags", StringComparison.OrdinalIgnoreCase)) { }

        var tags = await session.ReadAsync(ct).ConfigureAwait(false);
        var figures = tags.Where(t => string.Equals(t.Type, "Figure", StringComparison.OrdinalIgnoreCase)).ToList();

        if (figures.Count > 0)
        {
            var edits = new List<(TaggedPdfSession.Tag Tag, string Property, string Value)>();
            for (int i = 0; i < approved.Length && i < figures.Count; i++)
                edits.Add((figures[i], "alt", approved[i].SuggestedAltText.Trim()));

            if (edits.Count > 0)
            {
                await session.SetPropertiesAsync(edits, ct).ConfigureAwait(false);
                await session.SaveCopyAsync(fullDest, ct).ConfigureAwait(false);
                return;
            }
        }

        // Fallback para PDFs sem /Figure reconhecida pelo autotag: grava /StructTreeRoot com elementos /Figure /Alt válidos
        var intermediate = Path.Combine(Path.GetDirectoryName(fullDest)!, $".pdfstudio-alt-{Guid.NewGuid():N}.pdf");
        try
        {
            await session.SaveCopyAsync(intermediate, ct).ConfigureAwait(false);
            WriteFigureAltElementsIncremental(intermediate, fullDest, approved);
        }
        finally
        {
            if (File.Exists(intermediate)) File.Delete(intermediate);
        }
    }

    private static void WriteFigureAltElementsIncremental(
        string sourcePdf,
        string destinationPdf,
        IReadOnlyList<AltTextSuggestion> approved)
    {
        var bytes = File.ReadAllBytes(sourcePdf);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(bytes);
        int rootObjNum = reader.RootObjectNumber();
        var catalogDict = reader.DictionaryOf(rootObjNum)
            ?? throw new InvalidDataException("Catálogo PDF ausente.");
        int nextObjNum = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(bytes), reader.HighestIndexedObject)) + 1;

        int structTreeObj = nextObjNum++;
        var elemNums = new List<int>(approved.Count);
        var objects = new List<(int ObjNum, byte[] BodyBytes)>();

        foreach (var item in approved)
        {
            int elemObj = nextObjNum++;
            elemNums.Add(elemObj);
            var escapedAlt = item.SuggestedAltText.Trim()
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("(", "\\(", StringComparison.Ordinal)
                .Replace(")", "\\)", StringComparison.Ordinal);
            var elemDict = $"<< /Type /StructElem /S /Figure /P {structTreeObj} 0 R /Alt ({escapedAlt}) >>";
            objects.Add((elemObj, Encoding.Latin1.GetBytes($"{elemObj} 0 obj\n{elemDict}\nendobj\n")));
        }

        var kids = string.Join(" ", elemNums.Select(n => $"{n} 0 R"));
        var treeDict = $"<< /Type /StructTreeRoot /K [{kids}] >>";
        objects.Add((structTreeObj, Encoding.Latin1.GetBytes($"{structTreeObj} 0 obj\n{treeDict}\nendobj\n")));

        var updatedCatalog = PdfAEngine.SetEntry(catalogDict, "StructTreeRoot", $"{structTreeObj} 0 R");
        updatedCatalog = PdfAEngine.SetEntry(updatedCatalog, "MarkInfo", "<< /Marked true >>");
        objects.Add((rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n")));

        PdfAEngine.AppendIncrementalObjects(bytes, destinationPdf, objects, nextObjNum - 1, rootObjNum, reader);
    }

    internal static JsonArray ParseJsonArrayLenient(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return [];
        var trimmed = content.Trim();
        int start = trimmed.IndexOf('[');
        int end = trimmed.LastIndexOf(']');
        if (start >= 0 && end > start)
            trimmed = trimmed[start..(end + 1)];

        try
        {
            return JsonNode.Parse(trimmed)?.AsArray() ?? [];
        }
        catch
        {
            return [];
        }
    }
}

/// <summary>
/// Sugere trechos sensíveis para tarja via provedor de IA e aplica tarjas irreversíveis apenas aos itens aprovados.
/// </summary>
public static class RedactionAiSuggestionService
{
    public static async Task<IReadOnlyList<RedactionSuggestion>> SuggestForPdfAsync(
        string pdfPath,
        IAiProvider provider,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!provider.IsEnabled)
            throw new InvalidOperationException("Ative um provedor de IA antes de buscar sugestões de tarja.");

        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var pagePayloads = new JsonArray();
        var pageTexts = new Dictionary<int, string>();

        using (var doc = PdfDocument.Open(full, PdfReadOptions.Create()))
        {
            for (int p = 1; p <= doc.NumberOfPages; p++)
            {
                ct.ThrowIfCancellationRequested();
                var page = doc.GetPage(p);
                var text = string.Join(" ", page.GetWords().Select(w => w.Text));
                if (string.IsNullOrWhiteSpace(text)) text = page.Text ?? "";
                pageTexts[p] = text;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    pagePayloads.Add(new JsonObject
                    {
                        ["page"] = p,
                        ["text"] = text
                    });
                }
            }
        }

        if (pagePayloads.Count == 0)
            return [];

        var reply = await provider.CompleteAsync(
            new AiCompletionRequest(
                "redact-suggest",
                "Identifique dados sensíveis e responda apenas JSON array: [{\"page\":1,\"category\":\"CPF\",\"text\":\"...\",\"reason\":\"...\"}].",
                pagePayloads.ToJsonString()),
            ct).ConfigureAwait(false);

        var array = AltTextSuggestionService.ParseJsonArrayLenient(reply.Content);
        var suggestions = new List<RedactionSuggestion>();
        var seen = new HashSet<(int Page, string Text)>();

        foreach (var node in array)
        {
            int page = (int?)node?["page"] ?? 1;
            var category = ((string?)node?["category"])?.Trim() ?? "Dado sensível";
            var text = ((string?)node?["text"])?.Trim() ?? "";
            var reason = ((string?)node?["reason"])?.Trim() ?? "Sugestão do provedor de IA";

            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!pageTexts.TryGetValue(page, out var hay) || !hay.Contains(text, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!seen.Add((page, text))) continue;

            suggestions.Add(new RedactionSuggestion(page, category, text, reason, Approved: false));
        }

        return suggestions;
    }

    public static async Task ApplyApprovedRedactionsAsync(
        string sourcePdf,
        string destinationPdf,
        IReadOnlyList<RedactionSuggestion> suggestions,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        var terms = suggestions
            .Where(s => s.Approved && !string.IsNullOrWhiteSpace(s.MatchedText))
            .Select(s => s.MatchedText.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (terms.Length == 0)
            throw new InvalidOperationException("Aprove pelo menos uma sugestão antes de aplicar as tarjas.");

        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um caminho de saída diferente do PDF original.");

        var wordsJson = new JsonArray();
        foreach (var term in terms) wordsJson.Add(term);

        var commands = new JsonArray
        {
            new JsonObject
            {
                ["tool"] = "redact_mark",
                ["args"] = new JsonObject
                {
                    ["doc"] = 1,
                    ["words"] = wordsJson,
                    ["whole_words"] = false
                }
            },
            new JsonObject
            {
                ["tool"] = "redact_apply",
                ["args"] = new JsonObject { ["doc"] = 1 }
            }
        };

        var destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
        await PdfCraftCommands.OnDocumentAsync(fullSource, commands, fullDest, ct).ConfigureAwait(false);
    }
}
