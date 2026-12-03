using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Compliance;

internal sealed partial class PdfStructureEditor(JsonObject objects, int maximum, CancellationToken token)
{
    private readonly JsonObject _updates = new();
    private readonly SortedDictionary<int, JsonNode?> _parents = new();
    private readonly Dictionary<string, string> _owners = new();
    private readonly Dictionary<string, string> _sections = new();
    private string? _document;
    private int _lastObject = maximum;
    private int _nextKey;

    private string Reserve() => FormattableString.Invariant($"{checked(++_lastObject)} 0 R");
    private static string? Reference(JsonNode? node) =>
        node is JsonValue text && text.TryGetValue<string>(out var id) && id.EndsWith(" R", StringComparison.Ordinal) ? id : null;
    private JsonNode? Resolve(JsonNode? node) => Reference(node) is { } id ? Entry(id)["value"] : node;
    private JsonNode Entry(string id) => _updates["obj:" + id] ?? objects["obj:" + id] ?? throw new InvalidDataException($"Objeto {id} ausente.");
    private JsonObject Dictionary(string id) => Entry(id)["value"]?.AsObject() ?? throw new InvalidDataException($"Dicionário {id} ausente.");
    private void Put(string id, JsonObject value) => _updates["obj:" + id] = new JsonObject { ["value"] = value.DeepClone() };

    // The caller uses the bundled form tagger when there is no existing structure tree.
    public static bool? TagFields(string input, string output, CancellationToken token)
    {
        var tool = new QpdfTool();
        var read = tool.Run(["--warning-exit-0", "--json", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", input], token);
        if (!read.Success) throw new InvalidDataException(read.StandardError);
        var json = JsonNode.Parse(read.StandardOutput)!;
        var objects = json["qpdf"]![1]!.AsObject();
        var editor = new PdfStructureEditor(objects, (int)json["qpdf"]![0]!["maxobjectid"]!, token);
        string catalog = (string)objects["trailer"]!["value"]!["/Root"]!;
        var rootEntry = editor.Dictionary(catalog)["/StructTreeRoot"];
        if (rootEntry is null) return null;
        string root = Reference(rootEntry) ?? throw new InvalidDataException("A raiz de estrutura precisa ser um objeto indireto.");
        var support = SuporteDeGravacao.AvaliarArquivo(input);
        if (support.Recusa is RecusaDeGravacao.Assinado or RecusaDeGravacao.Criptografado) throw new InvalidOperationException(support.Mensagem);
        if (!editor.AddWidgets(catalog, root, json["pages"]!.AsArray())) return false;
        var patch = output + ".json";
        try
        {
            File.WriteAllText(patch, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, editor._updates) }.ToJsonString());
            var write = tool.Run(["--warning-exit-0", input, "--update-from-json=" + patch, output], token);
            if (!write.Success) throw new InvalidDataException(write.StandardError);
            return true;
        }
        finally { File.Delete(patch); }
    }

    private void IndexTree(string rootId)
    {
        var root = Dictionary(rootId);
        ReadNumberTree(root["/ParentTree"], new(), 0);
        IndexStructure(root["/K"], rootId, null, new(), 0);
        _nextKey = Math.Max((int?)root["/ParentTreeNextKey"] ?? 0, checked(_parents.Keys.DefaultIfEmpty(-1).Max() + 1));
        // Even orphaned keys may still be referenced by other pages or annotations.
        foreach (var pair in objects)
        {
            token.ThrowIfCancellationRequested();
            var dict = (pair.Value?["value"] as JsonObject) ?? pair.Value?["stream"]?["dict"] as JsonObject;
            foreach (string name in KeyNames)
                if (dict?[name] is JsonValue key && key.TryGetValue<int>(out var used)) _nextKey = Math.Max(_nextKey, checked(used + 1));
        }
    }

    private bool AddWidgets(string catalogId, string rootId, JsonArray pages)
    {
        IndexTree(rootId);
        var catalog = Dictionary(catalogId);
        var fields = new HashSet<string>();
        if (Resolve(catalog["/AcroForm"]) is JsonObject form) IndexFields(form["/Fields"], fields, new(), 0);
        bool found = false;
        var additions = new Dictionary<string, List<string>>();
        foreach (var pageInfo in pages)
        {
            token.ThrowIfCancellationRequested();
            string pageId = (string)pageInfo!["object"]!;
            if (Resolve(Dictionary(pageId)["/Annots"]) is not JsonArray annotations) continue;
            foreach (var item in annotations)
            {
                if (Resolve(item) is not JsonObject widget || (string?)widget["/Subtype"] != "/Widget") continue;
                string id = Reference(item) ?? throw new InvalidDataException("Campo sem referência indireta.");
                if (!fields.Contains(id)) continue;
                found = true;
                if (!_owners.TryGetValue(id, out var owner))
                {
                    var parent = _sections.GetValueOrDefault(pageId) ?? _document ?? rootId;
                    owner = Reserve();
                    var tag = new JsonObject { ["/Type"] = "/StructElem", ["/S"] = "/Form", ["/P"] = parent, ["/Pg"] = pageId,
                        ["/K"] = new JsonObject { ["/Type"] = "/OBJR", ["/Obj"] = id, ["/Pg"] = pageId } };
                    if (FieldLabel(widget) is { } label) tag["/Alt"] = label.DeepClone();
                    Put(owner, tag);
                    if (!additions.TryGetValue(parent, out var children)) additions[parent] = children = [];
                    children.Add(owner);
                    _owners.Add(id, owner);
                }
                int? prior = (int?)widget["/StructParent"];
                if (prior.HasValue && _parents.TryGetValue(prior.Value, out var mapped) && Reference(mapped) == owner) continue;
                int key = checked(_nextKey++);
                _parents[key] = JsonValue.Create(owner);
                widget["/StructParent"] = key;
                Put(id, widget);
            }
        }
        if (!found) throw new InvalidOperationException("Nenhum campo de formulário encontrado.");
        var mark = Resolve(catalog["/MarkInfo"])?.DeepClone().AsObject() ?? new();
        if (_updates.Count == 0 && (bool?)mark["/Marked"] == true) return false;
        FinishTree(catalogId, rootId, additions);
        return true;
    }

    private void FinishTree(string catalogId, string rootId, Dictionary<string, List<string>> additions)
    {
        foreach (var (parent, children) in additions)
        {
            var container = Dictionary(parent);
            var kids = new JsonArray();
            if (Resolve(container["/K"]) is JsonArray siblings) kids = siblings.DeepClone().AsArray();
            else if (container["/K"] is { } old) kids.Add(old.DeepClone());
            foreach (string child in children) kids.Add(child);
            container["/K"] = kids;
            Put(parent, container);
        }
        var nums = new JsonArray();
        foreach (var (key, value) in _parents) { nums.Add(key); nums.Add(value?.DeepClone()); }
        var tree = Reserve();
        Put(tree, new JsonObject { ["/Nums"] = nums });
        var root = Dictionary(rootId);
        root["/ParentTree"] = tree;
        root["/ParentTreeNextKey"] = _nextKey;
        Put(rootId, root);
        var catalog = Dictionary(catalogId);
        var mark = Resolve(catalog["/MarkInfo"])?.DeepClone().AsObject() ?? new();
        mark["/Marked"] = true;
        catalog["/MarkInfo"] = mark;
        Put(catalogId, catalog);
    }

    private static readonly string[] KeyNames = ["/StructParent", "/StructParents"];

    private void IndexFields(JsonNode? nodes, HashSet<string> widgets, HashSet<string> seen, int depth)
    {
        token.ThrowIfCancellationRequested();
        if (depth > 256) throw new InvalidDataException("Hierarquia de campos muito profunda.");
        if (Resolve(nodes) is not JsonArray children) return;
        foreach (var item in children)
        {
            if (Reference(item) is not { } id || !seen.Add(id)) continue;
            var field = Dictionary(id);
            if ((string?)field["/Subtype"] == "/Widget") widgets.Add(id);
            IndexFields(field["/Kids"], widgets, seen, depth + 1);
        }
    }

    private JsonNode? FieldLabel(JsonObject widget)
    {
        JsonNode? name = null;
        var seen = new HashSet<string>();
        for (JsonObject? field = widget; field is not null;)
        {
            if (Resolve(field["/TU"]) is JsonValue tooltip && (string?)tooltip is not ("" or "u:" or "b:")) return tooltip;
            name ??= Resolve(field["/T"]);
            var next = Reference(field["/Parent"]);
            field = next is not null && seen.Add(next) ? Dictionary(next) : null;
        }
        return name;
    }

    private void ReadNumberTree(JsonNode? node, HashSet<string> seen, int depth)
    {
        token.ThrowIfCancellationRequested();
        if (node is null) return;
        if (depth > 128 || Reference(node) is { } id && !seen.Add(id)) throw new InvalidDataException("Árvore de pais inválida.");
        var branch = Resolve(node)?.AsObject() ?? throw new InvalidDataException("Nó de pais ausente.");
        if (branch.ContainsKey("/Nums"))
        {
            var nums = Resolve(branch["/Nums"]) as JsonArray ?? throw new InvalidDataException("Lista de chaves de estrutura inválida.");
            if (nums.Count % 2 != 0) throw new InvalidDataException("Chave de estrutura sem valor.");
            for (int i = 0; i < nums.Count; i += 2)
                if (!_parents.TryAdd((int)nums[i]!, nums[i + 1])) throw new InvalidDataException("Chave de estrutura duplicada.");
        }
        if (branch.ContainsKey("/Kids"))
        {
            var kids = Resolve(branch["/Kids"]) as JsonArray ?? throw new InvalidDataException("Ramos da árvore de pais inválidos.");
            foreach (var child in kids) ReadNumberTree(child, seen, depth + 1);
        }
    }

    private void IndexStructure(JsonNode? node, string parent, string? page, HashSet<string> seen, int depth)
    {
        token.ThrowIfCancellationRequested();
        if (depth > 512) throw new InvalidDataException("Estrutura de leitura muito profunda.");
        var id = Reference(node);
        if (id is not null && !seen.Add(id)) throw new InvalidDataException("Referência repetida na árvore de leitura.");
        if (Resolve(node) is JsonArray kids)
        {
            foreach (var child in kids) IndexStructure(child, parent, page, seen, depth + 1);
        }
        else if (Resolve(node) is JsonObject dict)
        {
            if ((string?)dict["/Type"] == "/OBJR" && Reference(dict["/Obj"]) is { } annotation)
            {
                if (!_owners.TryAdd(annotation, parent)) throw new InvalidDataException("Uma anotação pertence a mais de uma tag.");
            }
            else if (dict["/S"] is JsonValue role && id is not null)
            {
                page = Reference(dict["/Pg"]) ?? page;
                if ((string?)role == "/Document") _document ??= id;
                if (page is not null && (string?)role is "/Sect" or "/Part") _sections.TryAdd(page, id);
                IndexStructure(dict["/K"], id, page, seen, depth + 1);
            }
        }
    }
}
