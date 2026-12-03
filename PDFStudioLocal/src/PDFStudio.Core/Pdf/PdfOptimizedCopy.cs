using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Pdf;

public enum MonochromeCompression { Retain, CcittGroup4, Jbig2Lossless }
public sealed record PdfOptimizationOptions([property: JsonRequired] bool FlattenFields,
    [property: JsonRequired] bool RemoveFileActions, [property: JsonRequired] bool CleanDestinations,
    [property: JsonRequired] MonochromeCompression Monochrome = MonochromeCompression.Retain,
    [property: JsonRequired] bool MergeImageFragments = false,
    bool CompressUnencodedStreams = true, bool ConvertLzwStreams = true, bool OptimizePageContents = false)
{
    [JsonRequired] public int Version { get; init; } = 1;

    public static PdfOptimizationOptions LoadProfile(string path)
    {
        using var file = File.OpenRead(path);
        var options = JsonSerializer.Deserialize<PdfOptimizationOptions>(file);
        if (options is not { Version: 1 } || !Enum.IsDefined(options.Monochrome))
            throw new InvalidDataException("O perfil de otimização é incompatível.");
        return options;
    }

    public void SaveProfile(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".pdfopt", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use a extensão .pdfopt para salvar um perfil de otimização.");
        if (Version != 1 || !Enum.IsDefined(Monochrome)) throw new InvalidDataException("Opções de otimização inválidas.");
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".perfil-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, this);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}

public static class PdfOptimizedCopy
{
    public static async Task WriteAsync(string source, string destination, PdfOptimizationOptions options, CancellationToken token)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha outro arquivo para a cópia otimizada.");
        var stage = new DirectoryInfo(Path.GetDirectoryName(destination)!).CreateSubdirectory(".pdfstudio-otimizar-" + Guid.NewGuid().ToString("N"));
        try
        {
            await PdfCraftCommands.StageAsync(source, stage, "entrada.pdf", token).ConfigureAwait(false);
            var input = "entrada.pdf";
            if (options.FlattenFields)
            {
                await PdfCraftCommands.RunAsync(stage, [
                    new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = input } },
                    new JsonObject { ["tool"] = "doc_flatten", ["args"] = new JsonObject { ["doc"] = 1, ["fields"] = true, ["comments"] = false } },
                    new JsonObject { ["tool"] = "doc_save", ["args"] = new JsonObject { ["doc"] = 1, ["path"] = "campos.pdf" } }
                ], token).ConfigureAwait(false);
                input = "campos.pdf";
                var inventory = new QpdfTool().Run(["--json", "--json-key=acroform", Path.Combine(stage.FullName, input)], token);
                if (!inventory.Success) throw new IOException(inventory.StandardError);
                foreach (var field in JsonNode.Parse(inventory.StandardOutput)!["acroform"]!["fields"]!.AsArray())
                {
                    int flags = (int?)field!["annotation"]?["annotationflags"] ?? 0;
                    if ((flags & 2) == 0 && ((flags & 32) == 0 || (flags & 4) != 0))
                        throw new InvalidDataException("Não foi possível incorporar a aparência de um campo visível ou imprimível.");
                }
            }
            if (options.OptimizePageContents)
            {
                const string prepared = "conteudo.pdf";
                // Extract inline images before the optimizer handles filters and unused resources.
                var rewrite = new QpdfTool().Run(["--coalesce-contents", "--externalize-inline-images", "--ii-min-bytes=0",
                    "--remove-unreferenced-resources=yes", "--stream-data=preserve",
                    Path.Combine(stage.FullName, input), Path.Combine(stage.FullName, prepared)], token);
                if (!rewrite.Success) throw new InvalidDataException(rewrite.StandardError);
                input = prepared;
            }
            var steps = new JsonArray(new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = input } });
            static JsonObject KeepResolution(string codec = "retain") => new() { ["downsample"] = false, ["compression"] = codec };
            var mono = options.Monochrome switch
            {
                MonochromeCompression.Retain => "retain",
                MonochromeCompression.CcittGroup4 => "ccitt_g4",
                MonochromeCompression.Jbig2Lossless => "jbig2",
                _ => throw new ArgumentOutOfRangeException(nameof(options))
            };
            steps.Add(new JsonObject { ["tool"] = "doc_optimize", ["args"] = new JsonObject
            {
                ["doc"] = 1, ["path"] = "saida.pdf", ["color"] = KeepResolution(), ["gray"] = KeepResolution(), ["mono"] = KeepResolution(mono),
                ["discard_external_refs"] = options.RemoveFileActions, ["remove_invalid_links"] = options.CleanDestinations,
                ["remove_unreferenced_dests"] = options.CleanDestinations, ["discard_thumbnails"] = false,
                ["discard_alternate_images"] = false, ["merge_fragments"] = options.MergeImageFragments,
                ["flate_unencoded"] = options.CompressUnencodedStreams, ["lzw_to_flate"] = options.ConvertLzwStreams,
                ["discard"] = options.FlattenFields ? new JsonArray("form-fields") : new JsonArray()
            } });
            await PdfCraftCommands.RunAsync(stage, steps, token).ConfigureAwait(false);
            var output = Path.Combine(stage.FullName, "saida.pdf");
            var check = new QpdfTool().Run(["--check", output], token);
            if (!check.Success) throw new InvalidDataException(check.StandardError);
            token.ThrowIfCancellationRequested();
            File.Move(output, destination, true);
        }
        finally { stage.Delete(true); }
    }
}
