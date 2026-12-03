using System.Text.Json.Nodes;

namespace PDFStudio.Core.Pdf;

public sealed record PdfDocumentFont(string Name, string Type, string Encoding, bool Embedded, bool Subset, string? Substitute)
{
    public static async Task<IReadOnlyList<PdfDocumentFont>> ReadAsync(string source, CancellationToken token)
    {
        var info = await PdfCraftCommands.OnDocumentAsync(source, [
            new JsonObject { ["tool"] = "doc_info", ["args"] = new JsonObject { ["doc"] = 1 } }], null, token).ConfigureAwait(false);
        return (info["fonts"]?.AsArray() ?? []).OfType<JsonObject>()
                .Select(f => new PdfDocumentFont((string?)f["name"] ?? "", (string?)f["kind"] ?? "", (string?)f["encoding"] ?? "",
                    (bool?)f["embedded"] == true, (bool?)f["subset"] == true, (string?)f["substitute"])).Distinct().OrderBy(f => f.Name).ToArray();
    }
}
