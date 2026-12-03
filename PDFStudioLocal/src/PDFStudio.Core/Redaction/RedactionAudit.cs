using System.Diagnostics;
using System.Text.Json;

namespace PDFStudio.Core.Redaction;

public static class RedactionAudit
{
    public sealed record Finding(int Page, string Kind);

    public static async Task<IReadOnlyList<Finding>> InspectAsync(string pdfPath)
    {
        var executable = BundledComponent.PathFor("pdfcraft-cli/pdfcraft-cli.exe");
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        info.ArgumentList.Add("audit");
        info.ArgumentList.Add(Path.GetFullPath(pdfPath));
        using var process = Process.Start(info) ?? throw new IOException("Falha ao iniciar a inspeção de tarjas.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("A inspeção de tarjas excedeu dois minutos.");
        }
        var messages = await Task.WhenAll(output, error).ConfigureAwait(false);
        foreach (var line in messages.SelectMany(message => message.Split('\n')))
        {
            var start = line.IndexOf('{');
            if (start < 0) continue;
            using var json = JsonDocument.Parse(line[start..]);
            if (!json.RootElement.TryGetProperty("findings", out var findings)) continue;
            var items = findings.EnumerateArray().Select(finding => new Finding(
                finding.GetProperty("page").GetInt32(), finding.GetProperty("kind").GetString() ?? "")).ToList();
            if (json.RootElement.GetProperty("count").GetInt32() == items.Count &&
                process.ExitCode == (items.Count == 0 ? 0 : 1)) return items;
        }
        throw new InvalidDataException("O documento não pôde ser inspecionado pelo motor de tarjas.");
    }
}
