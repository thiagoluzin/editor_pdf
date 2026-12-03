using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Compliance;

public sealed record ReferenceXObjectEntry(
    string XObjectName,
    int ObjectNumber,
    string TargetFileName,
    int TargetPageIndex0Based,
    string? ResolvedLocalPath,
    bool TargetExists);

/// <summary>
/// Cria, inspeciona e resolve com segurança objetos externos PDF/X-5 (/Ref Reference XObjects).
/// </summary>
public static class PdfX5ReferenceXObjects
{
    public static IReadOnlyList<ReferenceXObjectEntry> ListReferences(string pdfPath, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);
        var hostDir = Path.GetFullPath(Path.GetDirectoryName(full)!);

        var qpdf = new QpdfTool();
        var res = qpdf.Run(["--json", "--json-key=qpdf", "--json-stream-data=none", full], ct);
        if (string.IsNullOrWhiteSpace(res.StandardOutput))
            throw new IOException(string.IsNullOrWhiteSpace(res.StandardError) ? "Falha ao inspecionar PDF." : res.StandardError.Trim());

        var objects = JsonNode.Parse(res.StandardOutput)?["qpdf"]?[1]?.AsObject();
        if (objects is null) return [];

        JsonNode? Resolve(JsonNode? node)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var r) && r.EndsWith(" R", StringComparison.Ordinal))
            {
                var entry = objects["obj:" + r];
                return entry?["value"] ?? entry?["stream"]?["dict"];
            }
            return node;
        }

        var xobjNamesByObj = new Dictionary<int, string>();
        foreach (var (key, node) in objects)
        {
            if (!key.StartsWith("obj:", StringComparison.Ordinal)) continue;
            var dict = (node?["value"] ?? node?["stream"]?["dict"]) as JsonObject;
            if (dict is null || (string?)dict["/Type"] != "/Page") continue;

            var resources = Resolve(dict["/Resources"]) as JsonObject;
            var xobjs = Resolve(resources?["/XObject"]) as JsonObject;
            if (xobjs is null) continue;
            foreach (var (name, val) in xobjs)
            {
                var r = val?.ToString() ?? "";
                var sp = r.IndexOf(' ');
                if (sp > 0 && int.TryParse(r[..sp], out int objNum))
                    xobjNamesByObj[objNum] = name.TrimStart('/');
            }
        }

        var entries = new List<ReferenceXObjectEntry>();
        foreach (var (key, node) in objects)
        {
            if (!key.StartsWith("obj:", StringComparison.Ordinal)) continue;
            var dict = (node?["value"] ?? node?["stream"]?["dict"]) as JsonObject;
            if (dict is null || (string?)dict["/Subtype"] != "/Form") continue;
            if (Resolve(dict["/Ref"]) is not JsonObject refDict) continue;

            var fileNode = Resolve(refDict["/F"]);
            string targetFile = "";
            if (fileNode is JsonObject filespec)
                targetFile = Unwrap(filespec["/UF"]?.ToString() ?? filespec["/F"]?.ToString());
            else if (fileNode is JsonValue fv)
                targetFile = Unwrap(fv.ToString());

            int pageIdx = (int?)refDict["/Page"] ?? 0;
            var rawObj = key[4..];
            int objNum = int.Parse(rawObj[..rawObj.IndexOf(' ')], CultureInfo.InvariantCulture);
            string xname = xobjNamesByObj.TryGetValue(objNum, out var foundName) ? foundName : $"Form{objNum}";

            var resolved = ResolveSafeTarget(hostDir, targetFile);
            bool exists = resolved is not null && File.Exists(resolved);
            entries.Add(new ReferenceXObjectEntry(xname, objNum, targetFile, pageIdx, resolved, exists));
        }

        return entries;
    }

    public static void EmbedReferenceXObject(
        string hostPdf,
        string destinationPdf,
        string externalTargetFileName,
        int targetPageIndex0Based = 0,
        float x = 36f,
        float y = 36f,
        float width = 200f,
        float height = 140f,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(externalTargetFileName))
            throw new ArgumentException("Informe o arquivo externo de destino.", nameof(externalTargetFileName));
        if (externalTargetFileName.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(externalTargetFileName))
            throw new ArgumentException("O destino de Reference XObject deve ser um caminho relativo seguro dentro da mesma pasta.", nameof(externalTargetFileName));

        var fullHost = Path.GetFullPath(hostPdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullHost)) throw new FileNotFoundException("PDF base não encontrado.", fullHost);
        if (string.Equals(fullHost, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var stage = Directory.CreateTempSubdirectory("pdfstudio-refx-");
        try
        {
            var unpacked = Path.Combine(stage.FullName, "unpacked.pdf");
            var stagedOut = Path.Combine(stage.FullName, "refx.pdf");
            var qpdf = new QpdfTool();
            var prep = qpdf.Run([fullHost, "--object-streams=disable", unpacked], ct);
            if (!prep.Success) throw new IOException(prep.StandardError.Trim());

            var pagesJson = JsonNode.Parse(qpdf.Run(["--json", "--json-key=pages", unpacked], ct).StandardOutput)!["pages"]!.AsArray();
            var pageRef = pagesJson[0]!["object"]!.ToString();
            int pageObj = int.Parse(pageRef[..pageRef.IndexOf(' ')], CultureInfo.InvariantCulture);

            var baseBytes = File.ReadAllBytes(unpacked);
            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(baseBytes);
            int rootObj = reader.RootObjectNumber();
            var pageDict = reader.DictionaryOf(pageObj) ?? throw new InvalidDataException("Dicionário da página 1 ausente.");
            int nextObj = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(baseBytes), reader.HighestIndexedObject)) + 1;

            int refXObj = nextObj++;
            int drawStreamObj = nextObj++;
            string xName = "RefX1";
            var cleanTarget = externalTargetFileName.Replace('\\', '/').Trim();
            var escFile = PdfLiteral(cleanTarget);

            var proxyBytes = Encoding.ASCII.GetBytes(
                FormattableString.Invariant($"q 0.6 G 1 w 0 0 {width:0.##} {height:0.##} re S Q"));
            var formDict = FormattableString.Invariant(
                $"<< /Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 {width:0.##} {height:0.##}] /Ref << /F << /Type /Filespec /F {escFile} /UF {escFile} >> /Page {Math.Max(0, targetPageIndex0Based)} >> /Length {proxyBytes.Length} >>");

            var drawBytes = Encoding.ASCII.GetBytes(
                FormattableString.Invariant($"q 1 0 0 1 {x:0.##} {y:0.##} cm /{xName} Do Q\n"));

            var updates = new List<(int ObjNum, byte[] BodyBytes)>
            {
                (refXObj, PdfAEngine.BuildStreamObjBytes(refXObj, formDict, proxyBytes)),
                (drawStreamObj, PdfAEngine.BuildStreamObjBytes(drawStreamObj, $"<< /Length {drawBytes.Length} >>", drawBytes))
            };

            var updatedPage = pageDict;
            int resAt = PdfDictionaryText.FindTopLevelKey(updatedPage, "Resources");
            if (resAt >= 0)
            {
                var resTail = updatedPage[resAt..].TrimStart();
                if (resTail.StartsWith("<<", StringComparison.Ordinal))
                {
                    var resDict = PdfDictionaryText.ReadBalancedDictionary(resTail, 0) ?? "<< >>";
                    var updatedRes = AddXObjectToResources(resDict, xName, refXObj, reader, updates);
                    updatedPage = PdfAEngine.SetEntry(updatedPage, "Resources", updatedRes);
                }
                else
                {
                    var (resObjNum, _) = PdfDictionaryText.ReadReference(resTail, 0);
                    var resDict = resObjNum > 0 ? reader.DictionaryOf(resObjNum) : null;
                    if (!string.IsNullOrEmpty(resDict))
                    {
                        var updatedRes = AddXObjectToResources(resDict, xName, refXObj, reader, updates);
                        updates.Add((resObjNum, Encoding.Latin1.GetBytes($"{resObjNum} {reader.GenerationOf(resObjNum)} obj\n{updatedRes}\nendobj\n")));
                    }
                    else
                    {
                        updatedPage = PdfAEngine.SetEntry(updatedPage, "Resources", $"<< /XObject << /{xName} {refXObj} 0 R >> >>");
                    }
                }
            }
            else
            {
                updatedPage = PdfAEngine.SetEntry(updatedPage, "Resources", $"<< /XObject << /{xName} {refXObj} 0 R >> >>");
            }

            int contentsAt = PdfDictionaryText.FindTopLevelKey(updatedPage, "Contents");
            if (contentsAt >= 0)
            {
                var cTail = updatedPage[contentsAt..].TrimStart();
                if (cTail.StartsWith("[", StringComparison.Ordinal))
                {
                    int close = cTail.IndexOf(']');
                    var inner = cTail[1..close].Trim();
                    updatedPage = PdfAEngine.SetEntry(updatedPage, "Contents", $"[{inner} {drawStreamObj} 0 R]");
                }
                else
                {
                    var (cObj, cGen) = PdfDictionaryText.ReadReference(cTail, 0);
                    updatedPage = PdfAEngine.SetEntry(updatedPage, "Contents", cObj > 0
                        ? $"[{cObj} {cGen} R {drawStreamObj} 0 R]"
                        : $"[{drawStreamObj} 0 R]");
                }
            }
            else
            {
                updatedPage = PdfAEngine.SetEntry(updatedPage, "Contents", $"{drawStreamObj} 0 R");
            }

            updates.Add((pageObj, Encoding.Latin1.GetBytes($"{pageObj} {reader.GenerationOf(pageObj)} obj\n{updatedPage}\nendobj\n")));
            PdfAEngine.AppendIncrementalObjects(baseBytes, stagedOut, updates, nextObj - 1, rootObj, reader);

            var check = qpdf.Run(["--check", stagedOut], ct);
            if (!check.Success) throw new InvalidDataException(check.StandardError.Trim());

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(stagedOut, fullDest, overwrite: true);
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    private static string AddXObjectToResources(
        string resDict,
        string xName,
        int refXObj,
        PdfTextObjectReader reader,
        List<(int ObjNum, byte[] BodyBytes)> updates)
    {
        int xAt = PdfDictionaryText.FindTopLevelKey(resDict, "XObject");
        if (xAt < 0)
            return PdfAEngine.SetEntry(resDict, "XObject", $"<< /{xName} {refXObj} 0 R >>");

        var xTail = resDict[xAt..].TrimStart();
        if (xTail.StartsWith("<<", StringComparison.Ordinal))
        {
            var xDict = PdfDictionaryText.ReadBalancedDictionary(xTail, 0) ?? "<< >>";
            var updatedX = PdfAEngine.SetEntry(xDict, xName, $"{refXObj} 0 R");
            return PdfAEngine.SetEntry(resDict, "XObject", updatedX);
        }

        var (xObjNum, _) = PdfDictionaryText.ReadReference(xTail, 0);
        if (xObjNum > 0 && reader.DictionaryOf(xObjNum) is { } indirectX)
        {
            var updatedX = PdfAEngine.SetEntry(indirectX, xName, $"{refXObj} 0 R");
            updates.Add((xObjNum, Encoding.Latin1.GetBytes($"{xObjNum} {reader.GenerationOf(xObjNum)} obj\n{updatedX}\nendobj\n")));
            return resDict;
        }

        return PdfAEngine.SetEntry(resDict, "XObject", $"<< /{xName} {refXObj} 0 R >>");
    }

    private static string? ResolveSafeTarget(string hostDir, string target)
    {
        if (string.IsNullOrWhiteSpace(target) || Path.IsPathRooted(target) || target.Contains("..", StringComparison.Ordinal))
            return null;
        var candidate = Path.GetFullPath(Path.Combine(hostDir, target));
        return candidate.StartsWith(hostDir, StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }

    private static string Unwrap(string? raw) =>
        string.IsNullOrEmpty(raw) ? "" : raw.StartsWith("u:", StringComparison.Ordinal) ? raw[2..] : raw;

    private static string PdfLiteral(string text) =>
        "(" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
                  .Replace("(", "\\(", StringComparison.Ordinal)
                  .Replace(")", "\\)", StringComparison.Ordinal) + ")";
}
