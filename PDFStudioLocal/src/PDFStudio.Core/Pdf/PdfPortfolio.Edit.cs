using PDFStudio.Security;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Pdf;

public static partial class PdfPortfolio
{
    public sealed record AttachmentChange(string Action, string? Key = null, string? File = null, string Description = "", string? Relationship = null);

    public static void EditAttachment(string source, string output, AttachmentChange change, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-anexos-");
        try
        {
            var qpdf = new QpdfTool();
            string Run(params string[] args)
            {
                var response = qpdf.Run(args, token);
                if (!response.Success) throw new IOException(response.StandardError.Trim());
                return response.StandardOutput;
            }
            var members = ListMembers(source, token);
            string stage = Path.Combine(folder.FullName, "editado.pdf");
            if (change.Action == "add")
            {
                var file = Path.GetFullPath(change.File ?? throw new ArgumentException("Escolha um arquivo."));
                var name = Path.GetFileName(file);
                string key = name;
                for (int n = 2; members.Any(m => m.Key == key); n++) key = $"{name} ({n})";
                Run(source, "--add-attachment", file, "--key=" + key, "--filename=" + name, "--description=" + change.Description, "--", stage);
            }
            else
            {
                var member = members.SingleOrDefault(m => m.Key == change.Key) ?? throw new InvalidOperationException("O anexo selecionado mudou.");
                string spec = member.Specification ?? throw new InvalidDataException("O anexo não tem uma especificação editável.");
                var index = JsonNode.Parse(Run("--json", "--json-key=qpdf", "--json-key=attachments", "--json-stream-data=none", source))!;
                var objects = index["qpdf"]![1]!.AsObject();
                var updates = new JsonObject();
                var args = new List<string> { source };
                if (change.Action == "describe")
                {
                    var value = objects["obj:" + spec]?["value"]?.DeepClone().AsObject() ?? throw new InvalidDataException("A descrição do anexo não foi localizada.");
                    value["/Desc"] = "u:" + change.Description;
                    updates["obj:" + spec] = new JsonObject { ["value"] = value };
                }
                else if (change.Action == "associate")
                {
                    if (change.Relationship is not ("Source" or "Data" or "Alternative" or "Supplement" or "Unspecified"))
                        throw new ArgumentException("Escolha uma relação válida para o anexo.");
                    string root = (string)objects["trailer"]!["value"]!["/Root"]!;
                    var catalog = objects["obj:" + root]!["value"]!;
                    var old = ResolveObject(objects, catalog["/AF"]);
                    if (old is not (null or JsonArray)) throw new InvalidDataException("A lista de arquivos associados do documento é inválida.");
                    var associated = old?.DeepClone().AsArray() ?? new JsonArray();
                    if (!associated.Any(item => item?.ToString() == spec)) associated.Add(spec);
                    catalog["/AF"] = associated;
                    updates["obj:" + root] = objects["obj:" + root]!.DeepClone();
                    objects["obj:" + spec]!["value"]!["/AFRelationship"] = "/" + change.Relationship;
                    updates["obj:" + spec] = objects["obj:" + spec]!.DeepClone();
                    using var pdf = UglyToad.PdfPig.PdfDocument.Open(source, PdfReadOptions.Create());
                    System.Xml.Linq.XName part = System.Xml.Linq.XName.Get("part", "http://www.aiim.org/pdfa/ns/id/");
                    using var encoded = pdf.TryGetXmpMetadata(out var packet) ? new MemoryStream(packet.GetXmlMemory().ToArray()) : null;
                    var xmp = encoded is null ? null : System.Xml.Linq.XDocument.Load(encoded);
                    bool pdfA3 = xmp?.Descendants().Any(node => (node.Name == part && node.Value.Trim() == "3") ||
                        ((string?)node.Attribute(part))?.Trim() == "3") == true;
                    args.Add(pdfA3 ? "--min-version=1.7" : "--min-version=2.0");
                }
                else if (change.Action == "remove")
                {
                    if (index["attachments"]![member.Key] is not null) args.Add("--remove-attachment=" + member.Key);
                    if (!members.Any(m => m.Key != member.Key && m.Specification == spec))
                        RemoveAssociatedReferences(objects, updates, spec, token);
                }
                else throw new ArgumentException("Operação de anexo desconhecida.");
                if (updates.Count > 0)
                {
                    string patch = Path.Combine(folder.FullName, "anexos.json");
                    File.WriteAllText(patch, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, updates) }.ToJsonString());
                    args.Add("--update-from-json=" + patch);
                }
                args.Add(stage);
                Run(args.ToArray());
            }
            int expected = members.Count + (change.Action == "add" ? 1 : change.Action == "remove" ? -1 : 0);
            if (ListMembers(stage, token).Count != expected) throw new InvalidDataException("O número de anexos após a alteração divergiu do esperado.");
            token.ThrowIfCancellationRequested();
            File.Move(stage, output);
        }
        finally { folder.Delete(true); }
    }

    private static void RemoveAssociatedReferences(JsonObject objects, JsonObject updates, string spec, CancellationToken token)
    {
        var annots = objects.Where(p => p.Value?["value"] is JsonObject d && (string?)d["/Subtype"] == "/FileAttachment" &&
            d["/FS"]?.ToString() == spec).Select(p => p.Key[4..]).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in objects)
        {
            token.ThrowIfCancellationRequested();
            if (!pair.Key.StartsWith("obj:", StringComparison.Ordinal) || ResolveObject(objects, JsonValue.Create(pair.Key[4..])) is not JsonObject owner) continue;
            Remove(owner["/AF"], id => id == spec);
            if (annots.Count > 0) Remove(owner["/Annots"], annots.Contains);

            void Remove(JsonNode? entry, Func<string, bool> match)
            {
                if (ResolveObject(objects, entry) is not JsonArray array || !array.Any(n => n is not null && match(n.ToString()))) return;
                for (int i = array.Count - 1; i >= 0; i--) if (array[i] is { } item && match(item.ToString())) array.RemoveAt(i);
                string changed = entry is JsonValue ? "obj:" + entry : pair.Key;
                updates[changed] = objects[changed]!.DeepClone();
            }
        }
    }
}
