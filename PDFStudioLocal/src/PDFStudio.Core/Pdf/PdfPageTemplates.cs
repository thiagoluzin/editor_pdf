using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Pdf;

public sealed record PageTemplateEntry(string Name, int PageObjectNumber, int PageNumber1Based);

/// <summary>
/// Lê, define (/Catalog /Names /Templates) e instancia (spawn) modelos de página nomeados.
/// </summary>
public static class PdfPageTemplates
{
    public static IReadOnlyList<PageTemplateEntry> ListTemplates(string pdfPath, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var qpdf = new QpdfTool();
        var res = qpdf.Run(["--json", "--json-key=qpdf", "--json-key=pages", "--json-stream-data=none", full], ct);
        if (string.IsNullOrWhiteSpace(res.StandardOutput))
            throw new IOException(string.IsNullOrWhiteSpace(res.StandardError) ? "Falha ao ler modelos do PDF." : res.StandardError.Trim());

        var json = JsonNode.Parse(res.StandardOutput)!;
        var objects = json["qpdf"]![1]!.AsObject();
        JsonNode? Resolve(JsonNode? n)
        {
            if (n is JsonValue v && v.TryGetValue<string>(out var r) && r.EndsWith(" R", StringComparison.Ordinal))
            {
                var entry = objects["obj:" + r];
                return entry?["value"] ?? entry?["stream"]?["dict"];
            }
            return n;
        }

        var pageMap = new Dictionary<string, int>(StringComparer.Ordinal);
        if (json["pages"] is JsonArray pages)
        {
            for (int i = 0; i < pages.Count; i++)
            {
                if (pages[i]?["object"]?.ToString() is { } objRef)
                    pageMap[objRef] = i + 1;
            }
        }

        var catalog = Resolve(objects["trailer"]?["value"]?["/Root"]) as JsonObject;
        var names = Resolve(catalog?["/Names"]) as JsonObject;
        var templatesTree = Resolve(names?["/Templates"]) as JsonObject;
        if (templatesTree is null) return [];

        var list = new List<PageTemplateEntry>();
        CollectFromNameTree(templatesTree, Resolve, pageMap, list, []);
        return list;
    }

    private static void CollectFromNameTree(
        JsonObject node,
        Func<JsonNode?, JsonNode?> resolve,
        Dictionary<string, int> pageMap,
        List<PageTemplateEntry> output,
        HashSet<JsonObject> visited)
    {
        if (!visited.Add(node)) return;

        if (resolve(node["/Names"]) is JsonArray pairs)
        {
            for (int i = 0; i + 1 < pairs.Count; i += 2)
            {
                var rawName = pairs[i]?.ToString() ?? "";
                var name = rawName.StartsWith("u:", StringComparison.Ordinal) ? rawName[2..] : rawName;
                var valRef = pairs[i + 1]?.ToString() ?? "";
                var sp = valRef.IndexOf(' ');
                int objNum = sp > 0 && int.TryParse(valRef[..sp], out var num) ? num : 0;
                int pageNum = pageMap.TryGetValue(valRef, out var p) ? p : 0;
                if (!string.IsNullOrEmpty(name) && objNum > 0)
                    output.Add(new PageTemplateEntry(name, objNum, pageNum));
            }
        }

        if (resolve(node["/Kids"]) is JsonArray kids)
        {
            foreach (var kidRef in kids)
            {
                if (resolve(kidRef) is JsonObject kid)
                    CollectFromNameTree(kid, resolve, pageMap, output, visited);
            }
        }
    }

    public static void DefineTemplateFromPage(
        string sourcePdf,
        string destinationPdf,
        int pageNumber1Based,
        string templateName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(templateName))
            throw new ArgumentException("Informe um nome para o modelo de página.", nameof(templateName));
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var stage = Directory.CreateTempSubdirectory("pdfstudio-tpl-");
        try
        {
            var expanded = Path.Combine(stage.FullName, "expanded.pdf");
            var stagedOut = Path.Combine(stage.FullName, "with-tpl.pdf");
            var qpdf = new QpdfTool();
            var prep = qpdf.Run([fullSource, "--object-streams=disable", expanded], ct);
            if (!prep.Success) throw new IOException(prep.StandardError.Trim());

            var pagesJson = JsonNode.Parse(qpdf.Run(["--json", "--json-key=pages", expanded], ct).StandardOutput)!["pages"]!.AsArray();
            if (pageNumber1Based < 1 || pageNumber1Based > pagesJson.Count)
                throw new ArgumentOutOfRangeException(nameof(pageNumber1Based));

            var pageRef = pagesJson[pageNumber1Based - 1]!["object"]!.ToString();
            int targetPageObj = int.Parse(pageRef[..pageRef.IndexOf(' ')]);

            var existing = ListTemplates(expanded, ct)
                .ToDictionary(t => t.Name, t => t.PageObjectNumber, StringComparer.Ordinal);
            existing[templateName.Trim()] = targetPageObj;

            var expandedBytes = File.ReadAllBytes(expanded);
            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(expandedBytes);
            int rootObjNum = reader.RootObjectNumber();
            var catalogDict = reader.DictionaryOf(rootObjNum)
                ?? throw new InvalidDataException("Catálogo PDF ausente.");
            int nextObjNum = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(expandedBytes), reader.HighestIndexedObject)) + 1;

            int tplTreeObj = nextObjNum++;
            var sortedNames = existing.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{PdfLiteral(kv.Key)} {kv.Value} 0 R");
            var tplTreeDict = $"<< /Names [{string.Join(" ", sortedNames)}] >>";

            var objects = new List<(int ObjNum, byte[] BodyBytes)>
            {
                (tplTreeObj, Encoding.Latin1.GetBytes($"{tplTreeObj} 0 obj\n{tplTreeDict}\nendobj\n"))
            };

            string updatedCatalog;
            if (PdfDictionaryText.FindTopLevelKey(catalogDict, "Names") >= 0)
            {
                var namesDict = reader.DictionaryOf(ResolveNamesObjNum(catalogDict, reader));
                if (!string.IsNullOrEmpty(namesDict))
                {
                    int namesObj = ResolveNamesObjNum(catalogDict, reader);
                    var updatedNames = PdfAEngine.SetEntry(namesDict, "Templates", $"{tplTreeObj} 0 R");
                    objects.Add((namesObj, Encoding.Latin1.GetBytes($"{namesObj} {reader.GenerationOf(namesObj)} obj\n{updatedNames}\nendobj\n")));
                    updatedCatalog = catalogDict;
                }
                else
                {
                    int namesObj = nextObjNum++;
                    objects.Add((namesObj, Encoding.Latin1.GetBytes($"{namesObj} 0 obj\n<< /Templates {tplTreeObj} 0 R >>\nendobj\n")));
                    updatedCatalog = PdfAEngine.SetEntry(catalogDict, "Names", $"{namesObj} 0 R");
                    objects.Add((rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n")));
                }
            }
            else
            {
                int namesObj = nextObjNum++;
                objects.Add((namesObj, Encoding.Latin1.GetBytes($"{namesObj} 0 obj\n<< /Templates {tplTreeObj} 0 R >>\nendobj\n")));
                updatedCatalog = PdfAEngine.SetEntry(catalogDict, "Names", $"{namesObj} 0 R");
                objects.Add((rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n")));
            }

            PdfAEngine.AppendIncrementalObjects(expandedBytes, stagedOut, objects, nextObjNum - 1, rootObjNum, reader);

            var check = qpdf.Run(["--check", stagedOut], ct);
            if (!check.Success)
                throw new InvalidDataException($"Falha ao validar modelo de página: {check.StandardError}");

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(stagedOut, fullDest, overwrite: true);
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    public static int SpawnTemplatePage(
        string sourcePdf,
        string destinationPdf,
        string templateName,
        int insertAtPage1Based,
        CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var templates = ListTemplates(fullSource, ct);
        var target = templates.FirstOrDefault(t => string.Equals(t.Name, templateName.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Modelo de página '{templateName}' não encontrado.");

        if (target.PageNumber1Based <= 0)
            throw new InvalidOperationException($"O modelo '{templateName}' não está associado a uma página válida.");

        int pageCount;
        using (var doc = PdfDocument.Open(fullSource))
            pageCount = doc.NumberOfPages;

        int insertAt = Math.Clamp(insertAtPage1Based, 1, pageCount + 1);
        int tplPage = target.PageNumber1Based;

        var stage = Directory.CreateTempSubdirectory("pdfstudio-spawn-");
        try
        {
            var spawnedRaw = Path.Combine(stage.FullName, "spawned-raw.pdf");
            var args = new List<string> { fullSource, "--pages" };
            if (insertAt <= 1)
                args.AddRange([fullSource, tplPage.ToString(), fullSource, "1-z"]);
            else if (insertAt > pageCount)
                args.AddRange([fullSource, "1-z", fullSource, tplPage.ToString()]);
            else
                args.AddRange([fullSource, $"1-{insertAt - 1}", fullSource, tplPage.ToString(), fullSource, $"{insertAt}-z"]);
            args.AddRange(["--", spawnedRaw]);

            var qpdf = new QpdfTool();
            var res = qpdf.Run(args.ToArray(), ct);
            if (!res.Success)
                throw new IOException(string.IsNullOrWhiteSpace(res.StandardError) ? "Falha ao instanciar página modelo." : res.StandardError.Trim());

            // Preserva todos os modelos nomeados no catálogo após clonagem com --pages
            string current = spawnedRaw;
            int stepIdx = 0;
            foreach (var entry in templates)
            {
                if (entry.PageNumber1Based <= 0) continue;
                int shiftedPage = insertAt <= entry.PageNumber1Based ? entry.PageNumber1Based + 1 : entry.PageNumber1Based;
                var next = Path.Combine(stage.FullName, $"tpl-{++stepIdx}.pdf");
                DefineTemplateFromPage(current, next, shiftedPage, entry.Name, ct);
                current = next;
            }

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(current, fullDest, overwrite: true);
            return pageCount + 1;
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    private static int ResolveNamesObjNum(string catalogDict, PdfTextObjectReader reader)
    {
        int keyPos = PdfDictionaryText.FindTopLevelKey(catalogDict, "Names");
        if (keyPos < 0) return 0;
        var tail = catalogDict[(keyPos + 6)..].TrimStart();
        var sp = tail.IndexOf(' ');
        if (sp > 0 && int.TryParse(tail[..sp], out int num) && reader.DictionaryOf(num) is not null)
            return num;
        return 0;
    }

    private static string PdfLiteral(string text) =>
        "(" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
                  .Replace("(", "\\(", StringComparison.Ordinal)
                  .Replace(")", "\\)", StringComparison.Ordinal) + ")";
}
