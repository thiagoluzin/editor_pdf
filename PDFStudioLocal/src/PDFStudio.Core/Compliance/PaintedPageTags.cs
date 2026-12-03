using PDFStudio.Security;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Compliance;

internal sealed class PaintedPageTags(JsonObject objects, int maximum, PdfDocument pdf, DirectoryInfo work, CancellationToken token)
{
    private readonly JsonObject _updates = new();
    private readonly JsonArray _parentNumbers = [];
    private readonly HashSet<string> _activeForms = [];
    private int _last = maximum;
    private int _parentKey;
    private string Reserve() => FormattableString.Invariant($"{checked(++_last)} 0 R");
    private JsonNode Object(string id) => objects["obj:" + id] ?? throw new InvalidDataException($"Objeto {id} ausente.");
    private JsonNode? Resolve(JsonNode? node) => node is JsonValue text && text.TryGetValue<string>(out var id) &&
        id.EndsWith(" R", StringComparison.Ordinal) ? Object(id)["value"] : node;
    private void Define(string id, JsonObject value) => _updates["obj:" + id] = new JsonObject { ["value"] = value };

    public static void Apply(string input, string output, CancellationToken token)
    {
        var qpdf = new QpdfTool();
        var inventory = qpdf.Run(["--json", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", input], token);
        if (!inventory.Success) throw new InvalidDataException(inventory.StandardError);
        var index = JsonNode.Parse(inventory.StandardOutput)!;
        var header = index["qpdf"]![0]!;
        var objects = index["qpdf"]![1]!.AsObject();
        using var sourceStream = File.OpenRead(input);
        using var pdf = PdfDocument.Open(sourceStream, PdfReadOptions.Create());
        var work = Directory.CreateTempSubdirectory("pdfstudio-tag-streams-");
        try
        {
            var tags = new PaintedPageTags(objects, (int)header["maxobjectid"]!, pdf, work, token);
            var root = (string)objects["trailer"]!["value"]!["/Root"]!;
            tags.TagDocument(root, index["pages"]!.AsArray());
            var patch = Path.Combine(work.FullName, "estrutura.json");
            var data = new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, tags._updates) };
            File.WriteAllText(patch, data.ToJsonString());
            var saved = qpdf.Run([input, "--update-from-json=" + patch, "--min-version=1.7", output], token);
            if (!saved.Success) throw new IOException(saved.StandardError);
        }
        finally { work.Delete(true); }
    }

    private void TagDocument(string catalogId, JsonArray pages)
    {
        var catalog = Object(catalogId)["value"]!.DeepClone().AsObject();
        if (catalog["/StructTreeRoot"] is not null)
            throw new InvalidDataException("O documento já tem uma árvore de tags. Use o painel para revisar as tags existentes.");
        string root = Reserve(), document = Reserve(), tree = Reserve();
        var sections = new JsonArray();
        foreach (var info in pages)
        {
            token.ThrowIfCancellationRequested();
            var pageId = (string)info!["object"]!;
            var page = Object(pageId)["value"]!.DeepClone().AsObject();
            string section = Reserve();
            var children = new JsonArray();
            var resources = Resources(page);
            using var content = new MemoryStream();
            if (Resolve(page["/Contents"]) is JsonArray streams)
                foreach (var stream in streams) { content.Write(Decoded((string)stream!)); content.WriteByte(10); }
            else if (page["/Contents"] is JsonValue stream) content.Write(Decoded((string)stream!));
            string contentId = Reserve();
            var marked = Mark(content.ToArray(), pageId, section, children, resources, page, null);
            Stream(contentId, new JsonObject(), marked);
            page["/Contents"] = contentId;
            page["/Resources"] = resources;
            if (Resolve(page["/Annots"]) is JsonArray annotations)
            {
                foreach (var item in annotations)
                {
                    if (item is not JsonValue reference || !reference.TryGetValue<string>(out var id)) continue;
                    var annotation = Object(id)["value"]!.DeepClone().AsObject();
                    var role = (string?)annotation["/Subtype"] switch { "/Widget" => "Form", "/Link" => "Link", "/Popup" => null, _ => "Annot" };
                    if (role is null) continue;
                    var obj = new JsonObject { ["/Type"] = "/OBJR", ["/Obj"] = id, ["/Pg"] = pageId };
                    var tag = Element(role, section, pageId, obj);
                    children.Add(tag);
                    annotation["/StructParent"] = ParentEntry(JsonValue.Create(tag)!);
                    Define(id, annotation);
                }
            }
            sections.Add(section);
            Define(section, new() { ["/Type"] = "/StructElem", ["/S"] = "/Sect", ["/P"] = document, ["/Pg"] = pageId, ["/K"] = children });
            Define(pageId, page);
        }
        Define(document, new() { ["/Type"] = "/StructElem", ["/S"] = "/Document", ["/P"] = root, ["/K"] = sections });
        Define(tree, new() { ["/Nums"] = _parentNumbers });
        Define(root, new() { ["/Type"] = "/StructTreeRoot", ["/K"] = document, ["/ParentTree"] = tree, ["/ParentTreeNextKey"] = _parentKey });
        var mark = Resolve(catalog["/MarkInfo"])?.DeepClone().AsObject() ?? new();
        mark["/Marked"] = true;
        catalog["/MarkInfo"] = mark;
        catalog["/StructTreeRoot"] = root;
        Define(catalogId, catalog);
    }

    private JsonObject Resources(JsonObject page)
    {
        var owner = page;
        var seen = new HashSet<string>();
        while (owner["/Resources"] is null && owner["/Parent"] is JsonValue parent)
        {
            var id = (string)parent!;
            if (!seen.Add(id)) throw new InvalidDataException("Ciclo nos recursos herdados da página.");
            owner = Object(id)["value"]!.AsObject();
        }
        return Resolve(owner["/Resources"])?.DeepClone().AsObject() ?? new();
    }

    private byte[] Mark(byte[] bytes, string page, string section, JsonArray children,
        JsonObject resources, JsonObject owner, string? form)
    {
        var parents = new JsonArray();
        using var output = new MemoryStream();
        int cursor = 0;
        foreach (var range in TagContentRanges.Read(bytes, token))
        {
            if (range.Start < cursor || range.End > bytes.Length) throw new InvalidDataException("Sobreposição de operações de pintura no PDF.");
            output.Write(bytes.AsSpan(cursor, range.Start - cursor));
            cursor = range.End;
            if (range.XObject is { } name && Resolve(resources["/XObject"]) is JsonObject xobjects &&
                xobjects[name] is JsonValue reference && (string)reference! is { } source &&
                Object(source)["stream"]?["dict"] is JsonObject dict && (string?)dict["/Subtype"] == "/Form")
            {
                if (_activeForms.Count >= 64 || !_activeForms.Add(source)) throw new InvalidDataException("Ciclo nos objetos gráficos.");
                try
                {
                    var copy = Reserve();
                    var cloned = dict.DeepClone().AsObject();
                    var inner = Resolve(cloned["/Resources"])?.DeepClone().AsObject() ?? resources.DeepClone().AsObject();
                    var body = Mark(Decoded(source), page, section, children, inner, cloned, copy);
                    cloned["/Resources"] = inner;
                    Stream(copy, cloned, body);
                    var names = xobjects.DeepClone().AsObject();
                    var privateName = "/PSTag" + copy.Split(' ')[0];
                    while (names.ContainsKey(privateName)) privateName += "_";
                    names[privateName] = copy;
                    resources["/XObject"] = names;
                    Write(privateName + " Do\n");
                }
                finally { _activeForms.Remove(source); }
                continue;
            }
            int mcid = parents.Count;
            JsonNode content = form is null ? JsonValue.Create(mcid)! :
                new JsonObject { ["/Type"] = "/MCR", ["/Pg"] = page, ["/Stm"] = form, ["/MCID"] = mcid };
            var element = Element(range.Role, section, page, content);
            children.Add(element);
            parents.Add(element);
            Write(FormattableString.Invariant($"\n/{range.Role} << /MCID {mcid} >> BDC\n"));
            output.Write(bytes.AsSpan(range.Start, range.End - range.Start));
            Write("\nEMC\n");
        }
        output.Write(bytes.AsSpan(cursor));
        if (parents.Count > 0) owner["/StructParents"] = ParentEntry(parents);
        return output.ToArray();

        void Write(string value) => output.Write(Encoding.ASCII.GetBytes(value));
    }

    private int ParentEntry(JsonNode value)
    {
        int id = _parentKey++;
        _parentNumbers.Add(id);
        _parentNumbers.Add(value);
        return id;
    }

    private string Element(string role, string parent, string page, JsonNode content)
    {
        var id = Reserve();
        Define(id, new() { ["/Type"] = "/StructElem", ["/S"] = "/" + role, ["/P"] = parent, ["/Pg"] = page, ["/K"] = content });
        return id;
    }

    private byte[] Decoded(string id)
    {
        var parts = id.Split(' ');
        if (PdfTokenNavigator.ResolveById(pdf, long.Parse(parts[0], CultureInfo.InvariantCulture),
            int.Parse(parts[1], CultureInfo.InvariantCulture)) is not StreamToken stream)
            throw new InvalidDataException("Fluxo de conteúdo ausente.");
        if (!PdfStreamDecoder.TryDecode(pdf, stream, out var bytes, out var error)) throw new InvalidDataException(error);
        return bytes;
    }

    private void Stream(string id, JsonObject dict, byte[] bytes)
    {
        foreach (var key in new[] { "/Length", "/Filter", "/DecodeParms", "/F", "/FFilter", "/FDecodeParms" }) dict.Remove(key);
        var file = Path.Combine(work.FullName, id.Split(' ')[0] + ".bin");
        File.WriteAllBytes(file, bytes);
        _updates["obj:" + id] = new JsonObject { ["stream"] = new JsonObject { ["dict"] = dict, ["datafile"] = file } };
    }
}
