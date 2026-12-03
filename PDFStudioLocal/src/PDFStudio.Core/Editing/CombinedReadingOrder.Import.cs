using System.Text;
using System.Text.Json.Nodes;
using Inventory = PDFStudio.Core.Editing.QpdfInventory;

namespace PDFStudio.Core.Editing;

internal sealed partial class CombinedReadingOrder
{
    private sealed class Import(CombinedReadingOrder result, Inventory source, Dictionary<string, string> pages, int inputIndex)
    {
        private readonly Dictionary<string, string> _references = new(pages);
        private readonly Dictionary<string, string> _roles = [], _classes = [], _ids = [];
        private readonly Dictionary<int, JsonNode> _parents = [];
        private readonly List<(JsonObject Source, JsonObject Target)> _properties = [];
        private readonly HashSet<string> _seen = [];
        private readonly Dictionary<string, Dictionary<string, string>> _pageObjects = [];

        internal void Append()
        {
            var catalog = source.Dictionary(source.CatalogId);
            var root = source.Resolve(catalog["/StructTreeRoot"])!.AsObject();
            var mark = source.Resolve(catalog["/MarkInfo"]);
            result._suspects |= (bool?)mark?["/Suspects"] == true;
            result._userProperties |= (bool?)mark?["/UserProperties"] == true;
            ReadParents(root["/ParentTree"], new(), 0);
            var part = result.Reserve();
            var children = Children(root["/K"], part, null, 0);
            if (children.Count == 0) return;
            result._allMarked &= (bool?)mark?["/Marked"] == true;
            var group = new JsonObject { ["/Type"] = "/StructElem", ["/S"] = "/Part", ["/P"] = result._document, ["/K"] = children };
            if (source.Resolve(catalog["/Lang"]) is { } lang)
            {
                group["/Lang"] = lang.DeepClone();
                result._language ??= lang.DeepClone();
            }
            result.Put(part, group);
            result._parts.Add(part);

            ImportNames(root["/RoleMap"], result._roles, _roles, roles: true);
            ImportNames(root["/ClassMap"], result._classes, _classes, roles: false);
            foreach (var (original, target) in _properties)
            {
                result._token.ThrowIfCancellationRequested();
                foreach (var (key, value) in original)
                {
                    if (key is "/P" or "/K" or "/Pg" or "/ID") continue;
                    target[key] = key switch
                    {
                        "/S" when original["/NS"] is null => Rename(value, _roles),
                        "/C" => Rename(source.Resolve(value), _classes),
                        "/Ref" => RetainedReferences(value),
                        _ => Copy(value)
                    };
                    if (target[key] is null) target.Remove(key);
                }
            }
            if (source.Resolve(root["/Namespaces"]) is JsonArray spaces)
                foreach (var ns in spaces) result._namespaces.Add(Copy(ns));
            foreach (var key in new[] { "/AF", "/PronunciationLexicon" })
            {
                if (source.Resolve(root[key]) is not JsonArray entries) continue;
                result._rootArrays[key] ??= new JsonArray();
                foreach (var entry in entries) result._rootArrays[key]!.AsArray().Add(Copy(entry));
            }
        }

        private void ReadParents(JsonNode? node, HashSet<string> seen, int depth)
        {
            if (node is null) return;
            Guard(depth);
            if (Reference(node) is { } id && !seen.Add(id)) throw Invalid("ciclo na árvore de pais");
            var tree = source.Resolve(node)!;
            if (source.Resolve(tree["/Kids"]) is JsonArray kids)
                foreach (var child in kids) ReadParents(child, seen, depth + 1);
            if (source.Resolve(tree["/Nums"]) is not JsonArray nums) return;
            if (nums.Count % 2 != 0) throw Invalid("índice de pais incompleto");
            for (int i = 0; i < nums.Count; i += 2)
                if (!_parents.TryAdd((int)nums[i]!, nums[i + 1]!)) throw Invalid("índice de pais repetido");
        }

        private JsonArray Children(JsonNode? node, string parent, string? page, int depth)
        {
            var kids = new JsonArray();
            if (node is null) return kids;
            foreach (var item in source.Resolve(node) is JsonArray array ? array.ToArray() : [node])
            {
                if (item is null) continue;
                Guard(depth);
                var value = source.Resolve(item);
                if (value is JsonValue number && number.TryGetValue<int>(out int mcid))
                {
                    if (page is null) throw Invalid("conteúdo marcado sem página");
                    if (!pages.TryGetValue(page, out var destination)) continue;
                    BindContent(page, destination, parent, mcid);
                    kids.Add(mcid);
                    continue;
                }
                if (value is not JsonObject obj) throw Invalid("tipo de conteúdo desconhecido");
                string? owner = Reference(obj["/Pg"]) ?? page;
                if ((string?)obj["/Type"] is "/MCR" or "/OBJR")
                {
                    if (owner is null) throw Invalid("referência de conteúdo sem página");
                    if (pages.TryGetValue(owner, out var destination))
                        kids.Add(ContentReference(obj, owner, destination, parent));
                    continue;
                }
                string original = Reference(item) ?? throw Invalid("elemento estrutural sem referência indireta");
                if (!_seen.Add(original)) throw Invalid("ciclo ou elemento repetido na árvore de leitura");
                var id = result.Reserve();
                _references.Add(original, id);
                var descendants = Children(obj["/K"], id, owner, depth + 1);
                bool emptyElement = obj["/K"] is null || source.Resolve(obj["/K"]) is JsonArray { Count: 0 };
                if (descendants.Count == 0 && !(emptyElement && (owner is null ? pages.Count == source.Pages.Length : pages.ContainsKey(owner))))
                {
                    _references.Remove(original);
                    continue;
                }
                var target = new JsonObject { ["/P"] = parent };
                if (owner is not null && pages.TryGetValue(owner, out var newPage)) target["/Pg"] = newPage;
                if (descendants.Count > 0) target["/K"] = descendants.Count == 1 ? descendants[0]!.DeepClone() : descendants;
                if (obj["/ID"] is { } name) target["/ID"] = AddId(name, id);
                _properties.Add((obj, target));
                result.Put(id, target);
                kids.Add(id);
            }
            return kids;
        }

        private JsonObject ContentReference(JsonObject obj, string page, string destination, string parent)
        {
            var target = new JsonObject { ["/Type"] = obj["/Type"]!.DeepClone(), ["/Pg"] = destination };
            if ((string?)obj["/Type"] == "/OBJR")
            {
                string owner = Reference(obj["/Obj"]) ?? throw Invalid("objeto de anotação ausente");
                string mapped = PublishedObject(owner, page);
                if ((int?)source.Dictionary(owner)["/StructParent"] is not { } key || !_parents.TryGetValue(key, out var originalParent) ||
                    Reference(originalParent) is not { } refId || _references.GetValueOrDefault(refId) != parent)
                    throw Invalid("o objeto marcado não corresponde ao índice de pais da origem");
                target["/Obj"] = mapped;
                result.Bind(mapped, parent, null);
            }
            else
            {
                string owner = Reference(obj["/Stm"]) ?? page;
                string mapped = owner == page ? destination : PublishedObject(owner, page);
                if (obj["/Stm"] is not null) target["/Stm"] = mapped;
                if (Reference(obj["/StmOwn"]) is { } container) target["/StmOwn"] = PublishedObject(container, page);
                int mcid = (int)obj["/MCID"]!;
                BindContent(owner, mapped, parent, mcid);
                target["/MCID"] = mcid;
            }
            return target;
        }

        private void BindContent(string owner, string mapped, string tag, int mcid)
        {
            int? key = (int?)source.Dictionary(owner)["/StructParents"];
            if (key is null || !_parents.TryGetValue(key.Value, out var entry) || source.Resolve(entry) is not JsonArray array ||
                mcid < 0 || mcid >= array.Count || Reference(array[mcid]) is not { } sourceTag || _references.GetValueOrDefault(sourceTag) != tag)
                throw Invalid("a marca de conteúdo não corresponde ao índice de pais da origem");
            result.Bind(mapped, tag, mcid);
        }

        private void Guard(int depth)
        {
            result._token.ThrowIfCancellationRequested();
            if (depth > 256) throw Invalid("estrutura aninhada em excesso");
        }

        private string AddId(JsonNode name, string tag)
        {
            string key = (string)name!;
            string hex = key.StartsWith("b:", StringComparison.Ordinal) ? key[2..].ToUpperInvariant()
                : key.StartsWith("u:", StringComparison.Ordinal) ? Convert.ToHexString(Encoding.UTF8.GetBytes(key[2..]))
                : throw Invalid("identificador de tag inválido");
            string unique = hex;
            for (int i = 2; !result._ids.TryAdd(unique, tag); i++)
                unique = hex + Convert.ToHexString(Encoding.ASCII.GetBytes($"-{i}"));
            if (!_ids.TryAdd(key, "b:" + unique)) throw Invalid("identificador de tag repetido no arquivo de origem");
            return "b:" + unique;
        }

        private static JsonNode? Rename(JsonNode? node, Dictionary<string, string> names)
        {
            if (node is JsonArray array) return new JsonArray(array.Select(v => Rename(v, names)).ToArray());
            return node is JsonValue text && text.TryGetValue<string>(out var name) && names.TryGetValue(name, out var renamed)
                ? JsonValue.Create(renamed) : node?.DeepClone();
        }

        private void ImportNames(JsonNode? node, JsonObject destination, Dictionary<string, string> mapping, bool roles)
        {
            if (source.Resolve(node) is not JsonObject dictionary) return;
            var reserved = destination.Select(p => p.Key).Concat(dictionary.Select(p => p.Key)).ToHashSet(StringComparer.Ordinal);
            foreach (var (name, _) in dictionary)
            {
                if (!destination.ContainsKey(name)) { mapping[name] = name; continue; }
                int n = 2;
                string unique;
                do { unique = name + "_" + n++; } while (!reserved.Add(unique));
                mapping[name] = unique;
            }
            foreach (var (name, value) in dictionary)
                destination[mapping[name]] = roles ? Rename(source.Resolve(value), mapping) : Copy(value);
        }

        private JsonNode? RetainedReferences(JsonNode? value)
        {
            if (source.Resolve(value) is JsonArray array)
            {
                var retained = new JsonArray(array.Select(id => _references.GetValueOrDefault(id!.ToString())).OfType<string>()
                    .Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
                return retained.Count == 0 ? null : retained;
            }
            return Reference(value) is { } id ? JsonValue.Create(_references.GetValueOrDefault(id)) : null;
        }

        private JsonNode? Copy(JsonNode? value, int depth = 0)
        {
            Guard(depth);
            if (Reference(value) is { } id)
            {
                if (_references.TryGetValue(id, out var existing)) return JsonValue.Create(existing);
                var body = source.Entry(id);
                if (body["stream"] is JsonObject stream)
                {
                    var key = id[..^2].Replace(' ', ',');
                    string prefix = Path.Combine(Path.GetDirectoryName(result._output.Path)!, $"dados-{inputIndex}");
                    var read = new QpdfTool().Run(["--json-output", "--json-object=" + key, "--json-stream-data=file",
                        "--json-stream-prefix=" + prefix, "--decode-level=none", source.Path], result._token);
                    if (!read.Success) throw Invalid(read.StandardError);
                    var dataStream = JsonNode.Parse(read.StandardOutput)!["qpdf"]![1]!["obj:" + id]!["stream"]!;
                    string streamId = result.Reserve();
                    _references[id] = streamId;
                    result._patch["obj:" + streamId] = new JsonObject { ["stream"] = new JsonObject
                    {
                        ["dict"] = Copy(stream["dict"], depth + 1),
                        ["datafile"] = dataStream["datafile"]!.DeepClone()
                    } };
                    return JsonValue.Create(streamId);
                }
                if (body["value"] is not { } data || data is JsonObject d && (string?)d["/Type"] is "/Page" or "/Pages" or "/Catalog" or "/StructElem" or "/StructTreeRoot")
                    throw Invalid("referência de propriedade externa à estrutura selecionada");
                string next = result.Reserve();
                _references[id] = next;
                result.Put(next, Copy(data, depth + 1)!);
                return JsonValue.Create(next);
            }
            if (value is JsonArray array) return new JsonArray(array.Select(n => Copy(n, depth + 1)).ToArray());
            if (value is not JsonObject dictionary) return value?.DeepClone();
            var copy = new JsonObject();
            foreach (var (key, entry) in dictionary)
                copy[key] = key == "/Headers" ? Rename(source.Resolve(entry), _ids) : Copy(entry, depth + 1);
            return copy;
        }

        private string PublishedObject(string id, string page)
        {
            if (pages.TryGetValue(id, out var pageId)) return pageId;
            if (!_pageObjects.TryGetValue(page, out var mapped))
            {
                mapped = _pageObjects[page] = [];
                var current = result._output.Dictionary(pages[page]);
                var visited = new HashSet<string>();
                void Inspect(string reference, int depth)
                {
                    Guard(depth);
                    if (!visited.Add(reference)) return;
                    var dict = result._output.Dictionary(reference);
                    string prefix = $"u:{inputIndex}:";
                    if ((string?)dict[result._marker] is { } label && label.StartsWith(prefix, StringComparison.Ordinal) &&
                        !mapped.TryAdd(label[prefix.Length..], reference))
                        throw Invalid("o mesmo objeto marcado tem duas cópias distintas na página");
                    InspectResources(result._output.Resolve(dict["/Resources"]), depth);
                }
                void InspectResources(JsonNode? resources, int depth)
                {
                    if (result._output.Resolve(resources?["/XObject"]) is JsonObject objects)
                        foreach (var (_, value) in objects)
                            if (Reference(value) is { } child) Inspect(child, depth + 1);
                }
                InspectResources(Resources(result._output, current), 0);
                if (result._output.Resolve(current["/Annots"]) is JsonArray annotations)
                    foreach (var annotation in annotations)
                        if (Reference(annotation) is { } reference) Inspect(reference, 0);
            }
            return mapped.GetValueOrDefault(id) ?? throw Invalid("objeto marcado sem correspondência na página combinada");
        }

        private static JsonNode? Resources(Inventory pdf, JsonObject page)
        {
            var seen = new HashSet<string>();
            while (page["/Resources"] is null && Reference(page["/Parent"]) is { } id && seen.Add(id))
                page = pdf.Dictionary(id);
            return pdf.Resolve(page["/Resources"]);
        }

    }
}
