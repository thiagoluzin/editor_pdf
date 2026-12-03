using PDFStudio.Security;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Compliance;

internal sealed record TaggedByteRange(int Start, int End, int ReadingOrder);
internal sealed record SelectedTextShow(int Stream, TextObject Text, bool Whole, List<TaggedByteRange> Ranges);
internal sealed record SelectedPageText(int Page, int HighestMcid, List<SelectedTextShow> Shows);

internal sealed partial class PdfStructureEditor
{
    internal static void TagText(string input, string output, IReadOnlyList<SelectedPageText> selection, string role, CancellationToken token)
    {
        if (role is not ("P" or "Span" or "Quote" or "H1" or "H2" or "H3" or "H4" or "H5" or "H6"))
            throw new ArgumentException("Escolha uma função de texto.", nameof(role));
        if (selection.Count == 0) throw new InvalidOperationException("Selecione texto na página.");
        var tool = new QpdfTool();
        var read = tool.Run(["--json", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", input], token);
        if (!read.Success) throw new InvalidDataException(read.StandardError);
        var index = JsonNode.Parse(read.StandardOutput)!;
        var objects = index["qpdf"]![1]!.AsObject();
        var editor = new PdfStructureEditor(objects, (int)index["qpdf"]![0]!["maxobjectid"]!, token);
        var catalogId = (string)objects["trailer"]!["value"]!["/Root"]!;
        var catalog = editor.Dictionary(catalogId);
        string root;
        if (catalog["/StructTreeRoot"] is null)
        {
            root = editor.Reserve();
            string doc = editor.Reserve();
            editor.Put(doc, new() { ["/Type"] = "/StructElem", ["/S"] = "/Document", ["/P"] = root });
            editor.Put(root, new() { ["/Type"] = "/StructTreeRoot", ["/K"] = doc });
            catalog["/StructTreeRoot"] = root;
            editor.Put(catalogId, catalog);
        }
        else root = Reference(catalog["/StructTreeRoot"]) ?? throw new InvalidDataException("Raiz de estrutura inválida.");
        editor.IndexTree(root);
        var additions = new Dictionary<string,List<string>>();
        using var pdf = PdfDocument.Open(input, PdfReadOptions.Create());
        var folder = Directory.CreateTempSubdirectory("pdfstudio-tag-selection-");
        try
        {
            foreach (var page in selection)
            {
                token.ThrowIfCancellationRequested();
                editor.AddSelectedText(pdf, index["pages"]![page.Page]!, page, root, role, additions, folder.FullName);
            }
            editor.FinishTree(catalogId, root, additions);
            var patch = Path.Combine(folder.FullName, "tags.json");
            QpdfTool.WriteObjectPatch(patch, editor._updates);
            var write = tool.Run([input, "--update-from-json=" + patch, "--min-version=1.7", output], token);
            if (!write.Success) throw new IOException(write.StandardError);
        }
        finally { folder.Delete(true); }
    }

    private void AddSelectedText(PdfDocument pdf, JsonNode info, SelectedPageText selected, string root, string role,
        Dictionary<string,List<string>> additions, string folder)
    {
        string pageId = (string)info["object"]!;
        var page = Dictionary(pageId);
        var contents = info["contents"]!.DeepClone().AsArray();
        var parent = _sections.GetValueOrDefault(pageId) ?? _document ?? root;
        var tag = Reserve();
        var key = (int?)page["/StructParents"];
        var mapping = key.HasValue && _parents.TryGetValue(key.Value,out var entry) ? Resolve(entry)?.DeepClone().AsArray()
            ?? throw new InvalidDataException("Índice de conteúdo marcado inválido.") : new JsonArray();
        if (selected.HighestMcid >= mapping.Count)
            throw new InvalidDataException("A página contém texto marcado sem uma entrada correspondente na árvore de pais.");
        var owner = page;
        var ancestors = new HashSet<string>();
        while (owner["/Resources"] is null && Reference(owner["/Parent"]) is { } ancestor && ancestors.Add(ancestor))
            owner = Dictionary(ancestor);
        var resources = Resolve(owner["/Resources"])?.DeepClone().AsObject() ?? new();
        var writer = new SelectionStreamWriter(this,pdf,pageId,tag,role,folder);
        int before = mapping.Count;
        foreach (var group in selected.Shows.GroupBy(s => s.Stream))
            contents[group.Key] = writer.Copy((string)contents[group.Key]!,group.ToList(),0,resources,mapping);

        var kids = new JsonArray();
        foreach (var child in writer.Children.OrderBy(c => c.Order)) kids.Add(child.Content);
        Put(tag,new() { ["/Type"] = "/StructElem", ["/S"] = "/" + role, ["/P"] = parent, ["/Pg"] = pageId, ["/K"] = kids });
        if (!additions.TryGetValue(parent,out var siblings)) additions[parent] = siblings = [];
        siblings.Add(tag);
        if (mapping.Count != before)
        {
            key ??= checked(_nextKey++);
            page["/StructParents"] = key.Value;
            _parents[key.Value] = mapping;
        }
        if (selected.Shows.Any(s => s.Text.FormPath.Count > 0)) page["/Resources"] = resources;
        page["/Contents"] = contents;
        Put(pageId,page);
    }

    private sealed class SelectionStreamWriter(PdfStructureEditor editor,PdfDocument pdf,string pageId,string tag,string role,string folder)
    {
        public List<(int Order,JsonNode Content)> Children { get; } = [];
        private sealed record Replacement(OperatorRange Range, SelectedTextShow? Text, string? Form);

        public string Copy(string id,List<SelectedTextShow> shows,int depth,JsonObject inherited,JsonArray pageParents,bool keepIdentity = false)
        {
            string copy = keepIdentity ? id : editor.Reserve();
            var reference = id.Split(' ');
            if (PdfTokenNavigator.ResolveById(pdf,long.Parse(reference[0],CultureInfo.InvariantCulture),int.Parse(reference[1],CultureInfo.InvariantCulture)) is not StreamToken source)
                throw new InvalidDataException("Fluxo de texto ausente.");
            if (!PdfStreamDecoder.TryDecode(pdf,source,out var bytes,out var error)) throw new InvalidDataException(error);
            var dict = editor.Entry(id)["stream"]!["dict"]!.DeepClone().AsObject();
            var resources = depth == 0 ? inherited : (editor.Resolve(dict["/Resources"]) ?? inherited).DeepClone().AsObject();
            int? formKey = (int?)dict["/StructParents"];
            var parents = depth == 0 ? pageParents : new JsonArray();
            if (keepIdentity)
            {
                if (dict["/StructParent"] != null || !formKey.HasValue || !editor._parents.TryGetValue(formKey.Value,out var entries) ||
                    editor.Resolve(entries) is not JsonArray previous)
                    throw new InvalidOperationException("O objeto já está marcado como uma unidade. Revise a tag existente.");
                parents = previous.DeepClone().AsArray();
            }
            var changes = shows.Where(s => s.Text.FormPath.Count == depth)
                .Select(s => new Replacement(s.Text.OperatorRange,s,null)).ToList();
            var calls = shows.Where(s => s.Text.FormPath.Count > depth).GroupBy(s => s.Text.FormPath[depth].Range);
            foreach (var call in calls)
            {
                var form = call.First().Text.FormPath[depth];
                if (form.HasStructureParent && !form.IsOnlyInvocation)
                    throw new InvalidOperationException("O objeto gráfico já tem uma estrutura de leitura. Revise as tags do objeto antes de separar esta ocorrência.");
                var names = editor.Resolve(resources["/XObject"])?.DeepClone().AsObject() ?? throw new InvalidDataException("Recursos gráficos ausentes.");
                string prefix = form.ObjectNumber.ToString(CultureInfo.InvariantCulture) + " ";
                string sourceId = names.Select(n => Reference(n.Value)).First(n => n?.StartsWith(prefix,StringComparison.Ordinal) == true)!;
                string child = Copy(sourceId,call.ToList(),depth+1,resources,pageParents,form.HasStructureParent);
                if (child == sourceId) continue;
                string name = "/PSTag" + child.Split(' ')[0];
                while (names.ContainsKey(name)) name += "_";
                names[name] = child;
                resources["/XObject"] = names;
                if (depth > 0) dict["/Resources"] = resources;
                changes.Add(new(call.Key,null,name));
            }

            var file = Path.Combine(folder,copy.Split(' ')[0] + ".bin");
            using (var body = File.Create(file))
            {
                int cursor = 0;
                foreach (var change in changes.OrderBy(r => r.Range.Start))
                {
                    int start = checked((int)change.Range.Start), end = checked((int)change.Range.End);
                    if (start < cursor || end <= start || end > bytes.Length) throw new InvalidDataException("Intervalo do texto inválido.");
                    body.Write(bytes.AsSpan(cursor,start-cursor));
                    if (change.Text is not { } show)
                        body.Write(Encoding.ASCII.GetBytes("\n" + change.Form + " Do\n"));
                    else if (show.Whole)
                    {
                        OpenMark(show.Ranges[0].ReadingOrder);
                        body.Write(bytes.AsSpan(start,end-start));
                        body.Write("\nEMC\n"u8);
                    }
                    else WriteParts(body,show,OpenMark);
                    cursor = end;
                }
                body.Write(bytes.AsSpan(cursor));

                void OpenMark(int order)
                {
                    int mcid = parents.Count;
                    Children.Add((order,depth == 0 ? JsonValue.Create(mcid)! :
                        new JsonObject { ["/Type"] = "/MCR", ["/Pg"] = pageId, ["/Stm"] = copy, ["/MCID"] = mcid }));
                    body.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"\n/{role} << /MCID {mcid} >> BDC\n")));
                    parents.Add(tag);
                }
            }
            if (depth > 0 && parents.Count > 0)
            {
                int parentKey = formKey ?? checked(editor._nextKey++);
                dict["/StructParents"] = parentKey;
                editor._parents[parentKey] = parents;
            }
            foreach (var field in new[] { "/Length","/Filter","/DecodeParms","/F","/FFilter","/FDecodeParms" }) dict.Remove(field);
            editor._updates["obj:" + copy] = new JsonObject { ["stream"] = new JsonObject { ["dict"] = dict, ["datafile"] = file } };
            return copy;
        }
    }

    private static void WriteParts(Stream body, SelectedTextShow show, Action<int> openMark)
    {
        var text = show.Text;
        var codes = text.SourceOperandBytes;
        var spacing = text.SpacingAdjustments;
        int position = 0, adjustment = 0;
        body.Write("\n"u8);
        if (text.ShowOperator == "\"")
            Write(Number(text.WordSpacing) + " Tw " + Number(text.LetterSpacing) + " Tc ");
        if (text.ShowOperator is "'" or "\"") Write("T*\n");
        foreach (var range in show.Ranges)
        {
            Segment(range.Start);
            openMark(range.ReadingOrder);
            Segment(range.End);
            body.Write("EMC\n"u8);
        }
        Segment(codes.Length);

        void Segment(int end)
        {
            if (end == position) return;
            Write("[");
            while (adjustment < spacing.Count && spacing[adjustment].Offset <= end)
            {
                var item = spacing[adjustment++];
                Hex(item.Offset);
                Write(" " + Number(item.Amount) + " ");
            }
            Hex(end);
            Write("] TJ\n");
        }
        void Hex(int end)
        {
            if (end != position) Write("<" + Convert.ToHexString(codes,position,end-position) + ">");
            position = end;
        }
        void Write(string value) => body.Write(Encoding.ASCII.GetBytes(value));
        static string Number(double value) => value.ToString("0.################",CultureInfo.InvariantCulture);
    }
}
