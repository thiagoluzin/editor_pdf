using PDFStudio.Security;
using System.Text.Json.Nodes;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using Inventory = PDFStudio.Core.Editing.QpdfInventory;

namespace PDFStudio.Core.Editing;

internal sealed partial class CombinedReadingOrder
{
    internal sealed record Input(string Path, string MergePath, IReadOnlyList<int> Pages, bool Tagged);


    private readonly Inventory _output;
    private readonly CancellationToken _token;
    private readonly JsonObject _patch = new(), _roles = new(), _classes = new();
    private readonly JsonArray _parts = [], _parents = [], _namespaces = [];
    private readonly JsonObject _rootArrays = new();
    private readonly SortedDictionary<string, string> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _parentKeys = [];
    private readonly string _marker;
    private readonly string _root, _document;
    private int _maximum;
    private bool _suspects, _userProperties, _requiresPdf2;
    private bool _allMarked = true;
    private JsonNode? _language;

    private CombinedReadingOrder(Inventory output, string marker, CancellationToken token)
    {
        _output = output;
        _token = token;
        _marker = marker;
        _maximum = output.Maximum;
        _root = Reserve();
        _document = Reserve();
    }

    // Attach identity only to private inputs. Two visually identical annotations or Form XObjects
    // may belong to different tags even at exactly the same coordinates.
    internal static Input Prepare(string source, IReadOnlyList<int>? selection, DirectoryInfo folder, string marker, int index, CancellationToken token)
    {
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        var input = new Input(source, source, selection ?? Enumerable.Range(1, pdf.NumberOfPages).ToArray(),
            PdfTokenNavigator.Has(pdf.Structure.Catalog.CatalogDictionary, "StructTreeRoot"));
        if (!input.Tagged) return input;
        var inventory = Inventory.Read(source, token);
        var patch = new JsonObject();
        foreach (var (key, entry) in inventory.Objects)
        {
            token.ThrowIfCancellationRequested();
            if (!key.StartsWith("obj:", StringComparison.Ordinal) ||
                (entry?["value"] ?? entry?["stream"]?["dict"]) is not JsonObject dict ||
                (string?)dict["/Type"] == "/Page" || !(dict.ContainsKey("/StructParents") || dict.ContainsKey("/StructParent"))) continue;
            var updated = entry!.DeepClone();
            (updated["value"] ?? updated["stream"]!["dict"])![marker] = $"u:{index}:{key[4..]}";
            patch[key] = updated;
        }
        if (patch.Count == 0) return input;
        var marked = folder.CreateSubdirectory("identificados");
        string destination = Path.Combine(marked.FullName, Path.GetFileName(source));
        WritePatch(source, destination, Path.Combine(marked.FullName, "marcas.json"), patch, token);
        return input with { MergePath = destination };
    }

    internal static string Restore(IReadOnlyList<Input> inputs, string path, DirectoryInfo folder, string marker, CancellationToken token)
    {
        CombinedReadingOrder? merger = null;
        int offset = 0;
        for (int index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            token.ThrowIfCancellationRequested();
            var pages = input.Pages;
            if (input.Tagged)
            {
                merger ??= new(Inventory.Read(path, token), marker, token);
                var source = Inventory.Read(input.Path, token);
                merger._requiresPdf2 |= source.Pdf2;
                var pageMap = pages.Select((n, i) => (Old: source.Pages[n - 1], New: merger._output.Pages[offset + i]))
                    .ToDictionary(pair => pair.Old, pair => pair.New);
                new Import(merger, source, pageMap, index).Append();
            }
            offset += pages.Count;
        }
        if (merger is null) return path;
        if (inputs.Any(input => !input.Tagged && input.Pages.Count > 0)) merger._allMarked = false;
        return merger.Write(folder);
    }

    private static InvalidDataException Invalid(string reason) => new($"Não foi possível preservar a ordem de leitura: {reason}.");
    private static string? Reference(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var id) && id.Length > 4 && char.IsAsciiDigit(id[0]) &&
        id.EndsWith(" R", StringComparison.Ordinal) ? id : null;
    private string Reserve() => FormattableString.Invariant($"{checked(++_maximum)} 0 R");
    private void Put(string id, JsonNode value) => _patch["obj:" + id] = new JsonObject { ["value"] = value };

    private JsonObject Edit(string id)
    {
        var key = "obj:" + id;
        _patch[key] ??= _output.Entry(id).DeepClone();
        var entry = _patch[key]!;
        return (entry["value"] ?? entry["stream"]!["dict"])!.AsObject();
    }

    private void Bind(string owner, string tag, int? mcid)
    {
        string key = mcid.HasValue ? "/StructParents" : "/StructParent";
        if (!_parentKeys.TryGetValue(owner, out int index))
        {
            index = _parents.Count / 2;
            _parentKeys.Add(owner, index);
            Edit(owner)[key] = index;
            _parents.Add(index);
            _parents.Add(mcid.HasValue ? new JsonArray() : JsonValue.Create(tag));
        }
        if (mcid is { } n && _parents[index * 2 + 1] is JsonArray slots)
        {
            while (slots.Count <= n) slots.Add((JsonNode?)null);
            if (slots[n] is not null && (string?)slots[n] != tag) throw Invalid("conteúdo com dois pais");
            slots[n] = tag;
        }
        else if (mcid.HasValue || (string?)_parents[index * 2 + 1] != tag) throw Invalid("objeto com dois pais");
    }

    private string Write(DirectoryInfo folder)
    {
        foreach (var (key, entry) in _output.Objects)
            if (key.StartsWith("obj:", StringComparison.Ordinal) &&
                (entry?["value"] ?? entry?["stream"]?["dict"]) is JsonObject dict && dict.ContainsKey(_marker))
                Edit(key[4..]).Remove(_marker);
        var catalog = Edit(_output.CatalogId);
        if (_parts.Count == 0)
        {
            catalog.Remove("/StructTreeRoot");
            catalog.Remove("/MarkInfo");
        }
        else BuildRoot(catalog);
        string result = Path.Combine(folder.FullName, "acessivel.pdf");
        WritePatch(_output.Path, result, Path.Combine(folder.FullName, "estrutura.json"), _patch, _token,
            _requiresPdf2 || _namespaces.Count > 0 ? "2.0" : "1.7");
        return result;
    }

    private void BuildRoot(JsonObject catalog)
    {
        Put(_document, new JsonObject { ["/Type"] = "/StructElem", ["/S"] = "/Document", ["/P"] = _root, ["/K"] = _parts });
        var root = new JsonObject { ["/Type"] = "/StructTreeRoot", ["/K"] = _document, ["/ParentTreeNextKey"] = _parents.Count / 2,
            ["/ParentTree"] = new JsonObject { ["/Nums"] = _parents } };
        if (_roles.Count > 0) root["/RoleMap"] = _roles;
        if (_classes.Count > 0) root["/ClassMap"] = _classes;
        if (_namespaces.Count > 0) root["/Namespaces"] = _namespaces;
        foreach (var (name, array) in _rootArrays) root[name] = array!.DeepClone();
        if (_ids.Count > 0)
        {
            var names = new JsonArray();
            foreach (var pair in _ids) { names.Add("b:" + pair.Key); names.Add(pair.Value); }
            root["/IDTree"] = new JsonObject { ["/Names"] = names };
        }
        Put(_root, root);
        catalog["/StructTreeRoot"] = _root;
        if (catalog["/Lang"] is null && _language is not null) catalog["/Lang"] = _language.DeepClone();
        catalog["/MarkInfo"] = new JsonObject { ["/Marked"] = _allMarked, ["/Suspects"] = _suspects, ["/UserProperties"] = _userProperties };
    }

    private static void WritePatch(string source, string destination, string path, JsonObject patch, CancellationToken token, string? version = null)
    {
        File.WriteAllText(path, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, patch) }.ToJsonString());
        var args = new List<string> { "--warning-exit-0", source, "--update-from-json=" + path };
        if (version is not null) args.Add("--min-version=" + version);
        args.Add(destination);
        var save = new QpdfTool().Run(args, token);
        if (!save.Success) throw Invalid(save.StandardError);
    }
}
