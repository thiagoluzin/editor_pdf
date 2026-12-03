using System.Text.Json.Nodes;

namespace PDFStudio.Core.Pdf;

public sealed record PdfFileRevision(int Number, long End, long AddedBytes)
{
    public string Label => $"Revisão {Number} · {End:N0} bytes";
}

public static class PdfFileHistory
{
    public static async Task<IReadOnlyList<PdfFileRevision>> ListAsync(string source, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-historico-");
        try
        {
            var input = Path.Combine(folder.FullName, "documento.pdf");
            if (!ImmutableRevisionFile.TryLink(source, input))
            {
                await using var original = File.OpenRead(source);
                await using var copy = File.Create(input);
                await original.CopyToAsync(copy, token).ConfigureAwait(false);
            }
            var steps = new JsonArray(
                new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = "documento.pdf" } },
                new JsonObject { ["tool"] = "doc_revisions", ["args"] = new JsonObject { ["doc"] = 1 } });
            var response = await PdfCraftCommands.RunAsync(folder, steps, token).ConfigureAwait(false);
            var rows = response[1]!["result"]![0]!["revisions"]!.AsArray();
            long previous = 0, length = new FileInfo(input).Length;
            var result = new List<PdfFileRevision>();
            foreach (var row in rows.OfType<JsonObject>())
            {
                int number = (int)row["revision"]!;
                long end = (long)row["end"]!;
                if (number != result.Count + 1 || end <= previous || end > length)
                    throw new InvalidDataException("O histórico contém um limite de revisão inválido.");
                result.Add(new(number, end, end - previous));
                previous = end;
            }
            return result;
        }
        finally { folder.Delete(true); }
    }

    public static async Task CopyForPreviewAsync(string source, PdfFileRevision revision, string newFile, CancellationToken token)
    {
        await using var input = File.OpenRead(source);
        if (revision.End <= 0 || revision.End > input.Length) throw new InvalidDataException("A revisão está incompleta.");
        var buffer = new byte[81920];
        var output = new FileStream(newFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true);
        try
        {
            await using (output)
            {
                for (long remaining = revision.End; remaining > 0;)
                {
                    int length = (int)Math.Min(remaining, buffer.Length);
                    await input.ReadExactlyAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
                    await output.WriteAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
                    remaining -= length;
                }
            }
        }
        catch { File.Delete(newFile); throw; }
    }
}
