using System.Diagnostics;

namespace PDFStudio.Core;

internal static class BundledComponent
{
    internal static string PathFor(string relative)
    {
        var installed = Path.Combine(AppContext.BaseDirectory, "native", relative);
        if (File.Exists(installed)) return installed;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PDFStudioLocal.slnx")))
                return Path.Combine(dir.FullName, "native", relative);
        }
        return installed;
    }

    internal static async Task RunAsync(ProcessStartInfo info, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        using var process = Process.Start(info) ?? throw new IOException($"Falha ao iniciar {Path.GetFileName(info.FileName)}.");
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        await Task.WhenAll(error, output).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new IOException($"{Path.GetFileName(info.FileName)} encerrou com código {process.ExitCode}. {error.Result.Trim()} {output.Result.Trim()}");
    }
}
