using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Split;

public static class SplitBatch
{
    public static async Task<SplitReport> WriteAsync(IReadOnlyList<(string Name, string Source)> inputs, SplitOptions options,
        ISplitPipeline pipeline, IQpdfTool tool, IProgress<SplitProgress>? progress, CancellationToken token)
    {
        var root = Directory.CreateDirectory(options.OutputDirectory);
        var stage = root.CreateSubdirectory(".pdfstudio-lote-" + Guid.NewGuid().ToString("N"));
        var outputs = new List<SplitPartReport>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (name, source) in inputs)
            {
                token.ThrowIfCancellationRequested();
                string subfolder = FileNameSanitizer.Deduplicate(FileNameSanitizer.Sanitize(name), names);
                progress?.Report(new SplitProgress(names.Count, inputs.Count, name));
                int count = tool.PageCount(source);
                var specific = options with { OutputDirectory = Path.Combine(stage.FullName, subfolder), Overwrite = false };
                var bookmarks = options.Mode == SplitMode.Bookmark ? PdfOutlineReader.ReadFile(source).Items : null;
                var bytes = options.Mode == SplitMode.FileSize ? SplitPipeline.MeasurePageFiles(tool, source, count, token) : null;
                var plan = SplitPlanner.Plan(specific, count, bookmarks, bytes);
                var result = await pipeline.RunAsync(source, plan, cancellationToken: token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!result.Success) throw new IOException($"{name}: {string.Join(" ", result.Errors)}");
                outputs.AddRange(result.Parts.Select(p => p with { FullPath = Path.Combine(subfolder, p.FileName) }));
            }
            token.ThrowIfCancellationRequested();
            for (int suffix = 1; ; suffix++)
            {
                string destination = Path.Combine(root.FullName, suffix == 1 ? "PDFs divididos" : $"PDFs divididos ({suffix})");
                try { Directory.Move(stage.FullName, destination); }
                catch (IOException) when (Directory.Exists(destination) || File.Exists(destination)) { continue; }
                return new(destination, outputs.Select(part => part with { FullPath = Path.Combine(destination, part.FullPath) }).ToArray(), false, [], []);
            }
        }
        finally { if (Directory.Exists(stage.FullName)) Directory.Delete(stage.FullName, true); }
    }
}
