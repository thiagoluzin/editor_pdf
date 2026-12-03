using System.Text.Json.Nodes;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Editing;

public static class PdfFileCombination
{
    public sealed record Source(FileStream Stream, PageRangeParseResult? Selection, string? DisplayName = null);

    public static async Task WriteAsync(IReadOnlyList<Source> sources, string destination, CancellationToken token)
    {
        if (sources.Count == 0) throw new InvalidOperationException("Escolha um PDF para mesclar.");
        if (sources.Count == 1 && sources[0].Selection is null)
        {
            await CopyNewAsync(sources[0].Stream, destination, token).ConfigureAwait(false);
            return;
        }
        var directory = Directory.CreateTempSubdirectory("pdfstudio-mescla-");
        try
        {
            var paths = new JsonArray();
            var pages = new JsonArray();
            var tagSources = new List<CombinedReadingOrder.Input>();
            string marker = "/PDFStudioMerge" + Guid.NewGuid().ToString("N");
            for (int i = 0; i < sources.Count; i++)
            {
                var input = sources[i];
                var folder = directory.CreateSubdirectory(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var path = Path.Combine(folder.FullName, Path.GetFileNameWithoutExtension(input.DisplayName ?? input.Stream.Name) + ".pdf");
                await CopyNewAsync(input.Stream, path, token).ConfigureAwait(false);
                var tagged = await Task.Run(() => CombinedReadingOrder.Prepare(path, input.Selection?.Pages, folder, marker, i, token), token)
                    .ConfigureAwait(false);
                tagSources.Add(tagged);
                paths.Add(Path.GetRelativePath(directory.FullName, tagged.MergePath));
                pages.Add(input.Selection?.Normalized);
            }

            const string result = "resultado.pdf";
            var steps = new JsonArray();
            if (sources.Count == 1)
            {
                steps.Add(new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = paths[0]!.GetValue<string>() } });
                steps.Add(new JsonObject { ["tool"] = "page_extract", ["args"] = new JsonObject {
                    ["doc"] = 1, ["pages"] = System.Text.Json.JsonSerializer.SerializeToNode(sources[0].Selection!.Pages),
                    ["out"] = result, ["open"] = false } });
            }
            else
            {
                steps.Add(new JsonObject { ["tool"] = "doc_combine", ["args"] = new JsonObject {
                    ["paths"] = paths, ["pages"] = pages, ["field_conflicts"] = "rename", ["out"] = result, ["open"] = false } });
            }
            await PdfCraftCommands.RunAsync(directory, steps, token).ConfigureAwait(false);
            var combined = await Task.Run(() => CombinedReadingOrder.Restore(tagSources, Path.Combine(directory.FullName, result),
                directory, marker, token), token).ConfigureAwait(false);
            using var completed = File.OpenRead(combined);
            await CopyNewAsync(completed, destination, token).ConfigureAwait(false);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task CopyNewAsync(Stream input, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, token).ConfigureAwait(false);
    }
}
