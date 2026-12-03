using System.Text.Json.Nodes;

namespace PDFStudio.Core.Outlines;

public sealed record HeadingStyle(string Font, double Size, bool Bold, bool Italic, int Lines, string Sample);

public static class HeadingBookmarks
{
    public static async Task<IReadOnlyList<HeadingStyle>> StylesAsync(string source, CancellationToken token)
    {
        var result = await PdfCraftCommands.OnDocumentAsync(source, [
            new JsonObject { ["tool"] = "text_styles", ["args"] = new JsonObject { ["doc"] = 1 } }], null, token).ConfigureAwait(false);
        return result["styles"]!.AsArray().OfType<JsonObject>().Select(s => new HeadingStyle((string)s["font"]!, (double)s["size"]!,
            (bool)s["bold"]!, (bool)s["italic"]!, (int)s["lines"]!, (string?)s["sample"] ?? "")).ToArray();
    }

    public static async Task GenerateAsync(string source, string destination, IReadOnlyList<HeadingStyle>? levels, CancellationToken token)
    {
        var args = new JsonObject { ["doc"] = 1 };
        if (levels is not null)
            args["levels"] = new JsonArray(levels.Select(s => (JsonNode)new JsonObject {
                ["font"] = s.Font, ["size"] = s.Size, ["bold"] = s.Bold, ["italic"] = s.Italic }).ToArray());
        try
        {
            await PdfCraftCommands.OnDocumentAsync(source, [
                new JsonObject { ["tool"] = levels is null ? "bookmark_from_structure" : "bookmark_from_text_styles", ["args"] = args },
                new JsonObject { ["tool"] = "bookmark_rename", ["args"] = new JsonObject { ["doc"] = 1, ["path"] = new JsonArray(1), ["title"] = "Títulos" } }
            ], destination, token).ConfigureAwait(false);
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("no tagged headings", StringComparison.OrdinalIgnoreCase))
        { throw new InvalidDataException("O PDF não tem títulos identificados por tags. Escolha os estilos de texto dos títulos.", ex); }
    }
}
