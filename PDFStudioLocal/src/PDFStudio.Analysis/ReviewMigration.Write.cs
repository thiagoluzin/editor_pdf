using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;

namespace PDFStudio.Analysis;

public sealed partial class ReviewMigration
{
    public MigratedComments Write(IReadOnlyDictionary<int,CommentDestination> mapping, string destination, CancellationToken token)
    {
        if (Pages.Any(p => !mapping.TryGetValue(p.SourcePage, out var n) || n.Page < 0 || n.Page > TargetPageCount ||
            n.Offset is { } shift && !double.IsFinite(shift.X + shift.Y)))
            throw new ArgumentException("Escolha uma página revisada ou indique que ela deve ser ignorada.");
        if (File.Exists(destination)) throw new IOException("O arquivo de trabalho já existe.");
        var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(destination))!)
            .CreateSubdirectory(".pdfstudio-comentarios-" + Guid.NewGuid().ToString("N"));
        try { return new Writer(this, mapping, directory, token).Publish(destination); }
        finally { directory.Delete(true); }
    }

    private sealed class Writer(ReviewMigration plan, IReadOnlyDictionary<int,CommentDestination> mapping, DirectoryInfo folder, CancellationToken token)
    {
        private readonly QpdfInventory source = plan._source, target = plan._target;
        private readonly Dictionary<string,string> references = [];
        private readonly JsonObject patch = new();
        private readonly Queue<string> resources = new();
        private readonly Dictionary<int,JsonArray> lists = [];
        private int maximum = plan._target.Maximum;
        private string Reserve() => FormattableString.Invariant($"{checked(++maximum)} 0 R");

        private JsonArray PageList(int page)
        {
            if (lists.TryGetValue(page, out var existing)) return existing;
            var id = target.Pages[page-1];
            var dict = target.Dictionary(id).DeepClone().AsObject();
            var list = target.Resolve(dict["/Annots"])?.DeepClone().AsArray() ?? new JsonArray();
            dict["/Annots"] = list;
            patch["obj:" + id] = new JsonObject { ["value"] = dict };
            return lists[page] = list;
        }

        internal MigratedComments Publish(string destination)
        {
            using var original = File.OpenRead(source.Path);
            string fingerprint = Convert.ToHexString(SHA256.HashData(original));
            var selected = plan._before.SelectMany(p => p.Comments).Where(c => mapping.GetValueOrDefault(c.Page)?.Page > 0)
                .ToDictionary(c => c.Id);
            foreach (var c in selected.Values.ToArray())
                if (QpdfInventory.Reference(c.Dictionary["/Popup"]) is { } popup && !selected.ContainsKey(popup))
                    selected.Add(popup, new(popup, source.Dictionary(popup), c.Page));
            var names = new Dictionary<string,string>();
            var copies = new List<Comment>();
            int existing = 0, noAnchor = 0;
            foreach (var c in selected.Values.OrderBy(c => Popup(c)))
            {
                token.ThrowIfCancellationRequested();
                int page = mapping[c.Page].Page;
                string name = (string?)c.Dictionary["/NM"] ?? $"u:PDFStudio-{fingerprint}-{c.Id}";
                names.Add(c.Id, name);
                var found = plan._after[page-1].Comments.Where(a => (string?)a.Dictionary["/NM"] == name &&
                    (string?)a.Dictionary["/Subtype"] == (string?)c.Dictionary["/Subtype"]).ToArray();
                if (found.Length > 1) throw new InvalidDataException($"Há comentários com o mesmo identificador na página {page}.");
                if (found.Length == 1)
                {
                    var id = found[0].Id;
                    if (id.StartsWith('@'))
                    {
                        int index = int.Parse(id.Split('.')[1], System.Globalization.CultureInfo.InvariantCulture);
                        id = Reserve();
                        PageList(page)[index] = id;
                        patch["obj:" + id] = new JsonObject { ["value"] = found[0].Dictionary.DeepClone() };
                    }
                    references.Add(c.Id, id);
                    if (!Popup(c)) existing++;
                }
                else if (Popup(c) && QpdfInventory.Reference(c.Dictionary["/Parent"]) is { } parent && !copies.Any(p => p.Id == parent))
                    continue;
                else
                {
                    references.Add(c.Id, Reserve());
                    copies.Add(c);
                }
            }
            foreach (var c in copies)
            {
                var destinationPage = mapping[c.Page];
                int page = destinationPage.Page;
                var root = c;
                var seen = new HashSet<string> { c.Id };
                while (QpdfInventory.Reference(root.Dictionary[Popup(root) ? "/Parent" : "/IRT"]) is { } parent)
                {
                    if (!selected.TryGetValue(parent, out var owner) || !seen.Add(parent))
                        throw new InvalidDataException($"Selecione também a página da conversa vinculada à página {c.Page}.");
                    if (owner.Page != c.Page) break;
                    root = owner;
                }
                var offset = destinationPage.Offset is { } shift ? (X:shift.X, Y:shift.Y, Anchored:true) : plan.Displacement(root,page);
                if (!offset.Anchored && !Popup(c)) noAnchor++;
                var dict = c.Dictionary.DeepClone().AsObject();
                dict.Remove("/P");
                dict.Remove("/StructParent");
                foreach (var field in new[]{"/Rect","/QuadPoints","/Vertices","/L","/CL","/InkList"})
                    if (dict[field] is { } geometry) dict[field] = Translate(geometry, offset.X, offset.Y);
                var copy = Copy(dict)!.AsObject();
                copy["/P"] = target.Pages[page-1];
                copy["/NM"] = names[c.Id];
                patch["obj:" + references[c.Id]] = new JsonObject { ["value"] = copy };
                PageList(page).Add(references[c.Id]);
            }
            CopyResources();
            int added = copies.Count(c => !Popup(c));
            if (added > 0)
            {
                string json = Path.Combine(folder.FullName, "comentarios.json");
                File.WriteAllText(json, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, patch) }.ToJsonString());
                string stage = Path.Combine(folder.FullName, "revisado.pdf");
                var qpdf = new QpdfTool();
                var saved = qpdf.Run([target.Path, "--update-from-json=" + json, stage], token);
                if (!saved.Success) throw new InvalidDataException(saved.StandardError);
                var check = qpdf.Run(["--check", stage], token);
                if (!check.Success) throw new InvalidDataException(check.StandardError);
                token.ThrowIfCancellationRequested();
                File.Move(stage, destination);
            }
            return new(added, existing, noAnchor);
        }

        private JsonArray Translate(JsonNode geometry, double dx, double dy, int depth = 0)
        {
            if (depth > 4 || source.Resolve(geometry) is not JsonArray data)
                throw new InvalidDataException("Coordenadas inválidas no comentário.");
            var translated = new JsonArray();
            for (int i=0; i<data.Count; i++)
            {
                var value = source.Resolve(data[i]);
                if (value is JsonArray nested) translated.Add(Translate(nested,dx,dy,depth+1));
                else if (value is JsonValue number && number.TryGetValue<double>(out var n) && double.IsFinite(n))
                    translated.Add(n + (i%2 == 0 ? dx : dy));
                else throw new InvalidDataException("Coordenada não numérica no comentário.");
            }
            return translated;
        }

        private JsonNode? Copy(JsonNode? node)
        {
            if (QpdfInventory.Reference(node) is { } id)
            {
                if (!references.TryGetValue(id, out var mapped))
                {
                    references.Add(id, mapped = Reserve());
                    resources.Enqueue(id);
                }
                return JsonValue.Create(mapped);
            }
            if (node is JsonObject dict) return new JsonObject(dict.Select(k => KeyValuePair.Create(k.Key,Copy(k.Value))));
            if (node is JsonArray array) return new JsonArray(array.Select(Copy).ToArray());
            return node?.DeepClone();
        }

        private void CopyResources()
        {
            var streams = new List<string>();
            while (resources.TryDequeue(out var id))
            {
                token.ThrowIfCancellationRequested();
                var entry = source.Entry(id);
                if (entry["value"] is JsonObject d && ((string?)d["/Type"] is "/Catalog" or "/Page" or "/Pages" or "/Annot" or "/StructTreeRoot" or "/StructElem"
                    || IsComment((string?)d["/Subtype"])))
                    throw new InvalidDataException("Um comentário faz referência a conteúdo fora da seleção.");
                if (entry["stream"] is not null) streams.Add(id);
                patch["obj:" + references[id]] = Copy(entry);
            }
            foreach (var batch in streams.Chunk(64))
            {
                var result = new QpdfTool().Run(["--json-output","--json-stream-data=file","--decode-level=none",
                    "--json-stream-prefix=" + Path.Combine(folder.FullName,"recurso"),
                    .. batch.Select(id => "--json-object=" + id[..^2].Replace(' ',',')), source.Path],token);
                if (!result.Success) throw new InvalidDataException(result.StandardError);
                var objects = JsonNode.Parse(result.StandardOutput)!["qpdf"]![1]!;
                foreach (var id in batch)
                    patch["obj:" + references[id]]!["stream"]!["datafile"] = objects["obj:"+id]!["stream"]!["datafile"]!.DeepClone();
            }
        }
    }
}
