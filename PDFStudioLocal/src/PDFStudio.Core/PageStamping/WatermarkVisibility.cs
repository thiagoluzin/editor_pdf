using PDFStudio.Security;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.PageStamping;

internal static class WatermarkVisibility
{
    internal static void Apply(string source, string destination, IReadOnlyList<int> pages, FileWatermark options, DirectoryInfo folder, CancellationToken token)
    {
        var tool = new QpdfTool();
        var inventory = tool.Run(["--warning-exit-0", "--json", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", source], token);
        if (!inventory.Success) throw new InvalidDataException(inventory.StandardError);
        var index = JsonNode.Parse(inventory.StandardOutput)!;
        var objects = index["qpdf"]![1]!;
        var updates = new JsonObject();
        int id = (int)index["qpdf"]![0]!["maxobjectid"]!;
        string Add(JsonObject entry)
        {
            string reference = FormattableString.Invariant($"{++id} 0 R");
            updates["obj:" + reference] = entry;
            return reference;
        }
        JsonNode? Resolve(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var reference) &&
            reference.EndsWith(" R", StringComparison.Ordinal) ? objects["obj:" + reference]?["value"] : node;
        JsonObject CopyDictionary(JsonNode? node) => Resolve(node)?.DeepClone().AsObject() ?? new JsonObject();
        JsonArray CopyArray(JsonNode? node) => Resolve(node)?.DeepClone().AsArray() ?? new JsonArray();
        string group = Add(new JsonObject { ["value"] = new JsonObject
        {
            ["/Type"] = "/OCG", ["/Name"] = "u:Marca d'água", ["/Usage"] = new JsonObject
            {
                ["/View"] = new JsonObject { ["/ViewState"] = options.OnScreen ? "/ON" : "/OFF" },
                ["/Print"] = new JsonObject { ["/PrintState"] = options.OnPaper ? "/ON" : "/OFF" }
            }
        } });
        var catalogId = (string)objects["trailer"]!["value"]!["/Root"]!;
        var catalog = CopyDictionary(catalogId);
        var properties = CopyDictionary(catalog["/OCProperties"]);
        void Append(JsonObject parent, string key, JsonNode entry)
        {
            var list = CopyArray(parent[key]);
            list.Add(entry);
            parent[key] = list;
        }
        void Configure(JsonObject config)
        {
            Append(config, options.OnScreen ? "/ON" : "/OFF", group);
            Append(config, "/Order", group);
            foreach (var usage in new[] { "/View", "/Print" })
                Append(config, "/AS", new JsonObject { ["/Event"] = usage, ["/Category"] = new JsonArray(usage), ["/OCGs"] = new JsonArray(group) });
        }
        Append(properties, "/OCGs", group);
        var defaults = CopyDictionary(properties["/D"]);
        Configure(defaults);
        properties["/D"] = defaults;
        if (Resolve(properties["/Configs"]) is JsonArray variants)
        {
            var changed = new JsonArray();
            foreach (var item in variants) { var variant = CopyDictionary(item); Configure(variant); changed.Add(variant); }
            properties["/Configs"] = changed;
        }
        catalog["/OCProperties"] = properties;
        updates["obj:" + catalogId] = new JsonObject { ["value"] = catalog };
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        string label = "/PSWatermark" + Guid.NewGuid().ToString("N");
        foreach (int number in pages)
        {
            token.ThrowIfCancellationRequested();
            var info = index["pages"]![number - 1]!;
            string pageId = (string)info["object"]!;
            var page = CopyDictionary(pageId);
            var contents = info["contents"]!.DeepClone().AsArray();
            var positions = Enumerable.Range(0, contents.Count).Where(i =>
                (string?)objects["obj:" + (string)contents[i]!]?["stream"]?["dict"]?["/PCMark"] == "/Watermark");
            int position = options.Behind ? positions.FirstOrDefault(-1) : positions.LastOrDefault(-1);
            if (position < 0) throw new InvalidDataException($"A marca nova não foi localizada na página {number}.");
            var parts = ((string)contents[position]!).Split(' ');
            var stream = PdfTokenNavigator.ResolveById(pdf, long.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture)) as StreamToken;
            if (stream is null) throw new InvalidDataException("O conteúdo da marca não foi localizado.");
            if (!PdfStreamDecoder.TryDecode(pdf, stream, out var bytes, out var error)) throw new InvalidDataException(error);
            using var marked = new MemoryStream();
            marked.Write(Encoding.ASCII.GetBytes("/OC " + label + " BDC\n"));
            marked.Write(bytes);
            marked.Write("\nEMC\n"u8);
            contents[position] = Add(new JsonObject { ["stream"] = new JsonObject
                { ["dict"] = new JsonObject { ["/PCMark"] = "/Watermark" }, ["data"] = Convert.ToBase64String(marked.ToArray()) } });
            page["/Contents"] = contents;
            JsonNode? parent = page;
            var visited = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
            while (parent is not null && parent["/Resources"] is null && visited.Add(parent)) parent = Resolve(parent["/Parent"]);
            var resources = CopyDictionary(parent?["/Resources"]);
            var names = CopyDictionary(resources["/Properties"]);
            names[label] = group;
            resources["/Properties"] = names;
            page["/Resources"] = resources;
            updates["obj:" + pageId] = new JsonObject { ["value"] = page };
        }
        string patch = Path.Combine(folder.FullName, "visibilidade.json");
        QpdfTool.WriteObjectPatch(patch, updates);
        string output = Path.Combine(folder.FullName, "camadas.pdf");
        var result = tool.Run(["--warning-exit-0", source, "--update-from-json=" + patch, output], token);
        if (!result.Success) throw new InvalidDataException(result.StandardError);
        token.ThrowIfCancellationRequested();
        File.Move(output, destination);
    }
}
