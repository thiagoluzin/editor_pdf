using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Pdf;

public sealed record DPartNode(
    string? Title,
    int StartPage,
    int EndPage,
    IReadOnlyDictionary<string, string>? Metadata = null,
    IReadOnlyList<DPartNode>? Children = null);

public sealed record DPartDocumentStructure(
    IReadOnlyList<string> NodeNameList,
    DPartNode Root);

/// <summary>
/// Leitura, escrita e remoção de partes de documento PDF 2.0 (/DPartRoot, /DPart e metadados /DPM).
/// </summary>
public static class PdfDocumentParts
{
    public static DPartDocumentStructure? Read(string pdfPath, CancellationToken ct = default)
    {
        var fullPath = Path.GetFullPath(pdfPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("PDF não encontrado.", fullPath);

        var qpdf = new QpdfTool();
        var result = qpdf.Run(["--json", "--json-key=qpdf", "--json-key=pages", "--json-stream-data=none", fullPath], ct);
        if (!result.Success) throw new IOException(string.IsNullOrWhiteSpace(result.StandardError) ? "Falha ao ler PDF." : result.StandardError.Trim());

        var json = JsonNode.Parse(result.StandardOutput) ?? throw new InvalidDataException("JSON qpdf inválido.");
        var objects = json["qpdf"]![1]!.AsObject();
        JsonNode? Resolve(JsonNode? node)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var r) && r.EndsWith(" R", StringComparison.Ordinal))
            {
                var entry = objects["obj:" + r];
                return entry?["value"] ?? entry?["stream"]?["dict"];
            }
            return node;
        }

        var pageRefToNumber = new Dictionary<string, int>(StringComparer.Ordinal);
        if (json["pages"] is JsonArray pagesArr)
        {
            for (int i = 0; i < pagesArr.Count; i++)
            {
                if (pagesArr[i]?["object"]?.ToString() is { } objRef)
                    pageRefToNumber[objRef] = i + 1;
            }
        }

        var rootRef = objects["trailer"]?["value"]?["/Root"];
        if (Resolve(rootRef) is not JsonObject catalog) return null;
        if (Resolve(catalog["/DPartRoot"]) is not JsonObject dpartRoot) return null;

        var nodeNames = new List<string>();
        if (Resolve(dpartRoot["/NodeNameList"]) is JsonArray nameList)
        {
            foreach (var item in nameList)
            {
                var raw = item?.ToString();
                if (!string.IsNullOrWhiteSpace(raw))
                    nodeNames.Add(raw.StartsWith('/') ? raw[1..] : raw);
            }
        }

        if (Resolve(dpartRoot["/DPartRootNode"]) is not JsonObject rootDPart)
            return new DPartDocumentStructure(nodeNames, new DPartNode(null, 0, 0));

        var parsedRoot = ReadNode(rootDPart, Resolve, pageRefToNumber, []);
        return new DPartDocumentStructure(nodeNames, parsedRoot);
    }

    private static DPartNode ReadNode(
        JsonObject dict,
        Func<JsonNode?, JsonNode?> resolve,
        Dictionary<string, int> pageRefToNumber,
        HashSet<JsonObject> visited)
    {
        if (!visited.Add(dict))
            return new DPartNode(null, 0, 0);

        Dictionary<string, string>? metadata = null;
        string? title = null;
        if (resolve(dict["/DPM"]) is JsonObject dpm)
        {
            metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in dpm)
            {
                var cleanKey = k.StartsWith('/') ? k[1..] : k;
                var val = UnwrapQpdfString(v?.ToString());
                metadata[cleanKey] = val;
                if (string.Equals(cleanKey, "Title", StringComparison.OrdinalIgnoreCase))
                    title = val;
            }
        }

        int startPage = 0, endPage = 0;
        if (resolve(dict["/Pages"]) is JsonArray pageArr && pageArr.Count > 0)
        {
            var nums = pageArr
                .Select(n => n?.ToString() is { } s && pageRefToNumber.TryGetValue(s, out var p) ? p : 0)
                .Where(p => p > 0)
                .ToArray();
            if (nums.Length > 0)
            {
                startPage = nums.Min();
                endPage = nums.Max();
            }
        }

        List<DPartNode>? children = null;
        if (resolve(dict["/DParts"]) is JsonArray kidsArr && kidsArr.Count > 0)
        {
            children = [];
            foreach (var kidRef in kidsArr)
            {
                if (resolve(kidRef) is JsonObject kidDict)
                    children.Add(ReadNode(kidDict, resolve, pageRefToNumber, visited));
            }
        }

        if (startPage == 0 && children is { Count: > 0 })
        {
            var validKids = children.Where(c => c.StartPage > 0).ToArray();
            if (validKids.Length > 0)
            {
                startPage = validKids.Min(c => c.StartPage);
                endPage = validKids.Max(c => c.EndPage);
            }
        }

        return new DPartNode(
            title,
            startPage,
            endPage,
            metadata is { Count: > 0 } ? metadata : null,
            children is { Count: > 0 } ? children : null);
    }

    public static void WriteToCopy(
        string sourcePdf,
        string destinationPdf,
        DPartDocumentStructure structure,
        CancellationToken ct = default,
        bool setPdf20Version = true)
    {
        ArgumentNullException.ThrowIfNull(structure);
        if (structure.NodeNameList is not { Count: > 0 })
            throw new ArgumentException("Informe NodeNameList com pelo menos um nível.", nameof(structure));
        ArgumentNullException.ThrowIfNull(structure.Root);

        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var stageDir = Directory.CreateTempSubdirectory("pdfstudio-dpart-");
        try
        {
            var expandedPdf = Path.Combine(stageDir.FullName, "expanded.pdf");
            var stagedOut = Path.Combine(stageDir.FullName, "dpart.pdf");

            var qpdf = new QpdfTool();
            var prepArgs = new List<string> { fullSource };
            if (setPdf20Version) prepArgs.Add("--min-version=2.0");
            prepArgs.Add("--object-streams=disable");
            prepArgs.Add(expandedPdf);
            var prep = qpdf.Run(prepArgs.ToArray(), ct);
            if (!prep.Success)
                throw new IOException(string.IsNullOrWhiteSpace(prep.StandardError) ? "Falha ao preparar PDF 2.0." : prep.StandardError.Trim());

            var pagesJsonRes = qpdf.Run(["--json", "--json-key=pages", expandedPdf], ct);
            if (!pagesJsonRes.Success)
                throw new IOException(pagesJsonRes.StandardError.Trim());

            var pageObjNums = new List<int>();
            var pagesNode = JsonNode.Parse(pagesJsonRes.StandardOutput)?["pages"]?.AsArray()
                ?? throw new InvalidDataException("Lista de páginas ausente.");
            foreach (var entry in pagesNode)
            {
                var objRef = entry?["object"]?.ToString() ?? throw new InvalidDataException("Referência de página inválida.");
                var sp = objRef.IndexOf(' ');
                pageObjNums.Add(int.Parse(sp > 0 ? objRef[..sp] : objRef));
            }

            var sourceBytes = File.ReadAllBytes(expandedPdf);
            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
            int rootObjNum = reader.RootObjectNumber();
            var catalogDict = reader.DictionaryOf(rootObjNum)
                ?? throw new InvalidDataException("Catálogo PDF ausente.");
            int nextObjNum = Math.Max(
                reader.HighestIndexedObject,
                PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(sourceBytes), reader.HighestIndexedObject)) + 1;

            int AllocateObj() => nextObjNum++;

            int dpartRootObjNum = AllocateObj();
            var pageToLeafDPart = new Dictionary<int, int>();
            var objects = new List<(int ObjNum, byte[] BodyBytes)>();

            int EmitDPartNode(DPartNode node, int? parentObjNum)
            {
                ct.ThrowIfCancellationRequested();
                int objNum = AllocateObj();

                var sb = new StringBuilder();
                sb.Append("<< /Type /DPart");
                if (parentObjNum.HasValue)
                    sb.Append($" /Parent {parentObjNum.Value} 0 R");

                if (node.Children is { Count: > 0 })
                {
                    var childIds = new List<int>(node.Children.Count);
                    foreach (var child in node.Children)
                        childIds.Add(EmitDPartNode(child, objNum));
                    sb.Append(" /DParts [");
                    sb.Append(string.Join(" ", childIds.Select(id => $"{id} 0 R")));
                    sb.Append(']');
                }
                else if (node.StartPage >= 1 && node.EndPage >= node.StartPage)
                {
                    if (node.EndPage > pageObjNums.Count)
                        throw new ArgumentOutOfRangeException(nameof(structure), $"Intervalo de páginas {node.StartPage}..{node.EndPage} excede o documento ({pageObjNums.Count} páginas).");

                    sb.Append(" /Pages [");
                    for (int p = node.StartPage; p <= node.EndPage; p++)
                    {
                        int pObj = pageObjNums[p - 1];
                        if (p > node.StartPage) sb.Append(' ');
                        sb.Append($"{pObj} 0 R");
                        pageToLeafDPart[pObj] = objNum;
                    }
                    sb.Append(']');
                }

                var dpm = node.Metadata is not null
                    ? new Dictionary<string, string>(node.Metadata, StringComparer.Ordinal)
                    : new Dictionary<string, string>(StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(node.Title) && !dpm.ContainsKey("Title"))
                    dpm["Title"] = node.Title!;

                if (dpm.Count > 0)
                {
                    sb.Append(" /DPM <<");
                    foreach (var (k, v) in dpm)
                        sb.Append($" /{EscapeName(k)} {PdfLiteralString(v)}");
                    sb.Append(" >>");
                }

                sb.Append(" >>");
                objects.Add((objNum, Encoding.Latin1.GetBytes($"{objNum} 0 obj\n{sb}\nendobj\n")));
                return objNum;
            }

            int rootDPartObjNum = EmitDPartNode(structure.Root, null);
            var namesLit = string.Join(" ", structure.NodeNameList.Select(n => "/" + EscapeName(n)));
            var dpartRootDict = $"<< /Type /DPartRoot /NodeNameList [{namesLit}] /DPartRootNode {rootDPartObjNum} 0 R >>";
            objects.Add((dpartRootObjNum, Encoding.Latin1.GetBytes($"{dpartRootObjNum} 0 obj\n{dpartRootDict}\nendobj\n")));

            foreach (var (pageObjNum, leafDPartObj) in pageToLeafDPart)
            {
                var pageDict = reader.DictionaryOf(pageObjNum)
                    ?? throw new InvalidDataException($"Dicionário da página {pageObjNum} ausente.");
                var updatedPage = PdfAEngine.SetEntry(pageDict, "DPart", $"{leafDPartObj} 0 R");
                objects.Add((pageObjNum, Encoding.Latin1.GetBytes($"{pageObjNum} {reader.GenerationOf(pageObjNum)} obj\n{updatedPage}\nendobj\n")));
            }

            var updatedCatalog = PdfAEngine.SetEntry(catalogDict, "DPartRoot", $"{dpartRootObjNum} 0 R");
            if (setPdf20Version)
                updatedCatalog = PdfAEngine.SetEntry(updatedCatalog, "Version", "/2.0");
            objects.Add((rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n")));

            PdfAEngine.AppendIncrementalObjects(sourceBytes, stagedOut, objects, nextObjNum - 1, rootObjNum, reader);

            var check = qpdf.Run(["--check", stagedOut], ct);
            if (!check.Success)
                throw new InvalidDataException($"PDF com /DPartRoot falhou na verificação: {check.StandardError}");

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(stagedOut, fullDest, overwrite: true);
        }
        finally
        {
            try { stageDir.Delete(recursive: true); } catch { }
        }
    }

    public static void RemoveFromCopy(string sourcePdf, string destinationPdf, CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var stageDir = Directory.CreateTempSubdirectory("pdfstudio-rmdpart-");
        try
        {
            var qpdf = new QpdfTool();
            var infoRes = qpdf.Run(["--json-output", "--json-stream-data=none", fullSource], ct);
            if (!infoRes.Success)
                throw new IOException(infoRes.StandardError.Trim());

            var rootJson = JsonNode.Parse(infoRes.StandardOutput)!;
            var objects = rootJson["qpdf"]![1]!.AsObject();
            var updates = new JsonObject();

            var rootRef = objects["trailer"]?["value"]?["/Root"]?.ToString();
            if (!string.IsNullOrWhiteSpace(rootRef) && objects["obj:" + rootRef]?["value"] is JsonObject catObj && catObj["/DPartRoot"] is not null)
            {
                catObj.Remove("/DPartRoot");
                updates["obj:" + rootRef] = objects["obj:" + rootRef]!.DeepClone();
            }

            foreach (var (key, node) in objects)
            {
                if (!key.StartsWith("obj:", StringComparison.Ordinal)) continue;
                if (node?["value"] is JsonObject dict && (string?)dict["/Type"] == "/Page" && dict["/DPart"] is not null)
                {
                    dict.Remove("/DPart");
                    updates[key] = node.DeepClone();
                }
            }

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

            if (updates.Count == 0)
            {
                File.Copy(fullSource, fullDest, overwrite: true);
                return;
            }

            var patchPath = Path.Combine(stageDir.FullName, "patch.json");
            var stagedOut = Path.Combine(stageDir.FullName, "cleaned.pdf");
            File.WriteAllText(patchPath, new JsonObject
            {
                ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, updates)
            }.ToJsonString());

            var applied = qpdf.Run([fullSource, "--update-from-json=" + patchPath, stagedOut], ct);
            if (!applied.Success)
                throw new IOException(applied.StandardError.Trim());

            File.Move(stagedOut, fullDest, overwrite: true);
        }
        finally
        {
            try { stageDir.Delete(recursive: true); } catch { }
        }
    }

    private static string UnwrapQpdfString(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        return raw.StartsWith("u:", StringComparison.Ordinal) ? raw[2..] : raw;
    }

    private static string EscapeName(string name)
    {
        var clean = name.Trim().TrimStart('/');
        return clean.Replace(" ", "#20", StringComparison.Ordinal);
    }

    private static string PdfLiteralString(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('(');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '(': sb.Append(@"\("); break;
                case ')': sb.Append(@"\)"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\n': sb.Append(@"\n"); break;
                default:
                    if (c < 127) sb.Append(c);
                    else sb.Append('?');
                    break;
            }
        }
        sb.Append(')');
        return sb.ToString();
    }
}
