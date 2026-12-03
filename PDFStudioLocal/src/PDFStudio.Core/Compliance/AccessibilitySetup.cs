using System.Text.Json.Nodes;

namespace PDFStudio.Core.Compliance;

public static class AccessibilitySetup
{
    public static async Task ApplyAsync(
        string source,
        string destination,
        bool autoTag,
        bool tabOrder,
        string language,
        string title,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        var stage = Directory.CreateTempSubdirectory("pdfstudio-a11y-wizard-");
        try
        {
            string current = Path.GetFullPath(source);
            if (autoTag)
            {
                var taggedCopy = Path.Combine(stage.FullName, "tagged.pdf");
                using (var tagged = new TaggedPdfSession(current))
                {
                    try { await tagged.AutoTagAsync(token).ConfigureAwait(false); }
                    catch (InvalidDataException ex) when (ex.Message.Contains("já tem uma árvore de tags", StringComparison.OrdinalIgnoreCase)) { }
                    try { await tagged.TagFieldsAsync(token).ConfigureAwait(false); }
                    catch (InvalidOperationException) { }
                    await tagged.SaveCopyAsync(taggedCopy, token).ConfigureAwait(false);
                }
                current = taggedCopy;
            }

            string effectiveLanguage = string.IsNullOrWhiteSpace(language) ? "pt-BR" : language.Trim();
            string effectiveTitle = string.IsNullOrWhiteSpace(title)
                ? (Path.GetFileNameWithoutExtension(source) is { Length: > 0 } name ? name : "Documento")
                : title.Trim();

            var fixArgs = new List<JsonObject>
            {
                new() { ["tool"] = "accessibility_fix", ["args"] = new JsonObject { ["doc"] = 1, ["rule"] = "primary-language", ["value"] = effectiveLanguage } },
                new() { ["tool"] = "accessibility_fix", ["args"] = new JsonObject { ["doc"] = 1, ["rule"] = "title", ["value"] = effectiveTitle } }
            };
            if (tabOrder)
                fixArgs.Add(new JsonObject { ["tool"] = "accessibility_fix", ["args"] = new JsonObject { ["doc"] = 1, ["rule"] = "tab-order" } });

            await PdfCraftCommands.OnDocumentAsync(current, [.. fixArgs], destination, token).ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(stage.FullName))
                try { Directory.Delete(stage.FullName, true); } catch { }
        }
    }
}
