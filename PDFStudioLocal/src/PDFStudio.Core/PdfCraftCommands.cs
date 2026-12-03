using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace PDFStudio.Core;

internal static class PdfCraftCommands
{
    internal static async Task<JsonNode> OnDocumentAsync(string source, JsonArray commands, string? destination, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-documento-");
        try
        {
            await StageAsync(source, folder, "documento.pdf", token).ConfigureAwait(false);
            commands.Insert(0, new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = "documento.pdf" } });
            if (destination is not null) commands.Add(new JsonObject { ["tool"] = "doc_save", ["args"] = new JsonObject { ["doc"] = 1, ["path"] = "saida.pdf" } });
            var steps = await RunAsync(folder, commands, token).ConfigureAwait(false);
            var result = steps[1]!["result"]![0]!;
            if (destination is not null) File.Move(Path.Combine(folder.FullName, "saida.pdf"), destination);
            return result;
        }
        finally { folder.Delete(true); }
    }

    internal static async Task StageAsync(string source, DirectoryInfo folder, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.Combine(folder.FullName, name);
        if (ImmutableRevisionFile.TryLink(source, path)) return;
        await using var input = File.OpenRead(source);
        await using var output = File.Open(path, FileMode.CreateNew);
        await input.CopyToAsync(output, token).ConfigureAwait(false);
    }

    internal static async Task<JsonArray> RunAsync(DirectoryInfo directory, JsonArray steps, CancellationToken token)
    {
        var script = Path.Combine(directory.FullName, Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(script, steps.ToJsonString(), token).ConfigureAwait(false);
            var info = new ProcessStartInfo(BundledComponent.PathFor("pdfcraft-cli/pdfcraft-cli.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory.FullName,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                ArgumentList = { "run", "--script", Path.GetFileName(script), "--root", directory.FullName, "--report" }
            };
            using var process = Process.Start(info) ?? throw new IOException("Falha ao abrir o editor de PDF.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(true);
                await process.WaitForExitAsync().ConfigureAwait(false);
                throw;
            }
            var streams = await Task.WhenAll(output, error).ConfigureAwait(false);
            var report = string.IsNullOrWhiteSpace(streams[0]) ? null : JsonNode.Parse(streams[0]);
            if (process.ExitCode != 0 || (bool?)report?["ok"] != true)
                throw new InvalidDataException(report?["steps"]?.AsArray().Select(step => step?["error"]?.ToString())
                    .FirstOrDefault(message => !string.IsNullOrWhiteSpace(message)) ??
                    (string.IsNullOrWhiteSpace(streams[1]) ? "O motor recusou esta operação." : streams[1].Trim()));
            return report!["steps"]!.AsArray();
        }
        finally { File.Delete(script); }
    }
}
