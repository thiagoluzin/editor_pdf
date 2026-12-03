using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PDFStudio.Core.Compliance;

public static class AccessibilityFileCheck
{
    // Send credentials only through the private input pipe of the bundled engine.
    public static async Task<JsonObject> RunAsync(string path, string? password, IReadOnlyList<int>? pages, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var start = new ProcessStartInfo(BundledComponent.PathFor("pdfcraft-cli/pdfcraft-cli.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "mcp", "--root", directory }
        };
        using var process = Process.Start(start) ?? throw new IOException("O verificador local não iniciou.");
        var drainErrors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        int nextId = 0;
        async Task Send(JsonObject request)
        {
            request["jsonrpc"] = "2.0";
            await process.StandardInput.WriteLineAsync(request.ToJsonString().AsMemory(), token).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
        }
        async Task<JsonObject> Request(string method, JsonObject parameters)
        {
            int id = ++nextId;
            await Send(new() { ["method"] = method, ["params"] = parameters, ["id"] = id }).ConfigureAwait(false);
            while (await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                var response = JsonNode.Parse(line);
                if ((int?)response?["id"] != id) continue;
                return response!["result"] as JsonObject ?? throw new InvalidDataException("O verificador local recusou a solicitação.");
            }
            throw new EndOfStreamException("O verificador encerrou antes de concluir a análise.");
        }
        async Task<JsonObject> Call(string name, JsonObject args)
        {
            var result = await Request("tools/call", new() { ["name"] = name, ["arguments"] = args }).ConfigureAwait(false);
            if ((bool?)result["isError"] == true || result["structuredContent"] is not JsonObject content)
                throw new InvalidDataException("Falha ao analisar o arquivo no verificador local.");
            return content;
        }
        try
        {
            await Request("initialize", new() { ["protocolVersion"] = "2025-03-26", ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "PDFStudioLocal", ["version"] = "1" } }).ConfigureAwait(false);
            await Send(new() { ["method"] = "notifications/initialized" }).ConfigureAwait(false);
            var open = new JsonObject { ["path"] = Path.GetFileName(path) };
            if (!string.IsNullOrEmpty(password)) open["password"] = password;
            var document = await Call("doc_open", open).ConfigureAwait(false);
            var args = new JsonObject { ["doc"] = (int)document["doc"]!, ["all"] = true };
            if (pages != null) args["pages"] = JsonSerializer.SerializeToNode(pages);
            var checkedFile = await Call("accessibility_check", args).ConfigureAwait(false);
            if (checkedFile["results"] is not JsonArray) throw new InvalidDataException("O verificador não retornou um relatório.");
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            return checkedFile;
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await drainErrors.ConfigureAwait(false);
        }
    }
}
