using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

public sealed record CommentLayer(int Index, ModelBounds Bounds, string Label, bool Movable, int OwnerIndex, bool IsStamp);
public readonly record struct CommentTransform(double X,double Y,double Degrees)
{
    public CommentTransform Offset(double dx,double dy) => this with { X=X+dx, Y=Y+dy };
}

public sealed partial class CommentPlacement
{
    private readonly QpdfInventory _pdf;
    private readonly PageModel _page;
    private readonly JsonArray _annotations;
    private readonly JsonObject _originalPage;
    private readonly List<CommentLayer> _layers = [];
    public IReadOnlyList<CommentLayer> Layers => _layers;
    public double Width => _page.WidthPt;
    public double Height => _page.HeightPt;

    public CommentPlacement(string source, PageModel page, CancellationToken token)
    {
        _pdf = QpdfInventory.Read(source,token);
        _page = page;
        _originalPage = _pdf.Dictionary(_pdf.Pages[page.PageIndex]);
        _annotations = _pdf.Resolve(_originalPage["/Annots"])?.AsArray() ?? [];
        if (!page.DisplayToPage.TryInvert(out var display)) throw new InvalidDataException("Página com geometria inválida.");
        var indices = new Dictionary<string,int>();
        for (int i = 0; i < _annotations.Count; i++)
            if (QpdfInventory.Reference(_annotations[i]) is { } id) indices.TryAdd(id,i);

        int FindOwner(int index,JsonObject annotation)
        {
            var visited = new HashSet<int>();
            while (visited.Add(index) && (((int?)_pdf.Resolve(annotation["/F"]) ?? 0) & (64|128)) == 0)
            {
                if (annotation["/IRT"] == null) return index;
                if (QpdfInventory.Reference(annotation["/IRT"]) is not { } parent || !indices.TryGetValue(parent,out index) ||
                    _pdf.Resolve(_annotations[index]) is not JsonObject parentAnnotation) break;
                annotation = parentAnnotation;
            }
            return -1;
        }
        for (int i = 0; i < _annotations.Count; i++)
        {
            if (_pdf.Resolve(_annotations[i]) is not JsonObject dict || Rect(dict) is not { IsEmpty: false } box) continue;
            int flags = (int?)_pdf.Resolve(dict["/F"]) ?? 0;
            if ((flags & (2|32)) != 0 || (string?)dict["/Subtype"] == "/Popup") continue;
            string type = ((string?)dict["/Subtype"] ?? "").TrimStart('/');
            bool markup = type is "Text" or "FreeText" or "Stamp" or "Square" or "Circle" or "Line" or "Polygon" or "PolyLine" or
                "Highlight" or "Underline" or "Squiggly" or "StrikeOut" or "Ink" or "Caret" or "FileAttachment" or "Sound";
            string text = (string?)_pdf.Resolve(dict["/Contents"]) ?? "";
            var label = PdfAnnotationItem.DescribeType(type);
            if (text.StartsWith("u:",StringComparison.Ordinal) && text.Length > 2) label += " · " + text[2..];
            int owner = FindOwner(i,dict);
            _layers.Add(new(i,display.TransformBounds(box),label,markup && owner == i,owner,type == "Stamp"));
        }
    }

    private ModelBounds? Rect(JsonObject dict) => _pdf.Resolve(dict["/Rect"]) is JsonArray { Count: 4 } rect ?
        ModelBounds.FromEdges(N(rect[0]), N(rect[1]), N(rect[2]), N(rect[3])) : null;
    private double N(JsonNode? n)
    {
        if (_pdf.Resolve(n) is JsonValue value)
        {
            if (value.TryGetValue<double>(out var number) && double.IsFinite(number)) return number;
            if (value.TryGetValue<int>(out var integer)) return integer;
        }
        throw new InvalidDataException("Valor numérico inválido no comentário.");
    }

    // Render the paper once and each comment on a transparent page with its original appearance and resources.
    public void WritePreview(string destination, CancellationToken token)
    {
        var patch = new JsonObject();
        var kids = new JsonArray();
        var catalog = _pdf.Dictionary(_pdf.CatalogId).DeepClone().AsObject();
        int number = _pdf.Maximum;
        string Reserve() => FormattableString.Invariant($"{checked(++number)} 0 R");
        string tree = Reserve();
        var layerIndices = _layers.Select(l => l.Index).ToHashSet();
        var inherited = new JsonObject();
        var node = _originalPage;
        var seen = new HashSet<string>();
        while (true)
        {
            foreach (string key in new[]{"/Resources","/MediaBox","/CropBox","/Rotate"})
                if (inherited[key] == null && node[key] is { } value) inherited[key] = value.DeepClone();
            if (QpdfInventory.Reference(node["/Parent"]) is not { } parent || !seen.Add(parent)) break;
            node = _pdf.Dictionary(parent);
        }
        void AddPage(JsonArray annots, ModelBounds? crop)
        {
            var page = _originalPage.DeepClone().AsObject();
            foreach (var (k,v) in inherited) page[k] = v?.DeepClone();
            page["/Parent"] = tree;
            page["/Annots"] = annots;
            if (crop is { } box)
            {
                page.Remove("/Contents");
                page.Remove("/Group");
                page["/MediaBox"] = new JsonArray(box.Left,box.Bottom,box.Right,box.Top);
                page["/CropBox"] = page["/MediaBox"]!.DeepClone();
            }
            string id = Reserve();
            kids.Add(id);
            patch["obj:"+id] = new JsonObject { ["value"] = page };
        }
        AddPage(new JsonArray(_annotations.Where((_,i) => !layerIndices.Contains(i)).Select(a => a?.DeepClone()).ToArray()),null);
        foreach (var layer in _layers)
        {
            var annot = _annotations[layer.Index]?.DeepClone();
            if (layer.IsStamp && _pdf.Resolve(annot) is JsonObject stamp && _pdf.Resolve(stamp["/AP"])?["/N"] == null)
            {
                var copy = stamp.DeepClone().AsObject();
                copy["/AP"] = DefaultStampAppearance(copy,patch,Reserve);
                string id = Reserve();
                patch["obj:"+id] = new JsonObject { ["value"] = copy };
                annot = JsonValue.Create(id);
            }
            AddPage(new JsonArray(annot),_page.DisplayToPage.TransformBounds(layer.Bounds));
        }
        catalog["/Pages"] = tree;
        patch["obj:"+_pdf.CatalogId] = new JsonObject { ["value"] = catalog };
        patch["obj:"+tree] = new JsonObject { ["value"] = new JsonObject { ["/Type"]="/Pages", ["/Count"]=kids.Count, ["/Kids"]=kids } };
        WritePatch(patch,destination,token,check:false);
    }

    public void Write(IReadOnlyDictionary<int,CommentTransform> offsets,string destination,CancellationToken token)
    {
        var patch = new JsonObject();
        int number = _pdf.Maximum;
        string Reserve() => FormattableString.Invariant($"{checked(++number)} 0 R");
        var stampAngles = new Dictionary<string,double>();
        var revised = _annotations.DeepClone().AsArray();
        var moved = new Dictionary<string,ModelPoint>();
        var linked = new List<(string Parent,string Child)>();
        foreach (var item in _annotations)
        {
            if (QpdfInventory.Reference(item) is not { } child || _pdf.Resolve(item) is not JsonObject dict) continue;
            var key = (string?)dict["/Subtype"] == "/Popup" ? "/Parent" : "/IRT";
            if (QpdfInventory.Reference(dict[key]) is { } parent) linked.Add((parent,child));
        }
        var children = linked.ToLookup(pair => pair.Parent,pair => pair.Child);
        var pending = new Queue<(string Id,ModelPoint Shift)>();
        var (zeroX,zeroY) = _page.DisplayToPage.Transform(0,0);
        foreach (var (index,delta) in offsets)
        {
            if (delta == default) continue;
            if (!_layers.Any(l => l.Index == index && l.Movable && (delta.Degrees == 0 || l.IsStamp)) || !double.IsFinite(delta.X + delta.Y + delta.Degrees))
                throw new InvalidOperationException("Comentário indisponível para mover.");
            var (x,y) = _page.DisplayToPage.Transform(delta.X,delta.Y);
            var shift = new ModelPoint(x-zeroX,y-zeroY);
            if (QpdfInventory.Reference(_annotations[index]) is { } id)
            {
                stampAngles[id] = delta.Degrees;
                pending.Enqueue((id,shift));
            }
            else
            {
                var inline = revised[index]!.AsObject();
                Translate(inline,shift);
                if (delta.Degrees != 0) RotateStamp(inline,delta.Degrees,patch,Reserve);
            }
        }
        while (pending.TryDequeue(out var entry))
        {
            var (id,shift) = entry;
            if (moved.TryGetValue(id,out var other))
            {
                if (other != shift) throw new InvalidDataException("Dois comentários compartilham a mesma janela.");
                continue;
            }
            moved.Add(id,shift);
            var dict = _pdf.Dictionary(id).DeepClone().AsObject();
            if ((((int?)_pdf.Resolve(dict["/F"]) ?? 0) & (64|128)) != 0) continue;
            Translate(dict,shift);
            if (stampAngles.TryGetValue(id,out var angle) && angle != 0) RotateStamp(dict,angle,patch,Reserve);
            patch["obj:"+id] = new JsonObject { ["value"]=dict };
            foreach (var child in children[id]) pending.Enqueue((child,shift));
        }
        var page = _originalPage.DeepClone().AsObject();
        page["/Annots"] = revised;
        patch["obj:"+_pdf.Pages[_page.PageIndex]] = new JsonObject { ["value"]=page };
        WritePatch(patch,destination,token,check:true);

        void Translate(JsonObject dict,ModelPoint shift)
        {
            foreach (string key in new[]{"/Rect","/L","/CL","/Vertices","/QuadPoints"})
                if (_pdf.Resolve(dict[key]) is JsonArray a) dict[key] = Pairs(a,shift);
            if (_pdf.Resolve(dict["/InkList"]) is JsonArray strokes)
                dict["/InkList"] = new JsonArray(strokes.Select(s => (JsonNode)Pairs(_pdf.Resolve(s)!.AsArray(),shift)).ToArray());
            if (_pdf.Resolve(dict["/Path"]) is JsonArray paths)
                dict["/Path"] = MovePath(paths,shift,0);
            if (QpdfInventory.Reference(dict["/Popup"]) is { } popup) pending.Enqueue((popup,shift));
            else if (dict["/Popup"] is JsonObject inline) Translate(inline,shift);
        }
        JsonArray Pairs(JsonArray a,ModelPoint shift)
        {
            if (a.Count % 2 != 0) throw new InvalidDataException("O comentário contém coordenadas incompletas.");
            return new JsonArray(a.Select((n,i) => (JsonNode)JsonValue.Create(N(n) + (i%2 == 0 ? shift.X : shift.Y))!).ToArray());
        }
        JsonArray MovePath(JsonArray path,ModelPoint shift,int depth)
        {
            if (depth > 5) throw new InvalidDataException("O caminho do comentário contém níveis demais.");
            return path.Count > 0 && _pdf.Resolve(path[0]) is JsonArray
                ? new JsonArray(path.Select(p => (JsonNode)MovePath(_pdf.Resolve(p)!.AsArray(),shift,depth+1)).ToArray())
                : Pairs(path,shift);
        }
    }

    private void WritePatch(JsonObject patch,string destination,CancellationToken token,bool check,string? minimumVersion = null)
    {
        if (File.Exists(destination)) throw new IOException("O destino temporário já existe.");
        var folder = Directory.CreateTempSubdirectory("pdfstudio-posicao-");
        try
        {
            string json = Path.Combine(folder.FullName,"posicao.json");
            QpdfTool.WriteObjectPatch(json, patch);
            string stage = Path.Combine(folder.FullName,"pagina.pdf");
            var tool = new QpdfTool();
            var args = new List<string> { _pdf.Path, "--update-from-json="+json };
            if (minimumVersion != null) args.Add("--min-version="+minimumVersion);
            args.Add(stage);
            var result = tool.Run(args,token);
            if (!result.Success) throw new InvalidDataException(result.StandardError);
            if (check)
            {
                var validation = tool.Run(["--check",stage],token);
                if (!validation.Success) throw new InvalidDataException(validation.StandardError);
            }
            token.ThrowIfCancellationRequested();
            File.Move(stage,destination);
        }
        finally { folder.Delete(true); }
    }
}
