using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PDFStudio.App;
using PDFStudio.App.ViewModels;
using PDFStudio.Storage;
using UglyToad.PdfPig;

internal static class RecoveryProof
{
    private static IHost CreateHost(string output) =>
        Host.CreateDefaultBuilder().ConfigureServices(App.ConfigureServices)
            .ConfigureServices(services => services.AddSingleton(_ => new SessionRecoveryStore(Path.Combine(output, "rascunhos"))))
            .Build();

    internal static async Task TypeInTwoTabs(string input, string output)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var host = CreateHost(output);
        var vm = host.Services.GetRequiredService<MainViewModel>();
        for (var i = 1; i <= 2; i++)
        {
            var path = Path.Combine(output, $"original-{i}.pdf");
            File.Copy(Path.Combine(input, "texto.pdf"), path);
            if (!await vm.OpenInNewTabAsync(path)) throw new IOException("Falha ao abrir original de recuperação.");
            while (vm.IsClassifying) await Task.Delay(20, timeout.Token);
            var viewer = vm.Viewer!;
            viewer.IsInsertMode = true;
            if (!viewer.BeginInsertDrag(0, 30 * viewer.Zoom, 70 * viewer.Zoom) ||
                !viewer.EndInsertDrag(0, 320 * viewer.Zoom, 125 * viewer.Zoom))
                throw new IOException("Falha ao iniciar digitação.");
            viewer.TextDraft!.Text = $"TEXTO DA ABA {i}";
        }
        Console.WriteLine("DIGITACAO_PERSISTIDA");
        await Task.Delay(Timeout.Infinite, timeout.Token);
    }

    internal static async Task VerifyAsync(string input, string output)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "PDFStudio.Tests.Deployment.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { input, output, "--type-drafts" }) start.ArgumentList.Add(argument);
        using var typing = Process.Start(start) ?? throw new IOException("Falha ao iniciar o editor de teste.");
        try
        {
            string? line;
            do { line = await typing.StandardOutput.ReadLineAsync(timeout.Token); }
            while (line is not null && line != "DIGITACAO_PERSISTIDA");
            if (line is null) throw new IOException("O processo encerrou antes da simulação de queda.");
        }
        finally
        {
            if (!typing.HasExited) typing.Kill();
            await typing.WaitForExitAsync(timeout.Token);
        }
        await DesktopProof.OnDispatcher(async () =>
        {
            using var host = CreateHost(output);
            var vm = host.Services.GetRequiredService<MainViewModel>();
            await using var editorLifetime = vm;
            var store = host.Services.GetRequiredService<SessionRecoveryStore>();
            var drafts = store.FindRecoverableSessions();
            if (drafts.Count != 2) throw new IOException("A digitação das duas abas não foi recuperada.");
            var originalHash = SHA256.HashData(File.ReadAllBytes(Path.Combine(input, "texto.pdf")));
            foreach (var entry in drafts)
            {
                var number = Path.GetFileNameWithoutExtension(entry.OriginalPath).Split('-').Last();
                var expected = $"TEXTO DA ABA {number}";
                if (!await vm.OpenRecoveredSessionAsync(entry) || vm.Viewer?.TextDraft?.Text != expected)
                    throw new IOException("A digitação mudou durante a recuperação.");
                await vm.SaveCommand.ExecuteAsync(null);
                using var pdf = PdfDocument.Open(vm.Viewer.FilePath);
                if (!pdf.GetPage(1).Text.Contains(expected) || !SHA256.HashData(File.ReadAllBytes(entry.OriginalPath)).SequenceEqual(originalHash))
                    throw new IOException("Conteúdo incorreto após salvar a cópia recuperada.");
            }
        });
    }
}
