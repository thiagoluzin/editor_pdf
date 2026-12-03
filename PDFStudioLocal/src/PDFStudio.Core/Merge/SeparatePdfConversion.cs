namespace PDFStudio.Core.Merge;

public sealed record SeparatePdfResult(IReadOnlyList<string> Files, bool Canceled);

public static class SeparatePdfConversion
{
    public static async Task<SeparatePdfResult> WriteAsync(IMergePipeline pipeline, IReadOnlyList<MergeItem> items,
        string folder, MergeOptions options, IProgress<MergeProgress> progress, CancellationToken token)
    {
        var inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            inputs.Add(Path.GetFullPath(item.Path));
            if (item.OriginalPath != null) inputs.Add(Path.GetFullPath(item.OriginalPath));
        }
        var written = new List<string>();
        string stage = Path.Combine(folder, $".pdfstudio-{Guid.NewGuid():N}.tmp.pdf");
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var item = items[i];
                progress.Report(new(i + 1, items.Count, item.FileName));
                try
                {
                    var result = await pipeline.RunAsync([item], stage, options, cancellationToken: token).ConfigureAwait(false);
                    if (result.Canceled || token.IsCancellationRequested) return new(written, true);
                    if (result.OutputPath == null)
                    {
                        item.FailureReason ??= result.Warnings.FirstOrDefault() ?? "Não foi possível criar este PDF.";
                        continue;
                    }
                    string name = Path.GetFileNameWithoutExtension(item.FileName);
                    for (int copy = 1; ; copy++)
                    {
                        token.ThrowIfCancellationRequested();
                        var destination = Path.GetFullPath(Path.Combine(folder, copy == 1 ? name + ".pdf" : $"{name} ({copy}).pdf"));
                        if (inputs.Contains(destination) || Directory.Exists(destination)) continue;
                        try { File.Move(stage, destination, overwrite: false); }
                        catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { continue; }
                        written.Add(destination);
                        break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    item.FailureReason = ex.Message;
                }
            }
            return new(written, false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(written, true); }
        finally { File.Delete(stage); }
    }
}
