using System.Text.Json;
using System.Text.Json.Nodes;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Merge;

public sealed record PageReplacement(string DestinationPages, string SourcePages)
{
    public (IReadOnlyList<int> Destination, IReadOnlyList<int> Source) Resolve(int originalCount, int incomingCount)
    {
        var destination = PageRangeParser.Parse(DestinationPages, originalCount);
        var source = PageRangeParser.Parse(SourcePages, incomingCount);
        if (destination.HasErrors || source.HasErrors)
            throw new ArgumentException(string.Join(Environment.NewLine, destination.Errors.Concat(source.Errors)));
        if (destination.Pages.Count != source.Pages.Count)
            throw new ArgumentException("Selecione a mesma quantidade de páginas nos dois documentos.");
        return (destination.Pages, source.Pages);
    }

    public async Task WriteAsync(string original, string incoming, int originalCount, int incomingCount, string output, CancellationToken token)
    {
        var (destination, source) = Resolve(originalCount, incomingCount);
        var folder = Directory.CreateTempSubdirectory("pdfstudio-substituir-");
        try
        {
            await PdfCraftCommands.StageAsync(original, folder, "original.pdf", token).ConfigureAwait(false);
            await PdfCraftCommands.StageAsync(incoming, folder, "entrada.pdf", token).ConfigureAwait(false);
            await PdfCraftCommands.RunAsync(folder, [
                new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = "original.pdf" } },
                new JsonObject { ["tool"] = "page_replace", ["args"] = new JsonObject { ["doc"] = 1, ["path"] = "entrada.pdf",
                    ["pages"] = JsonSerializer.SerializeToNode(destination), ["from_pages"] = JsonSerializer.SerializeToNode(source) } },
                new JsonObject { ["tool"] = "doc_save", ["args"] = new JsonObject { ["doc"] = 1, ["path"] = "resultado.pdf" } }
            ], token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(Path.Combine(folder.FullName, "resultado.pdf"), output);
        }
        finally { folder.Delete(true); }
    }
}
