using System.Diagnostics;

namespace PDFStudio.Core.Pdf;

internal static class GhostscriptRunner
{
    internal static string DirectoryPath()
    {
        var engine = BundledComponent.PathFor("ghostscript/bin/gswin64c.exe");
        if (!File.Exists(engine)) throw new FileNotFoundException("O motor de impressão está ausente.", engine);
        return Path.GetDirectoryName(Path.GetDirectoryName(engine))!;
    }

    internal static async Task RunAsync(string workingFolder, string[] arguments, CancellationToken token)
    {
        var info = new ProcessStartInfo(Path.Combine(DirectoryPath(), "bin", "gswin64c.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingFolder,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        info.Environment.Remove("GS_OPTIONS");
        info.Environment.Remove("GS_LIB");
        foreach (var arg in new[] { "-q", "-dSAFER", "-dBATCH", "-dNOPAUSE", "-dPDFSTOPONERROR" }.Concat(arguments))
            info.ArgumentList.Add(arg);
        await BundledComponent.RunAsync(info, token).ConfigureAwait(false);
    }
}
