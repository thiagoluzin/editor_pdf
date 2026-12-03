using System.Globalization;
using System.Text.Json.Nodes;

namespace PDFStudio.Core.Pdf;

public static partial class PdfPortfolio
{
    private static string CanonicalFolder(string? value)
    {
        var parts = (value ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or ".." || p.EndsWith('.') || p.Length > 255 || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Nome de pasta do portfólio inválido.");
        return string.Join('/', parts);
    }

    private static Dictionary<string, int> WriteFolders(JsonNode catalog, JsonObject collection, IEnumerable<string> paths, JsonObject? originals)
    {
        var metadata = catalog["qpdf"]![0]!;
        var objects = catalog["qpdf"]![1]!.AsObject();
        int lastObject = (int)metadata["maxobjectid"]!;
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<int, string>();
        var children = new Dictionary<int, List<int>>();
        int nextId = 0;
        if (collection["/Folders"] is JsonValue rootRef)
        {
            var queue = new Stack<(string Ref, string Parent, int? ParentId)>();
            queue.Push((rootRef.ToString(), "", null));
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (queue.TryPop(out var node))
            {
                if (!visited.Add(node.Ref) || originals?["obj:" + node.Ref]?["value"] is not JsonObject folder)
                    throw new InvalidDataException("Hierarquia de pastas da capa inválida.");
                var id = (int)folder["/ID"]!;
                var name = folder["/Name"]?.ToString();
                var path = node.ParentId is null ? "" : (node.Parent.Length > 0 ? node.Parent + "/" : "") +
                    (name?.StartsWith("u:", StringComparison.Ordinal) == true ? name[2..] : name);
                ids.Add(path, id);
                references.Add(id, node.Ref);
                objects["obj:" + node.Ref] = new JsonObject { ["value"] = folder.DeepClone() };
                if (node.ParentId is int parent) Children(parent).Add(id);
                if (folder["/Next"] is JsonValue next) queue.Push((next.ToString(), node.Parent, node.ParentId));
                if (folder["/Child"] is JsonValue child) queue.Push((child.ToString(), path, id));
            }
        }
        else
        {
            Add("", "Portfólio", null);
            collection["/Folders"] = references[ids[""]];
        }
        foreach (var path in paths)
        {
            string current = "";
            foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var parent = ids[current];
                current = current.Length == 0 ? name : current + "/" + name;
                if (!ids.ContainsKey(current)) Add(current, name, parent);
            }
        }
        foreach (var (parent, members) in children)
        {
            members.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare((string?)Dict(a)["/Name"], (string?)Dict(b)["/Name"]));
            Dict(parent)["/Child"] = references[members[0]];
            for (int i = 1; i < members.Count; i++) Dict(members[i - 1])["/Next"] = references[members[i]];
            Dict(members[^1]).Remove("/Next");
        }
        long from = 0;
        var free = new JsonArray();
        foreach (var used in references.Keys.Order())
        {
            if (used > from) { free.Add(from); free.Add(used - 1); }
            from = (long)used + 1;
        }
        if (from <= int.MaxValue) { free.Add(from); free.Add(int.MaxValue); }
        Dict(ids[""])["/Free"] = free;
        metadata["maxobjectid"] = lastObject;
        return ids;

        void Add(string path, string name, int? parent)
        {
            while (references.ContainsKey(nextId)) nextId = checked(nextId + 1);
            int id = nextId;
            var reference = FormattableString.Invariant($"{checked(++lastObject)} 0 R");
            ids[path] = id;
            references[id] = reference;
            var dict = new JsonObject { ["/Type"] = "/Folder", ["/ID"] = id, ["/Name"] = "u:" + name };
            if (parent is int p) { dict["/Parent"] = references[p]; Children(p).Add(id); }
            objects["obj:" + reference] = new JsonObject { ["value"] = dict };
        }
        List<int> Children(int id) => children.TryGetValue(id, out var entries) ? entries : children[id] = [];
        JsonObject Dict(int id) => objects["obj:" + references[id]]!["value"]!.AsObject();
    }

    private static void ApplySchema(JsonObject collection, JsonObject? cover, Schema schema)
    {
        var existing = collection["/Schema"] is JsonValue reference
            ? cover?["obj:" + reference]?["value"] : collection["/Schema"];
        var dict = existing?.DeepClone().AsObject() ?? new JsonObject { ["/Type"] = "/CollectionSchema" };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in schema.Fields)
        {
            if (string.IsNullOrWhiteSpace(field.Title) || string.IsNullOrEmpty(field.Key) ||
                !field.Key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') || field.Type is not ("S" or "N" or "D") ||
                !seen.Add(field.Key) || dict.ContainsKey("/" + field.Key))
                throw new ArgumentException("O campo do portfólio tem nome, tipo ou identificador inválido ou repetido.");
            dict["/" + field.Key] = new JsonObject { ["/Subtype"] = "/" + field.Type, ["/N"] = "u:" + field.Title,
                ["/O"] = dict.Count, ["/E"] = true };
        }
        if (schema.Fields.Count > 0) collection["/Schema"] = dict;
        if (schema.SortBy is null) return;
        if (!seen.Contains(schema.SortBy)) throw new ArgumentException("Campo de ordenação desconhecido.");
        collection["/Sort"] = new JsonObject { ["/S"] = "/" + schema.SortBy, ["/A"] = !schema.Descending };
    }

    public static JsonNode FieldValue(Field field, string value)
    {
        if (field.Type == "S") return JsonValue.Create("u:" + value);
        if (field.Type == "N" && (decimal.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var num) ||
            decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out num))) return JsonValue.Create(num);
        if (field.Type == "D" && DateOnly.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.None, out var date))
            return JsonValue.Create("u:D:" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        throw new FormatException($"Valor inválido para o campo {field.Title}.");
    }

    private static Contents ReadCollection(Contents view, JsonObject attachments, JsonObject collection, JsonObject objects)
    {
        JsonNode? Resolve(JsonNode? node)
        {
            if (node is not JsonValue v || !v.TryGetValue<string>(out var reference) || !reference.EndsWith(" R", StringComparison.Ordinal))
                return node;
            var obj = objects["obj:" + reference];
            return obj?["value"] ?? obj?["stream"]?["dict"];
        }
        static string Display(JsonNode? node)
        {
            var value = node?.ToString() ?? "";
            return value.StartsWith("u:", StringComparison.Ordinal) ? value[2..] : value;
        }
        var folders = new Dictionary<int, string>();
        var pending = new Stack<(JsonNode? Node, string Parent, bool Root)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        pending.Push((collection["/Folders"], "", true));
        while (pending.TryPop(out var row) && row.Node is not null)
        {
            if (!seen.Add(row.Node.ToString()) || Resolve(row.Node) is not JsonObject folder ||
                folder["/ID"] is not JsonValue id || !id.TryGetValue<int>(out var number)) continue;
            string name = Display(folder["/Name"]);
            string path = row.Root ? "" : row.Parent.Length == 0 ? name : row.Parent + "/" + name;
            folders.TryAdd(number, path);
            if (folder["/Next"] is { } next) pending.Push((next, row.Parent, false));
            if (folder["/Child"] is { } child) pending.Push((child, path, false));
        }
        var schema = (Resolve(collection["/Schema"]) as JsonObject ?? []).Where(k => k.Key != "/Type")
            .Select(k => (k.Key, Field: Resolve(k.Value) as JsonObject)).Where(f => f.Field is not null)
            .OrderBy(f => (int?)f.Field!["/O"] ?? int.MaxValue).ToArray();
        var sort = Resolve(collection["/Sort"]) as JsonObject;
        var sortFields = sort?["/S"] is JsonArray fields ? fields.Select(n => n?.ToString()).ToArray() :
            sort?["/S"] is JsonNode single ? [single.ToString()] : Array.Empty<string?>();
        var values = new Dictionary<string, Dictionary<string, IComparable>>(StringComparer.Ordinal);
        var members = new List<Member>();
        foreach (var member in view.Members)
        {
            string? path = "";
            var close = member.Key.IndexOf('>');
            if (member.Key.StartsWith('<') && close > 1 && int.TryParse(member.Key.AsSpan(1, close - 1), out var id))
                folders.TryGetValue(id, out path);
            var spec = Resolve(attachments[member.Key]?["filespec"]) as JsonObject;
            var item = Resolve(spec?["/CI"]) as JsonObject;
            var ef = Resolve(spec?["/EF"]);
            var stream = Resolve(ef?["/UF"] ?? ef?["/F"]);
            var parameters = Resolve(stream?["/Params"]);
            var metadata = new List<string>();
            var order = values[member.Key] = [];
            foreach (var (key, field) in schema)
            {
                var type = field!["/Subtype"]?.ToString();
                var datum = Resolve(item?[key]);
                string prefix = "";
                if (datum is JsonObject sub) { prefix = Display(sub["/P"]); datum = Resolve(sub["/D"]); }
                string text = type switch { "/F" => member.Name, "/Desc" => member.Description ?? "",
                    "/Size" => Display(parameters?["/Size"]), "/CreationDate" => Display(parameters?["/CreationDate"]),
                    "/ModDate" => Display(parameters?["/ModDate"]), _ => Display(datum) };
                order[key] = type is "/N" or "/Size" && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    ? n : text;
                if (text.Length > 0 && type != "/F" && (bool?)field["/V"] != false)
                    metadata.Add($"{Display(field["/N"])}: {prefix}{text}");
            }
            members.Add(member with { Folder = path ?? "", Details = string.Join(" · ", metadata) });
        }
        members.Sort((a, b) =>
        {
            for (int i = 0; i < sortFields.Length; i++)
            {
                if (sortFields[i] is not { } field) continue;
                var x = values[a.Key].GetValueOrDefault(field);
                var y = values[b.Key].GetValueOrDefault(field);
                int order = x is decimal dx && y is decimal dy ? dx.CompareTo(dy) :
                    StringComparer.CurrentCultureIgnoreCase.Compare(x?.ToString(), y?.ToString());
                var ascending = sort?["/A"] is JsonArray dirs ? i >= dirs.Count || (bool?)dirs[i] != false : (bool?)sort?["/A"] != false;
                if (order != 0) return ascending ? order : -order;
            }
            return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
        });
        return view with { Members = members, Folders = folders.Values.Where(f => f.Length > 0).Distinct().Order().ToArray() };
    }
}
