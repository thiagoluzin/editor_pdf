using System.Text.Json.Nodes;

namespace PDFStudio.Core.Pdf;

public static partial class PdfPortfolio
{
    private static JsonNode? ResolveObject(JsonObject objects, JsonNode? node)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var id) && objects["obj:" + id] is JsonObject obj)
            return obj["value"] ?? obj["stream"]?["dict"];
        return node;
    }

    private static Contents WithAssociatedFiles(Contents view, JsonObject? catalog, JsonObject objects, JsonObject names, CancellationToken token)
    {
        if (catalog is null) return view;
        var members = view.Members.ToList();
        var visited = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
        var specIds = new HashSet<string>(StringComparer.Ordinal);
        var named = names.Where(p => p.Value?["filespec"] is JsonValue)
            .ToLookup(p => p.Value!["filespec"]!.ToString(), p => p.Key, StringComparer.Ordinal);
        var pending = new Stack<JsonNode>();
        pending.Push(catalog);
        while (pending.TryPop(out var next))
        {
            token.ThrowIfCancellationRequested();
            var node = ResolveObject(objects, next);
            if (node is null or JsonValue || !visited.Add(node)) continue;
            if (node is JsonArray children)
            {
                foreach (var child in children.OfType<JsonNode>()) pending.Push(child);
                continue;
            }
            var dict = node.AsObject();
            foreach (var (key, value) in dict)
            {
                if (key == "/AF" && ResolveObject(objects, value) is JsonArray associated)
                {
                    foreach (var file in associated.OfType<JsonNode>()) AddFile(file);
                }
                else if (value is not null && key != "/EF") pending.Push(value);
            }
        }
        return view with { Members = members };

        void AddFile(JsonNode file)
        {
            if (ResolveObject(objects, file) is not JsonObject spec ||
                ResolveObject(objects, spec["/EF"]) is not JsonObject embedded) return;
            string? stream = (embedded["/UF"] ?? embedded["/F"])?.ToString();
            if (stream is null || objects["obj:" + stream]?["stream"] is null) return;
            var reference = file.ToString();
            if (!specIds.Add(reference)) return;
            string? relationship = spec["/AFRelationship"]?.ToString().TrimStart('/');
            if (named.Contains(reference))
            {
                foreach (string key in named[reference])
                {
                    int i = members.FindIndex(member => member.Key == key);
                    if (i >= 0) members[i] = members[i] with { Relationship = relationship };
                }
                return;
            }
            string? Decode(JsonNode? value)
            {
                string? text = ResolveObject(objects, value)?.ToString();
                return text?.StartsWith("u:", StringComparison.Ordinal) == true ? text[2..] : text;
            }
            var name = Decode(spec["/UF"] ?? spec["/F"]) ?? "Anexo";
            var id = "AF " + stream;
            while (members.Any(m => m.Key == id)) id += "#";
            members.Add(new Member(id, name, Decode(spec["/Desc"])) { StreamReference = stream, Specification = reference, Relationship = relationship });
        }
    }
}
