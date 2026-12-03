using System.Text.Json;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Compliance;

public sealed class StructureClassMap
{
    public sealed record Entry(string Name, string Attributes, int Uses, bool OnSelectedTag);
    public sealed record Change(string? Original, string Name, string Attributes, bool Remove, bool OnSelectedTag);
    private sealed record Element(JsonObject Dictionary, string Owner, bool Selected);
    private readonly QpdfInventory _pdf;
    private readonly JsonObject _root, _classes;
    private readonly string _rootOwner;
    private readonly string? _selectedTag;
    private readonly List<Element> _elements = [];
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    public IReadOnlyList<Entry> Entries { get; }
    public bool HasSelectedTag => _elements.Any(e => e.Selected);

    internal StructureClassMap(string path, string? selected, CancellationToken token)
    {
        _pdf = QpdfInventory.Read(path,token);
        _selectedTag = selected;
        var catalog = _pdf.Dictionary(_pdf.CatalogId);
        _rootOwner = QpdfInventory.Reference(catalog["/StructTreeRoot"]) ?? _pdf.CatalogId;
        _root = _pdf.Resolve(catalog["/StructTreeRoot"]) as JsonObject ??
            throw new InvalidDataException("Marque o documento antes de editar as classes.");
        _classes = _root["/ClassMap"] is null ? new JsonObject() :
            _pdf.Resolve(_root["/ClassMap"])?.AsObject() ?? throw new InvalidDataException("Mapa de classes ilegível.");
        var todo = new Stack<(JsonNode? Kid, string Owner)>();
        todo.Push((_root["/K"], _rootOwner));
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (todo.TryPop(out var next))
        {
            token.ThrowIfCancellationRequested();
            var (node, owner) = next;
            var id = QpdfInventory.Reference(node);
            if (id != null)
            {
                if (!visited.Add(id)) continue;
                node = _pdf.Resolve(node);
                owner = id;
            }
            if (node is JsonArray kids)
                foreach (var kid in kids) todo.Push((kid, owner));
            if (node is not JsonObject tag || !tag.ContainsKey("/S")) continue;
            _elements.Add(new(tag,owner,selected != null && id == selected));
            todo.Push((tag["/K"],owner));
        }
        var uses = new Dictionary<string,int>(StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in _elements)
            foreach (var name in ClassNames(element.Dictionary).Distinct(StringComparer.Ordinal))
            {
                uses[name] = uses.GetValueOrDefault(name) + 1;
                if (element.Selected) assigned.Add(name);
            }
        Entries = _classes.Select(p => new Entry(p.Key[1..], AttributeText(p.Value), uses.GetValueOrDefault(p.Key), assigned.Contains(p.Key)))
            .OrderBy(e => e.Name,StringComparer.Ordinal).ToArray();
    }

    // Resolve attribute dictionaries for editing, but leave embedded resources as references.
    private string AttributeText(JsonNode? raw)
    {
        JsonNode? value = _pdf.Resolve(raw) ?? raw;
        if (value is JsonArray list)
            value = new JsonArray(list.Select(v => (_pdf.Resolve(v) ?? v)?.DeepClone()).ToArray());
        return value?.ToJsonString(Indented) ?? "null";
    }

    private static string? Name(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<string>(out var name) && name.StartsWith('/') ? name : null;

    private IEnumerable<string> ClassNames(JsonObject tag)
    {
        var value = _pdf.Resolve(tag["/C"]);
        if (value is JsonArray list)
        {
            foreach (var item in list)
                if (Name(_pdf.Resolve(item)) is { } name) yield return name;
        }
        else if (Name(value) is { } name) yield return name;
    }

    private JsonNode ParseAttributes(string text)
    {
        var value = JsonNode.Parse(text) ?? throw new InvalidDataException("Informe os atributos da classe.");
        JsonObject? Attribute(JsonNode? node) => QpdfInventory.Reference(node) is { } id
            ? (_pdf.Entry(id)["value"] ?? _pdf.Entry(id)["stream"]?["dict"]) as JsonObject : node as JsonObject;
        foreach (var part in value is JsonArray list ? list.AsEnumerable() : [value])
            if (Attribute(part) is not { } dictionary || Name(_pdf.Resolve(dictionary["/O"])) == null)
                throw new InvalidDataException("Cada dicionário precisa de um proprietário, como /Layout na chave /O.");
        if (value is JsonArray { Count: 0 }) throw new InvalidDataException("Inclua pelo menos um dicionário de atributos.");
        void Check(JsonNode? node)
        {
            if (node is JsonObject obj)
                foreach (var (key, item) in obj)
                {
                    if (!key.StartsWith('/') || key.Length == 1) throw new InvalidDataException("As chaves PDF começam com /.");
                    Check(item);
                }
            if (node is JsonArray arr) foreach (var item in arr) Check(item);
            if (node is not JsonValue v || !v.TryGetValue<string>(out var s)) return;
            if (s.StartsWith('/') || s.StartsWith("u:",StringComparison.Ordinal)) return;
            if (s.StartsWith("b:",StringComparison.Ordinal) && s.Length % 2 == 0 && s.Skip(2).All(Uri.IsHexDigit)) return;
            if (QpdfInventory.Reference(node) is { } id && _pdf.Objects.ContainsKey("obj:" + id)) return;
            throw new InvalidDataException("Use /Nome para nomes PDF ou u: antes de um texto.");
        }
        Check(value);
        return value;
    }

    public void Validate(Change change)
    {
        if (change.Original != null && !_classes.ContainsKey("/" + change.Original))
            throw new InvalidDataException("A classe selecionada não está no documento.");
        if (change.Remove)
        {
            if (change.Original == null) throw new InvalidDataException("Selecione a classe a excluir.");
            return;
        }
        if (string.IsNullOrWhiteSpace(change.Name) || change.Name.Contains('\0')) throw new InvalidDataException("Informe um nome para a classe.");
        if (change.Name != change.Original && _classes.ContainsKey("/" + change.Name)) throw new InvalidDataException("Já existe uma classe com esse nome.");
        if (change.Original != null && change.Name != change.Original && _elements.Any(e => ClassNames(e.Dictionary).Contains("/" + change.Name)))
            throw new InvalidDataException("Esse nome já é usado por uma tag do documento.");
        if (change.Attributes != Entries.FirstOrDefault(e => e.Name == change.Original)?.Attributes) ParseAttributes(change.Attributes);
    }

    internal bool Write(string source, string destination, Change change, CancellationToken token)
    {
        if (!string.Equals(source, _pdf.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A revisão mudou. Abra o mapa de classes novamente.");
        return new StructureClassMap(source,_selectedTag,token).WriteChange(destination,change,token);
    }
    private bool WriteChange(string destination, Change change, CancellationToken token)
    {
        Validate(change);
        var previous = Entries.FirstOrDefault(e => e.Name == change.Original);
        string newKey = "/" + change.Name;
        string? oldKey = previous == null ? null : "/" + previous.Name;
        bool editAttributes = previous?.Attributes != change.Attributes;
        bool editMap = change.Remove || oldKey != newKey || editAttributes;
        if (!editMap && previous?.OnSelectedTag == change.OnSelectedTag) return false;
        var support = SuporteDeGravacao.AvaliarArquivo(_pdf.Path);
        if (support.Recusa is RecusaDeGravacao.Assinado or RecusaDeGravacao.Criptografado)
            throw new InvalidOperationException(support.Mensagem);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (editMap)
        {
            var map = _classes.DeepClone().AsObject();
            var original = oldKey == null ? null : map[oldKey]?.DeepClone();
            if (oldKey != null) map.Remove(oldKey);
            if (!change.Remove)
            {
                var value = editAttributes ? ParseAttributes(change.Attributes) : original;
                if (editAttributes && value is JsonArray updated && _pdf.Resolve(original) is JsonArray prior)
                {
                    foreach (var reference in prior.Where(p => QpdfInventory.Reference(p) != null))
                        for (int i = 0; i < updated.Count; i++)
                            if (JsonNode.DeepEquals(updated[i],_pdf.Resolve(reference))) updated[i] = reference!.DeepClone();
                }
                map[newKey] = value;
            }
            _root["/ClassMap"] = map;
            changed.Add(_rootOwner);
        }
        foreach (var e in _elements)
        {
            token.ThrowIfCancellationRequested();
            bool remove = change.Remove || e.Selected && !change.OnSelectedTag;
            var current = _pdf.Resolve(e.Dictionary["/C"]);
            var names = current is JsonArray arr ? arr.DeepClone().AsArray() : new JsonArray(current?.DeepClone());
            if (current == null) names.Clear();
            bool edited = false, attached = false;
            for (int i = 0; i < names.Count; i++)
            {
                var name = Name(_pdf.Resolve(names[i]));
                if (name == null) continue;
                if (name == newKey) attached = true;
                if (name != (oldKey ?? newKey)) continue;
                if (remove)
                {
                    names.RemoveAt(i);
                    if (i < names.Count && _pdf.Resolve(names[i]) is JsonValue rev && rev.TryGetValue<int>(out _)) names.RemoveAt(i);
                    i--; edited = true;
                }
                else
                {
                    if (newKey != name) { names[i] = newKey; attached = edited = true; }
                    if (editAttributes && !_pdf.Pdf2)
                    {
                        var revision = _pdf.Resolve(e.Dictionary["/R"])?.GetValue<int>() ?? 0;
                        bool hasRevision = i + 1 < names.Count && _pdf.Resolve(names[i+1]) is JsonValue number && number.TryGetValue<int>(out _);
                        if (hasRevision) { names[++i] = revision; edited = true; }
                        else if (revision != 0) { names.Insert(++i,revision); edited = true; }
                    }
                }
            }
            if (e.Selected && !remove && !attached)
            {
                names.Add(newKey);
                if (!_pdf.Pdf2 && _pdf.Resolve(e.Dictionary["/R"]) is JsonValue r && r.TryGetValue<int>(out var revision) && revision > 0)
                    names.Add(revision);
                edited = true;
            }
            if (!edited) continue;
            if (names.Count == 0) e.Dictionary.Remove("/C");
            else e.Dictionary["/C"] = names.Count == 1 ? names[0]?.DeepClone() : names;
            changed.Add(e.Owner);
        }
        var update = new PdfCatalogUpdate(_pdf.Path,token);
        foreach (var id in changed) update.SetValue(id,_pdf.Entry(id)["value"]!.DeepClone());
        update.Write(Path.GetDirectoryName(destination)!,destination,"1.4");
        return true;
    }
}
