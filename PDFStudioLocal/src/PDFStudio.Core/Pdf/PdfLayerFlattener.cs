using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Pdf;

/// <summary>
/// Descarta camadas ocultas (OCG) e achata as camadas visíveis em um PDF estático sem <c>/OCProperties</c>.
/// </summary>
public static class PdfLayerFlattener
{
    public static async Task DiscardHiddenAndFlattenAsync(
        string sourcePath,
        string destinationPath,
        IReadOnlyList<bool>? visibleStates = null,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var input = Path.GetFullPath(sourcePath);
        var output = Path.GetFullPath(destinationPath);
        if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um caminho de saída diferente do documento original.");
        if (!File.Exists(input))
            throw new FileNotFoundException("Arquivo de origem não encontrado.", input);

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var stage = Directory.CreateTempSubdirectory("pdfstudio-layers-flat-");
        try
        {
            string sourceForFlatten = input;
            if (visibleStates is { Count: > 0 })
            {
                var steps = new JsonArray();
                for (int i = 0; i < visibleStates.Count; i++)
                {
                    steps.Add(new JsonObject
                    {
                        ["tool"] = "layer_set",
                        ["args"] = new JsonObject
                        {
                            ["doc"] = 1,
                            ["layer"] = i + 1,
                            ["visible"] = visibleStates[i]
                        }
                    });
                }
                var stagedWithStates = Path.Combine(stage.FullName, "states.pdf");
                await PdfCraftCommands.OnDocumentAsync(input, steps, stagedWithStates, token).ConfigureAwait(false);
                sourceForFlatten = stagedWithStates;
            }

            await GhostscriptRunner.RunAsync(stage.FullName, [
                "-sDEVICE=pdfwrite",
                "-dCompatibilityLevel=1.4",
                "-dPreserveMarkedContent=false",
                "-sOutputFile=flat.pdf",
                sourceForFlatten
            ], token).ConfigureAwait(false);

            var flatPath = Path.Combine(stage.FullName, "flat.pdf");
            if (!File.Exists(flatPath))
                throw new InvalidDataException("Não foi possível achatar as camadas do PDF.");

            await Task.Run(() => EnsureNoOcProperties(flatPath, token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(flatPath, output, overwrite: true);
        }
        finally
        {
            try { stage.Delete(true); } catch { }
        }
    }

    private static void EnsureNoOcProperties(string pdfPath, CancellationToken token)
    {
        var qpdf = new QpdfTool();
        var check = qpdf.Run(["--warning-exit-0", "--json", "--json-key=qpdf", "--json-stream-data=none", pdfPath], token);
        if (!check.Success) throw new IOException(check.StandardError.Trim());
        var objects = JsonNode.Parse(check.StandardOutput)?["qpdf"]?[1]?.AsObject();
        var rootRef = (string?)objects?["trailer"]?["value"]?["/Root"];
        if (rootRef is null) return;
        var catalogNode = objects?["obj:" + rootRef]?["value"] as JsonObject;
        if (catalogNode?["/OCProperties"] is null) return;

        var uncompressed = pdfPath + ".uncompressed.pdf";
        var prep = qpdf.Run(["--warning-exit-0", "--object-streams=disable", pdfPath, uncompressed], token);
        if (!prep.Success) throw new IOException(prep.StandardError.Trim());
        try
        {
            var bytes = File.ReadAllBytes(uncompressed);
            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(bytes);
            var rootObjNum = reader.RootObjectNumber();
            var dict = rootObjNum > 0 ? reader.DictionaryOf(rootObjNum) : null;
            if (dict is null) return;
            var cleaned = PdfDictionaryText.RemoveEntry(dict, "OCProperties");
            var body = Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{cleaned}\nendobj\n");
            var stripped = pdfPath + ".stripped.pdf";
            PdfAEngine.AppendIncrementalObjects(bytes, stripped, [(rootObjNum, body)], reader.HighestIndexedObject, rootObjNum, reader);
            File.Move(stripped, pdfPath, overwrite: true);
        }
        finally
        {
            File.Delete(uncompressed);
        }
    }
}
