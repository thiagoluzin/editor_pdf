using PDFStudio.Security;
using System.Text.Json.Nodes;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using static PDFStudio.Core.Pdf.PdfTokenNavigator;

namespace PDFStudio.Core.Compliance;

public sealed class TaggedTableEditor
{
    public sealed record Cell(string Reference, int Table, int Row, int Index, string Title, bool IsHeader,
        string? Scope, int RowSpan, int ColSpan, string? Identifier, IReadOnlyList<string> Headers)
    {
        public string Label => $"Tabela {Table} · linha {Row} · célula {Index}" + (Title.Length > 0 ? $" · {Title}" : "");
        public string IdentifierText => Identifier == null ? "" : Identifier.StartsWith("b:",StringComparison.Ordinal) ? "hex:" + Identifier[2..] : Identifier[2..];
    }
    public sealed record Change(string Cell, bool IsHeader, string? Scope, int RowSpan, int ColSpan, IReadOnlyList<string> Headings, string IdentifierText);
    private readonly QpdfInventory _pdf;
    private readonly JsonObject _root;
    private readonly Dictionary<string, Cell> _cells = new(StringComparer.Ordinal);
    private readonly List<TaggedPdfSession.Tag> _tables = [];
    public IReadOnlyCollection<Cell> Cells => _cells.Values;
    public TaggedPdfSession.Tag TableOf(Cell cell) => _tables[cell.Table - 1];
    private JsonNode? Resolve(JsonNode? value) => _pdf.Resolve(value);
    private IEnumerable<JsonNode?> Items(JsonNode? value) => Resolve(value) is JsonArray a ? a : Enumerable.Repeat(value,1);

    internal TaggedTableEditor(string path, IReadOnlyList<TaggedPdfSession.Tag> tags, CancellationToken token)
    {
        _pdf = QpdfInventory.Read(path, token);
        _root = Resolve(_pdf.Dictionary(_pdf.CatalogId)["/StructTreeRoot"]) as JsonObject ?? new();
        var location = new Dictionary<(int,int), (int Table,int Row)>();
        var rows = new Dictionary<int,int>();
        var indices = new Dictionary<(int,int),int>();
        foreach (var tag in tags)
        {
            token.ThrowIfCancellationRequested();
            var place = location.GetValueOrDefault((tag.Parent ?? -1, tag.ParentGeneration ?? 0));
            string reference = $"{tag.Object} {tag.Generation} R";
            var dictionary = _pdf.Dictionary(reference);
            string role = StandardRole(dictionary);
            if (role == "/Table") { _tables.Add(tag); place = (_tables.Count,0); }
            if (role == "/TR" && place.Table > 0) place.Row = rows[place.Table] = rows.GetValueOrDefault(place.Table) + 1;
            location[(tag.Object,tag.Generation)] = place;
            if (place.Table == 0 || role is not ("/TH" or "/TD")) continue;
            var attrs = EffectiveAttributes(dictionary);
            int index = indices[place] = indices.GetValueOrDefault(place) + 1;
            string title = (string?)tag.Properties["title"] ?? (string?)tag.Properties["actual_text"] ?? (string?)tag.Properties["alternate_text"] ?? "";
            _cells.Add(reference,new(reference,place.Table,place.Row,index,title,role == "/TH",
                role == "/TH" ? (string?)Resolve(attrs["/Scope"]) : null, (int?)Resolve(attrs["/RowSpan"]) ?? 1, (int?)Resolve(attrs["/ColSpan"]) ?? 1,
                (string?)Resolve(dictionary["/ID"]), (Resolve(attrs["/Headers"]) as JsonArray)?.Select(v => (string)Resolve(v)!).ToArray() ?? []));
        }
    }

    private string StandardRole(JsonObject tag)
    {
        string role = (string?)Resolve(tag["/S"]) ?? "";
        var ns = Resolve(tag["/NS"]) as JsonObject;
        var visited = new HashSet<(JsonObject?,string)>();
        while (visited.Add((ns,role)))
        {
            var map = Resolve(ns == null ? _root["/RoleMap"] : ns["/RoleMapNS"]) as JsonObject;
            var alias = Resolve(map?[role]);
            if (alias is JsonArray { Count: 2 } pair && Resolve(pair[0]) is JsonValue mapped)
            { role = mapped.ToString(); ns = Resolve(pair[1]) as JsonObject; continue; }
            if (alias is JsonValue name) { role = name.ToString(); ns = null; continue; }
            return ns == null || IsStandardNamespace(ns) ? role : "";
        }
        return "";
    }

    private bool IsStandardNamespace(JsonObject ns) =>
        (string?)Resolve(ns["/NS"]) is "u:http://iso.org/pdf/ssn" or "u:http://iso.org/pdf2/ssn";

    private JsonObject EffectiveAttributes(JsonObject cell)
    {
        var result = new JsonObject();
        void Merge(JsonNode? attributes)
        {
            foreach (var value in Items(attributes))
                if (Resolve(value) is JsonObject attr && (string?)Resolve(attr["/O"]) == "/Table")
                    foreach (var (key,item) in attr) result[key] = item?.DeepClone();
        }
        var classes = Resolve(_root["/ClassMap"]) as JsonObject;
        foreach (var item in Items(cell["/C"]))
            if (Resolve(item) is JsonValue v && v.TryGetValue<string>(out var name)) Merge(classes?[name]);
        Merge(cell["/A"]);
        return result;
    }

    public IReadOnlyList<Cell> AvailableHeaders(Cell cell) =>
        Cells.Where(c => c.IsHeader && c.Table == cell.Table && c != cell).ToArray();

    public void ValidateLinks(Change change)
    {
        var cell = _cells[change.Cell];
        if (cell.IdentifierText != change.IdentifierText && change.IdentifierText.Length > 0)
        {
            IdentifierBytes(change.IdentifierText);
            if (Cells.Any(c => c.Reference != cell.Reference && c.IdentifierText == change.IdentifierText))
                throw new ArgumentException("Esse identificador já pertence a outra célula.");
        }
        if (!change.IsHeader || cell.Identifier == null || change.Headings.Count == 0) return;
        var byIdentifier = Cells.Where(c => c.Table == cell.Table && c.IsHeader && c.Identifier != null).ToLookup(c => c.Identifier!);
        var pending = new Stack<Cell>(change.Headings.Select(id => _cells[id]));
        var visited = new HashSet<string>();
        while (pending.TryPop(out var header))
        {
            if (!visited.Add(header.Reference)) continue;
            if (header.Headers.Contains(cell.Identifier))
                throw new ArgumentException("A associação faria um cabeçalho apontar de volta para si mesmo.");
            foreach (string id in header.Headers)
                foreach (var parent in byIdentifier[id]) pending.Push(parent);
        }
    }

    internal bool Write(string source, string output, Change change, CancellationToken token)
    {
        if (source != _pdf.Path) throw new InvalidOperationException("A revisão da tabela mudou. Abra o editor de tabelas novamente.");
        if (!_cells.TryGetValue(change.Cell,out var cell) || change.RowSpan < 1 || change.ColSpan < 1 ||
            change.Scope is not (null or "/Column" or "/Row" or "/Both") || (!change.IsHeader && change.Scope != null))
            throw new ArgumentException("Confira o tipo, o escopo e a extensão da célula.");
        var available = AvailableHeaders(cell);
        var headings = change.Headings.Distinct().Select(id => available.FirstOrDefault(h => h.Reference == id) ??
            throw new ArgumentException("Escolha cabeçalhos da mesma tabela.")).ToArray();
        var before = available.Where(h => h.Identifier != null && cell.Headers.Contains(h.Identifier)).Select(h => h.Reference).ToHashSet();
        bool editHeaders = !before.SetEquals(change.Headings);
        bool rename = cell.IdentifierText != change.IdentifierText;
        if (editHeaders || rename) ValidateLinks(change);
        if (!rename && !editHeaders && cell.IsHeader == change.IsHeader && cell.Scope == change.Scope && cell.RowSpan == change.RowSpan && cell.ColSpan == change.ColSpan)
            return false;
        var support = SuporteDeGravacao.AvaliarArquivo(source);
        if (support.Recusa is RecusaDeGravacao.Assinado or RecusaDeGravacao.Criptografado) throw new InvalidOperationException(support.Mensagem);
        var update = new PdfCatalogUpdate(source,token);
        var changed = new Dictionary<string,JsonObject>();
        JsonObject Edit(string id) => changed.TryGetValue(id,out var value) ? value : changed[id] = _pdf.Dictionary(id).DeepClone().AsObject();
        var target = Edit(cell.Reference);
        if (change.IsHeader != cell.IsHeader)
        {
            target["/S"] = change.IsHeader ? "/TH" : "/TD";
            if (Resolve(target["/NS"]) is JsonObject ns && !IsStandardNamespace(ns)) target.Remove("/NS");
        }
        var fields = new Dictionary<string,JsonNode?>();
        if (cell.RowSpan != change.RowSpan) fields["/RowSpan"] = change.RowSpan;
        if (cell.ColSpan != change.ColSpan) fields["/ColSpan"] = change.ColSpan;
        if (cell.Scope != change.Scope) fields["/Scope"] = change.Scope;
        var indexed = rename || (editHeaders && headings.Length > 0)
            ? IndexHeadings(source,editHeaders ? headings : [],rename ? cell : null,change.IdentifierText,Edit,token) : [];
        if (editHeaders)
        {
            // Preserve the order of prior associations and opaque IDs the user did not edit.
            var known = available.Select(c => c.Identifier).OfType<string>().ToHashSet();
            var ids = new List<string>();
            foreach (string id in cell.Headers)
            {
                int i = Array.FindIndex(headings,h => h.Identifier == id);
                if (i >= 0) ids.Add(indexed[i]);
                else if (!known.Contains(id)) ids.Add(id);
            }
            for (int i = 0; i < headings.Length; i++)
                if (headings[i].Identifier is not { } old || !cell.Headers.Contains(old)) ids.Add(indexed[i]);
            fields["/Headers"] = Strings(ids);
        }
        SetAttributes(target,fields);
        if (cell.Identifier != null && (rename || (cell.IsHeader && !change.IsHeader)))
        {
            var replacement = change.IsHeader ? (string?)target["/ID"] : null;
            foreach (var dependent in Cells.Where(c => c.Reference != cell.Reference && c.Headers.Contains(cell.Identifier)))
                SetAttributes(Edit(dependent.Reference), new() { ["/Headers"] = Strings(dependent.Headers.Select(id => id == cell.Identifier ? replacement : id).OfType<string>()) });
        }
        foreach (var (reference,dict) in changed) update.SetDictionary(reference,dict);
        update.Write(Path.GetDirectoryName(output)!, output, "1.5");
        return true;
    }

    private static JsonArray Strings(IEnumerable<string> ids) => new(ids.Distinct().Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());

    private void SetAttributes(JsonObject tag, Dictionary<string,JsonNode?> fields)
    {
        if (fields.Count == 0) return;
        var original = Resolve(tag["/A"]);
        var attributes = original is JsonArray a ? a.DeepClone().AsArray() : new JsonArray();
        if (original is not (null or JsonArray)) attributes.Add(tag["/A"]!.DeepClone());
        int revision = (int?)Resolve(tag["/R"]) ?? 0;
        // Copy only the affected dictionaries. Other cells and classes may share the originals.
        for (int i = 0; i < attributes.Count; i++)
        {
            if (Resolve(attributes[i]) is not JsonObject attr || (string?)Resolve(attr["/O"]) != "/Table" || !fields.Keys.Any(attr.ContainsKey)) continue;
            var copy = attr.DeepClone().AsObject();
            foreach (var key in fields.Keys) copy.Remove(key);
            if (copy.Count > 1) { attributes[i] = copy; continue; }
            attributes.RemoveAt(i);
            if (i < attributes.Count && Resolve(attributes[i]) is JsonValue rev && rev.TryGetValue<int>(out _)) attributes.RemoveAt(i);
            i--;
        }
        var overrides = new JsonObject { ["/O"] = "/Table" };
        foreach (var (key,value) in fields) if (value != null) overrides[key] = value;
        if (overrides.Count > 1)
        {
            attributes.Add(overrides);
            if (!_pdf.Pdf2 && revision > 0) attributes.Add(revision);
        }
        if (attributes.Count == 0) tag.Remove("/A");
        else tag["/A"] = attributes.Count == 1 ? attributes[0]!.DeepClone() : attributes;
    }

    private static byte[] IdentifierBytes(string text)
    {
        if (!text.StartsWith("hex:",StringComparison.Ordinal))
            return text.All(char.IsAscii) ? Encoding.ASCII.GetBytes(text) : [0xfe,0xff,.. Encoding.BigEndianUnicode.GetBytes(text)];
        if (text.Length <= 4 || text.Length % 2 != 0 || !text.Skip(4).All(Uri.IsHexDigit))
            throw new ArgumentException("Após hex:, informe os pares de dígitos do identificador binário.");
        return Convert.FromHexString(text.AsSpan(4));
    }

    private string[] IndexHeadings(string source, Cell[] headings, Cell? renamed, string text, Func<string,JsonObject> edit, CancellationToken token)
    {
        // Name-tree keys are sorted by their original bytes, including binary and UTF-16 IDs.
        using var document = PdfDocument.Open(source, PdfReadOptions.Create());
        var root = GetDictionary(document,document.Structure.Catalog.CatalogDictionary,"StructTreeRoot");
        var tree = GetDictionary(document,root,"IDTree");
        var entries = new SortedDictionary<string,string>(StringComparer.Ordinal);
        var pending = new Stack<DictionaryToken>();
        var visited = new HashSet<DictionaryToken>(ReferenceEqualityComparer.Instance);
        if (tree != null) pending.Push(tree);
        while (pending.TryPop(out var node))
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(node)) throw new InvalidDataException("O índice de identificadores contém um ciclo.");
            var pairs = GetArray(document,node,"Names");
            if (pairs.Count % 2 != 0) throw new InvalidDataException("Índice de identificadores incompleto.");
            for (int i = 0; i < pairs.Count; i += 2)
            {
                var key = BytesOf(PdfTokenNavigator.Resolve(document,pairs[i]));
                entries.Add(Convert.ToHexString(key), ReferenceOf(pairs[i+1]) ?? throw new InvalidDataException("Referência de tag inválida no índice."));
            }
            foreach (var child in GetArray(document,node,"Kids"))
                pending.Push(ResolveDictionary(document,child) ?? throw new InvalidDataException("Ramo inválido no índice de identificadores."));
        }
        var ids = new List<string>(headings.Length);
        byte[] IdBytes(string reference)
        {
            var parts = reference.Split(' ');
            var dictionary = ResolveById(document,long.Parse(parts[0]),int.Parse(parts[1])) as DictionaryToken;
            return BytesOf(PdfTokenNavigator.Resolve(document,Get(dictionary,"ID")));
        }
        bool changed = false;
        if (renamed != null)
        {
            var key = Convert.ToHexString(IdBytes(renamed.Reference));
            if (entries.GetValueOrDefault(key) == renamed.Reference) changed = entries.Remove(key);
            var tag = edit(renamed.Reference);
            if (text.Length == 0) tag.Remove("/ID");
            else
            {
                var rawId = IdentifierBytes(text);
                string next = Convert.ToHexString(rawId);
                // Some producers omit IDs from the name tree. They still reserve those IDs.
                foreach (var (objectKey,entry) in _pdf.Objects)
                {
                    token.ThrowIfCancellationRequested();
                    if (!objectKey.StartsWith("obj:",StringComparison.Ordinal) || entry?["value"] is not JsonObject candidate ||
                        candidate["/ID"] == null || candidate["/S"] == null || candidate["/P"] == null) continue;
                    string other = objectKey[4..];
                    if (other != renamed.Reference && rawId.AsSpan().SequenceEqual(IdBytes(other)))
                        throw new InvalidDataException("Outra tag do documento já usa esse identificador.");
                }
                if (!entries.TryAdd(next,renamed.Reference)) throw new InvalidDataException("O documento já usa esse identificador.");
                tag["/ID"] = "b:" + next;
                changed = true;
            }
        }
        foreach (var header in headings)
        {
            byte[] bytes = IdBytes(header.Reference);
            if (bytes.Length == 0)
            {
                bytes = System.Text.Encoding.ASCII.GetBytes("th-" + Guid.NewGuid().ToString("N"));
                edit(header.Reference)["/ID"] = "b:" + Convert.ToHexString(bytes);
            }
            string key = Convert.ToHexString(bytes);
            ids.Add("b:" + key);
            if (entries.TryGetValue(key,out string? existing))
            {
                if (existing != header.Reference) throw new InvalidDataException("Duas tags compartilham o mesmo identificador de cabeçalho.");
            }
            else { entries.Add(key,header.Reference); changed = true; }
        }
        if (!changed) return ids.ToArray();
        var names = new JsonArray();
        foreach (var (key,value) in entries) { names.Add("b:" + key); names.Add(value); }
        var catalog = _pdf.Dictionary(_pdf.CatalogId);
        var editedRoot = QpdfInventory.Reference(catalog["/StructTreeRoot"]) is { } idRoot ? edit(idRoot) : edit(_pdf.CatalogId)["/StructTreeRoot"]!.AsObject();
        if (names.Count == 0) editedRoot.Remove("/IDTree");
        else editedRoot["/IDTree"] = new JsonObject { ["/Names"] = names };
        return ids.ToArray();
    }
}
