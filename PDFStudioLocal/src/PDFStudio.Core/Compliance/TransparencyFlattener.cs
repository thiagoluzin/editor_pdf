using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Compliance;

public sealed record TransparencyFinding(string ObjectId, int? PageNumber, string Reason);

public sealed record TransparencyPageSummary(int PageNumber, int TransparentObjectCount, IReadOnlyList<string> Reasons);

public sealed record TransparencyInspectionReport(
    int PageCount,
    int TotalTransparentObjects,
    IReadOnlyList<TransparencyPageSummary> Pages,
    IReadOnlyList<TransparencyFinding> Findings)
{
    public bool HasTransparency => TotalTransparentObjects > 0;
}

/// <summary>
/// Inspetor e achatador de transparências PDF (PDF 1.4+ /CA, /ca, /SMask, /BM, /Group /Transparency → PDF 1.3 opaco).
/// </summary>
public static class TransparencyFlattener
{
    public static IReadOnlyList<int> SupportedResolutions { get; } = [150, 300, 600];

    public static TransparencyInspectionReport Inspect(string pdfPath, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        var result = new QpdfTool().Run(
            ["--warning-exit-0", "--json", "--json-key=qpdf", "--json-key=pages", "--json-stream-data=none", Path.GetFullPath(pdfPath)],
            token);
        if (!result.Success) throw new IOException(result.StandardError.Trim());

        var json = JsonNode.Parse(result.StandardOutput) ?? throw new InvalidDataException("O PDF não pôde ser lido.");
        var objects = json["qpdf"]![1]!.AsObject();
        var pages = json["pages"]?.AsArray() ?? [];

        JsonObject? Resolve(JsonNode? node)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var id) && id.EndsWith(" R", StringComparison.Ordinal))
            {
                var obj = objects["obj:" + id];
                return (obj?["value"] ?? obj?["stream"]?["dict"]) as JsonObject;
            }
            return node as JsonObject;
        }

        var objectToPage = new Dictionary<string, int>(StringComparer.Ordinal);
        void MapRef(JsonNode? node, int pageNumber)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var id) && id.EndsWith(" R", StringComparison.Ordinal))
                objectToPage.TryAdd(id, pageNumber);
        }

        int pageNumber = 0;
        foreach (var entry in pages)
        {
            pageNumber++;
            if (entry?["object"] is not JsonValue pageRef || !pageRef.TryGetValue<string>(out var pageId)) continue;
            objectToPage.TryAdd(pageId, pageNumber);
            var pageDict = Resolve(pageRef);
            if (pageDict is null) continue;
            MapRef(pageDict["/Group"], pageNumber);
            if (pageDict["/Annots"] is JsonArray annots)
                foreach (var a in annots) MapRef(a, pageNumber);
            if (Resolve(pageDict["/Resources"]) is { } resources)
            {
                foreach (var resKey in new[] { "/ExtGState", "/XObject", "/Pattern", "/Shading" })
                {
                    if (Resolve(resources[resKey]) is not { } resDict) continue;
                    foreach (var (_, val) in resDict)
                    {
                        MapRef(val, pageNumber);
                        if (Resolve(val) is { } nestedDict)
                        {
                            MapRef(nestedDict["/Group"], pageNumber);
                            MapRef(nestedDict["/SMask"], pageNumber);
                        }
                    }
                }
            }
        }

        var findings = new List<TransparencyFinding>();
        foreach (var (key, value) in objects)
        {
            token.ThrowIfCancellationRequested();
            if (!key.StartsWith("obj:", StringComparison.Ordinal)) continue;
            if ((value?["value"] ?? value?["stream"]?["dict"]) is not JsonObject dict) continue;

            var objId = key[4..];
            var reasons = new List<string>();
            if (OpacityBelowOne(dict["/CA"])) reasons.Add($"opacidade de contorno (/CA = {dict["/CA"]})");
            if (OpacityBelowOne(dict["/ca"])) reasons.Add($"opacidade de preenchimento (/ca = {dict["/ca"]})");
            if (dict["/SMask"] is { } smask && smask.ToString() != "/None") reasons.Add("máscara suave (/SMask)");
            if ((Resolve(dict["/Group"]) ?? dict["/Group"] as JsonObject)?["/S"]?.ToString() == "/Transparency")
                reasons.Add("grupo de transparência (/Group /Transparency)");
            if (HasNonNormalBlendMode(dict["/BM"]))
                reasons.Add($"modo de mesclagem ({dict["/BM"]})");

            if (reasons.Count == 0) continue;
            int? mappedPage = objectToPage.TryGetValue(objId, out int p) ? p : null;
            findings.Add(new TransparencyFinding(objId, mappedPage, string.Join(", ", reasons)));
        }

        var pageSummaries = findings
            .Where(f => f.PageNumber.HasValue)
            .GroupBy(f => f.PageNumber!.Value)
            .OrderBy(g => g.Key)
            .Select(g => new TransparencyPageSummary(
                g.Key,
                g.Count(),
                g.Select(x => x.Reason).Distinct().ToArray()))
            .ToArray();

        return new TransparencyInspectionReport(pages.Count, findings.Count, pageSummaries, findings);
    }

    public static async Task FlattenAsync(string sourcePath, string destinationPath, int dpi = 300, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var input = Path.GetFullPath(sourcePath);
        var output = Path.GetFullPath(destinationPath);
        if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um caminho de saída diferente do documento original.");
        if (!File.Exists(input))
            throw new FileNotFoundException("Arquivo de origem não encontrado.", input);

        int effectiveDpi = Math.Clamp(dpi, 72, 1200);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var stage = Directory.CreateTempSubdirectory("pdfstudio-flatten-");
        try
        {
            await GhostscriptRunner.RunAsync(stage.FullName, [
                "-dCompatibilityLevel=1.3",
                "-sDEVICE=pdfwrite",
                "-dPDFSETTINGS=/prepress",
                $"-r{effectiveDpi}",
                "-dColorConversionStrategy=/LeaveColorUnchanged",
                "-sOutputFile=flattened.pdf",
                input
            ], token).ConfigureAwait(false);

            var generated = Path.Combine(stage.FullName, "flattened.pdf");
            if (!File.Exists(generated))
                throw new InvalidDataException("O motor não produziu o PDF achatado.");

            var postCheck = await Task.Run(() => Inspect(generated, token), token).ConfigureAwait(false);
            if (postCheck.HasTransparency)
                throw new InvalidDataException("Ainda restaram objetos com transparência após o achatamento.");

            token.ThrowIfCancellationRequested();
            File.Move(generated, output, overwrite: true);
        }
        finally
        {
            try { stage.Delete(true); } catch { }
        }
    }

    private static bool OpacityBelowOne(JsonNode? value) =>
        value is JsonValue n && n.TryGetValue<double>(out var alpha) && alpha < 1.0;

    private static bool HasNonNormalBlendMode(JsonNode? value) => value switch
    {
        JsonValue s when s.TryGetValue<string>(out var mode) => mode is not ("/Normal" or "/Compatible"),
        JsonArray arr => arr.OfType<JsonValue>().Any(item =>
            item.TryGetValue<string>(out var mode) && mode is not ("/Normal" or "/Compatible")),
        _ => false
    };
}
