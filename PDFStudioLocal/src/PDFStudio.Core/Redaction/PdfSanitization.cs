using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Redaction;

public static class PdfSanitization
{
    public static async Task SaveCopyAsync(string source, string destination, CancellationToken token)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(destination), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um novo arquivo PDF para a cópia higienizada.");
        var folder = Directory.CreateTempSubdirectory("pdfstudio-sigilo-");
        string staged = Path.Combine(Path.GetDirectoryName(destination)!, $".higienizado-{Guid.NewGuid():N}.pdf");
        try
        {
            var cleaned = Path.Combine(folder.FullName, "limpo.pdf");
            await PdfCraftCommands.OnDocumentAsync(source, [new JsonObject { ["tool"] = "doc_remove_hidden",
                ["args"] = new JsonObject { ["doc"] = 1 } }], cleaned, token).ConfigureAwait(false);
            var qpdf = new QpdfTool();
            var inventory = qpdf.Run(["--json-output", "--json-object=trailer", cleaned], token);
            if (!inventory.Success) throw new IOException(inventory.StandardError);
            string? info = (string?)JsonNode.Parse(inventory.StandardOutput)!["qpdf"]![1]!["trailer"]!["value"]!["/Info"];
            var args = new List<string> { cleaned };
            if (info is not null)
            {
                // Saving the cleaned document can generate a new modification date.
                var objects = new JsonObject { ["obj:" + info] = new JsonObject { ["value"] = new JsonObject() } };
                var patch = Path.Combine(folder.FullName, "info.json");
                File.WriteAllText(patch, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, objects) }.ToJsonString());
                args.Add("--update-from-json=" + patch);
            }
            args.Add(staged);
            var stripped = qpdf.Run(args, token);
            if (!stripped.Success) throw new IOException(stripped.StandardError);
            var inspection = await PdfCraftCommands.OnDocumentAsync(staged, [new JsonObject { ["tool"] = "doc_hidden_info",
                ["args"] = new JsonObject { ["doc"] = 1 } }], null, token).ConfigureAwait(false);
            var remaining = inspection["categories"]!.AsArray().Where(item => (int)item!["count"]! > 0)
                .Select(item => (string)item!["category"]!).ToArray();
            if (remaining.Length != 0) throw new InvalidDataException("A cópia ainda contém informações ocultas: " + string.Join(", ", remaining));
            token.ThrowIfCancellationRequested();
            File.Move(staged, destination, true);
        }
        finally { File.Delete(staged); folder.Delete(true); }
    }
}
