using System.Text.Json.Nodes;

namespace PDFStudio.Core.Editing;

internal sealed class QpdfInventory(string path, JsonNode json)
{
    internal readonly string Path = path;
    internal readonly JsonObject Objects = json["qpdf"]![1]!.AsObject();
    internal readonly int Maximum = (int)json["qpdf"]![0]!["maxobjectid"]!;
    internal readonly bool Pdf2 = (string?)json["qpdf"]![0]!["pdfversion"] == "2.0";
    internal readonly string[] Pages = json["pages"]!.AsArray().Select(p => (string)p!["object"]!).ToArray();
    internal string CatalogId => (string)Objects["trailer"]!["value"]!["/Root"]!;
    internal JsonNode Entry(string id) => Objects["obj:" + id] ?? throw new InvalidDataException($"referência ausente ({id})");
    internal static string? Reference(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) &&
        s.Length > 4 && char.IsAsciiDigit(s[0]) && s.EndsWith(" R", StringComparison.Ordinal) ? s : null;
    internal JsonNode? Resolve(JsonNode? node) => Reference(node) is { } id ? Entry(id)["value"] : node;
    internal JsonObject Dictionary(string id) => (Entry(id)["value"] ?? Entry(id)["stream"]!["dict"])!.AsObject();
    internal static QpdfInventory Read(string path, CancellationToken token)
    {
        var data = new QpdfTool().Run(["--warning-exit-0", "--json", "--json-key=pages", "--json-key=qpdf",
            "--json-stream-data=none", path], token);
        if (!data.Success) throw new InvalidDataException(data.StandardError);
        return new(path, JsonNode.Parse(data.StandardOutput)!);
    }
}
