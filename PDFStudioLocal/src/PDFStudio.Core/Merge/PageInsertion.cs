using System.Globalization;
using System.Text.Json.Nodes;

namespace PDFStudio.Core.Merge;

public static class PageInsertion
{
    public static async Task<IReadOnlyList<string>> InsertAsync(string source, IReadOnlyList<string> files, int firstNewPage,
        IMergePipeline converters, string output, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(firstNewPage, 1);
        if (files.Count == 0) throw new ArgumentException("Escolha ao menos um arquivo.", nameof(files));
        var folder = Directory.CreateTempSubdirectory("pdfstudio-inserir-paginas-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "original.pdf", token).ConfigureAwait(false);
            static JsonObject Step(string name, JsonObject args) => new() { ["tool"] = name, ["args"] = args };
            var steps = new JsonArray(Step("doc_open", new() { ["path"] = "original.pdf" }));
            var conversionWarnings = new List<string>();
            // Inserting at the same position in reverse order preserves the user's file order.
            for (int i = files.Count - 1; i >= 0; i--)
            {
                var file = files[i];
                var sub = folder.CreateSubdirectory(i.ToString(CultureInfo.InvariantCulture));
                var name = Path.GetFileNameWithoutExtension(file) + ".pdf";
                if (MergeItem.Classify(file) == MergeItemKind.Pdf)
                    await PdfCraftCommands.StageAsync(file, sub, name, token).ConfigureAwait(false);
                else
                {
                    var item = new MergeItem { Path = file, Kind = MergeItem.Classify(file) };
                    var report = await converters.RunAsync([item], Path.Combine(sub.FullName, name),
                        MergeOptions.A4, cancellationToken: token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (report.HasFailures || report.OutputPath is null)
                        throw new InvalidDataException(report.ToDisplayText());
                    conversionWarnings.InsertRange(0, report.Warnings);
                }
                steps.Add(Step("page_insert_file", new() { ["doc"] = 1, ["path"] = sub.Name + "/" + name, ["at"] = firstNewPage }));
            }
            steps.Add(Step("doc_save", new() { ["doc"] = 1, ["path"] = "resultado.pdf" }));
            var results = await PdfCraftCommands.RunAsync(folder, steps, token).ConfigureAwait(false);
            foreach (var result in results)
                if (result?["result"]?[0]?["warnings"] is JsonArray { Count: > 0 } warnings)
                    throw new InvalidDataException(string.Join(" ", warnings.Select(w => w?.ToString())));
            File.Move(Path.Combine(folder.FullName, "resultado.pdf"), output);
            return conversionWarnings;
        }
        finally { folder.Delete(true); }
    }
}
