using System.Text.Json.Nodes;

namespace PDFStudio.Core.Editing;

public enum LinkBatchAction { DetectAddresses, RemoveOnPage, RemoveInDocument }

public static class PdfLinkEditing
{
    public static async Task<int> ApplyAsync(string source, LinkBatchAction action, int page, string destination, CancellationToken token)
    {
        string tool = action switch
        {
            LinkBatchAction.DetectAddresses => "links_from_urls",
            LinkBatchAction.RemoveOnPage or LinkBatchAction.RemoveInDocument => "links_remove",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        var args = new JsonObject { ["doc"] = 1 };
        if (action == LinkBatchAction.RemoveOnPage) args["pages"] = new JsonArray(page);
        var work = Directory.CreateTempSubdirectory("pdfstudio-links-");
        try
        {
            await PdfCraftCommands.StageAsync(source, work, "entrada.pdf", token).ConfigureAwait(false);
            static JsonObject Step(string name, JsonObject parameters) => new() { ["tool"] = name, ["args"] = parameters };
            var report = await PdfCraftCommands.RunAsync(work, [
                Step("doc_open", new() { ["path"] = "entrada.pdf" }),
                Step(tool, args),
                Step("doc_save", new() { ["doc"] = 1, ["path"] = "saida.pdf" })
            ], token).ConfigureAwait(false);
            var result = report[1]!["result"]![0]!;
            int count = action == LinkBatchAction.DetectAddresses ? result["created"]!.AsArray().Count : (int)result["removed"]!;
            if (count > 0) File.Move(Path.Combine(work.FullName, "saida.pdf"), destination);
            return count;
        }
        catch (InvalidDataException ex) when (ex.Message.EndsWith("no unlinked web addresses were found in the text", StringComparison.Ordinal)
            || ex.Message.EndsWith("there are no links to remove", StringComparison.Ordinal))
        { return 0; }
        finally { work.Delete(true); }
    }
}
