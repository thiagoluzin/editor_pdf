using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

internal static class DesktopProof
{
    internal static Task CheckWindowsPrinter(string folder, string queue, bool submit = true) => OnDispatcher(async () =>
    {
        string source = Path.Combine(folder, "folhas-coloridas.pdf");
        var file = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        foreach (var (r, g, b) in new[] { (255, 0, 0), (0, 255, 0), (0, 0, 255) })
        {
            var page = file.AddPage(280, 350);
            page.SetTextAndFillColor((byte)r, (byte)g, (byte)b);
            page.DrawRectangle(new(0, 0), 280, 350, 0, true);
        }
        File.WriteAllBytes(source, file.Build());
        var window = new PrintLayoutWindow(source, source);
        try
        {
            window.LoadPrinters(window, EventArgs.Empty);
            window.Printer.SelectedValue = queue;
            if (window.Printer.SelectedValue as string != queue) throw new IOException("A lista não contém a fila virtual do ensaio.");
            window.Paper.Text = "213x280mm";
            await window.LoadPapersAsync();
            if (window.ReadOptions().Paper != "213x280mm" || window.ReadOptions().Duplex != "printer")
                throw new IOException("Consultar o driver alterou o papel personalizado ou a escolha automática de frente e verso.");
            using var server = new System.Printing.LocalPrintServer();
            using var installed = server.GetPrintQueue(queue);
            var sizes = installed.GetPrintCapabilities().PageMediaSizeCapability;
            var extra = sizes.First(s => s.Width > 0 && s.Height > 0 && s.PageMediaSizeName?.ToString() is not
                ("ISOA3" or "ISOA4" or "ISOA5" or "NorthAmericaLetter" or "NorthAmericaLegal" or "NorthAmericaTabloid"));
            string value = FormattableString.Invariant($"{extra.Width * 72 / 96:0.###}x{extra.Height * 72 / 96:0.###}pt");
            window.Paper.SelectedValue = value;
            if (window.ReadOptions().Paper != value) throw new IOException("O formato informado pelo driver não pôde ser selecionado.");
            var options = window.ReadOptions() with { Pages = "2-3", Paper = value, Dpi = 96, Orientation = "portrait" };
            await window.EnsurePreviewAsync(options);
            string saved = Path.Combine(folder, "prova-do-papel.pdf");
            await window.SavePreviewAsAsync(saved);
            using (var rendered = new PDFStudio.Rendering.PdfiumDocumentService().Open(saved))
            {
                var dimensions = rendered.GetPageSize(0);
                if (Math.Abs(dimensions.Width - Math.Min(extra.Width!.Value,extra.Height!.Value) * .75) > 1 ||
                    Math.Abs(dimensions.Height - Math.Max(extra.Width.Value,extra.Height.Value) * .75) > 1)
                    throw new IOException($"As dimensões de {value} mudaram na montagem.");
            }
            var driverDuplex = (installed.UserPrintTicket ?? installed.DefaultPrintTicket)?.Duplexing;
            foreach (var (choice, expected) in new[] {
                ("printer", driverDuplex),
                ("long-edge", System.Printing.Duplexing.TwoSidedLongEdge),
                ("short-edge", System.Printing.Duplexing.TwoSidedShortEdge),
                ("off", System.Printing.Duplexing.OneSided) })
            {
                bool inspected = false;
                await window.PrintUsingWindowsAsync(options with { Duplex = choice }, queue, dialog =>
                {
                    inspected = true;
                    if (dialog.PrintTicket.Duplexing != expected)
                        throw new IOException($"O Windows recebeu {dialog.PrintTicket.Duplexing} em vez de {expected}.");
                    return false;
                });
                if (!inspected) throw new IOException("A caixa de impressão não recebeu o trabalho.");
            }
            if (!submit) return;
            await window.PrintUsingWindowsAsync(options, queue, dialog =>
            {
                if (!string.Equals(dialog.PrintQueue.FullName, queue, StringComparison.OrdinalIgnoreCase) || dialog.MaxPage != 2 ||
                    !dialog.UserPageRangeEnabled || dialog.PrintTicket.CopyCount != 1)
                    throw new IOException("A janela do Windows recebeu uma fila ou seleção de folhas incorreta.");
                dialog.PageRangeSelection = System.Windows.Controls.PageRangeSelection.UserPages;
                dialog.PageRange = new System.Windows.Controls.PageRange(2, 2);
                return true;
            });
        }
        finally { window.Close(); }
    });

    internal static Task CheckDocumentClipboard(string sample) => OnDispatcher(async () =>
    {
        using var host = Host.CreateDefaultBuilder().ConfigureServices(App.ConfigureServices).Build();
        await using var editor = host.Services.GetRequiredService<MainViewModel>();
        await editor.OpenFileAsync(sample);
        await editor.SelectAllDocumentTextAsync();
        if (!editor.CopyCommand.CanExecute(null)) throw new IOException("A seleção para copiar está vazia.");
        editor.CopyCommand.Execute(null);
        string copied = Clipboard.GetText(TextDataFormat.UnicodeText);
        if (copied != editor.Viewer!.SelectedText || !copied.Contains("Pagina 1 de 1", StringComparison.Ordinal))
            throw new IOException("O texto copiado para a área de transferência difere do documento.");
        await editor.CopySelectionWithLayoutAsync(PDFStudio.App.Services.FormattedClipboard.Write);
        string html = Clipboard.GetText(TextDataFormat.Html);
        if (!Clipboard.GetText(TextDataFormat.UnicodeText).Contains("Pagina 1 de 1", StringComparison.Ordinal) ||
            !html.Contains("<!--StartFragment--><table", StringComparison.Ordinal) || !html.Contains("font-size:", StringComparison.Ordinal))
            throw new IOException("A área de transferência não recebeu o texto e as colunas formatadas.");
        await editor.CopyPageSnapshotAsync(frame => new System.Windows.Media.Imaging.CroppedBitmap(frame, new Int32Rect(5, 8, 19, 13)), Clipboard.SetImage);
        if (Clipboard.GetImage() is not { PixelWidth: 19, PixelHeight: 13 })
            throw new IOException("O Windows não recebeu a região da página como imagem.");
        byte[] colors = [255, 0, 0, 255, 0, 0, 255, 128, 0, 0, 0, 0];
        var sampleImage = System.Windows.Media.Imaging.BitmapSource.Create(3, 1, 96, 96, PixelFormats.Bgra32, null, colors, 12);
        PDFStudio.App.Services.ClipboardImage.Write(sampleImage);
        if (Clipboard.GetImage() is not { PixelWidth: 3 } || Clipboard.GetData("PNG") is not Stream png)
            throw new IOException("A área de transferência não ofereceu o bitmap e a imagem PNG.");
        using (png)
        using (var decoded = SkiaSharp.SKBitmap.Decode(png))
        {
            if (decoded.GetPixel(0, 0) != SkiaSharp.SKColors.Blue || decoded.GetPixel(1, 0) != new SkiaSharp.SKColor(255, 0, 0, 128)
                || decoded.GetPixel(2, 0).Alpha != 0) throw new IOException("A cópia da imagem perdeu a cor ou a transparência.");
        }
        await editor.CopySelectedPagesAsync([1], false, data => Clipboard.SetDataObject(data, true));
        var incoming = Clipboard.GetDataObject() ?? throw new IOException("A área de transferência ficou vazia.");
        var scan = Directory.CreateTempSubdirectory("pdfstudio-prova-colar-");
        try
        {
            var copiedPages = CreatePdfWindow.CaptureClipboard(incoming, scan);
            using var pasted = UglyToad.PdfPig.PdfDocument.Open(copiedPages.Single());
            if (pasted.NumberOfPages != 1 || !pasted.GetPage(1).Text.Contains("Pagina 1 de 1", StringComparison.Ordinal))
                throw new IOException("As páginas copiadas pelo organizador não chegaram ao Windows.");
        }
        finally { scan.Delete(true); }
    });

    public static Task VerifyAsync(string source, string output) => OnDispatcher(() => Run(source, output));

    internal static Task OnDispatcher(Func<Task> verify)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await verify(); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static async Task Run(string source, string output)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        var native = PdfCraftDesktopWindow.FindDesktop();
        var control = Path.Combine(output, "controle-desktop.json");
        var working = Path.Combine(output, "copia-desktop.pdf");
        PdfCraftDesktopWindow.PrepareWorkingCopy(source, working, [source]);
        var window = new PdfCraftDesktopWindow(native, working, control) { WindowState = WindowState.Normal, Width = 900, Height = 650 };
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        string stage = "abrir a janela e o controle";
        window.Show();
        try
        {
            while (!window.IsAttached || !File.Exists(control))
            {
                if (closed.Task.IsCompleted) throw new InvalidDataException("O editor saiu antes de se integrar à janela.");
                if (File.Exists(control) && !window.IsAttached && window.Status.Text.Contains("janela própria"))
                    throw new InvalidDataException(window.Status.Text);
                await Task.Delay(100, token);
            }
            var cli = Path.Combine(Path.GetDirectoryName(native)!, "pdfcraft-cli.exe");
            stage = "ajustar a área do documento ao tamanho da janela";
            await CheckViewport(window, 760, 580, token);
            await CheckViewport(window, 1000, 700, token);
            stage = "inspecionar as ferramentas";
            await UI(cli, control, "inspect", "query=rotate", token);
            stage = "girar a página";
            await UI(cli, control, "command", "id=page.rotate", token);
            stage = "salvar o documento";
            await UI(cli, control, "command", "id=file.save", token);
            stage = "verificar a rotação gravada";
            while (new PdfAnalyzer().Analyze(working).Pages[0].Rotation != 90) await Task.Delay(150, token);
            if (new PdfAnalyzer().Analyze(source).Pages[0].Rotation != 0) throw new InvalidDataException("O original foi alterado.");
            window.Close();
            stage = "fechar o editor";
            await closed.Task.WaitAsync(token);
            if (window.ResultPath != working) throw new InvalidDataException("O editor não devolveu a cópia gravada.");
        }
        catch (OperationCanceledException ex)
        {
            throw new IOException($"Tempo excedido ao {stage}. Janela incorporada: {window.IsAttached}. Controle: {File.Exists(control)}. {window.Status.Text}", ex);
        }
        finally { if (!closed.Task.IsCompleted) window.Close(); }
    }

    private static async Task CheckViewport(PdfCraftDesktopWindow window, double width, double height, CancellationToken token)
    {
        window.Width = width;
        window.Height = height;
        var frame = new WindowInteropHelper(window).Handle;
        GetWindowThreadProcessId(frame, out int hostId);
        while (true)
        {
            await Task.Delay(100, token);
            var dpi = VisualTreeHelper.GetDpi(window.Viewport);
            var origin = window.Viewport.PointToScreen(new Point(0, 0));
            bool fits = false;
            EnumChildWindows(frame, (child, _) =>
            {
                GetWindowThreadProcessId(child, out int childId);
                if (childId == hostId || !GetWindowRect(child, out var rect)) return true;
                fits = Math.Abs(rect.Left - origin.X) <= 2 && Math.Abs(rect.Top - origin.Y) <= 2 &&
                    Math.Abs(rect.Right - rect.Left - window.Viewport.ActualWidth * dpi.DpiScaleX) <= 2 &&
                    Math.Abs(rect.Bottom - rect.Top - window.Viewport.ActualHeight * dpi.DpiScaleY) <= 2;
                return !fits;
            }, 0);
            if (fits) return;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    private delegate bool WindowCallback(nint window, nint state);
    [DllImport("user32")] private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint state);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Bounds bounds);

    private static async Task UI(string cli, string control, string action, string argument, CancellationToken token)
    {
        var start = new ProcessStartInfo(cli) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "ui", "--control", control, action, argument }) start.ArgumentList.Add(arg);
        using var child = Process.Start(start) ?? throw new IOException("A interface de teste não iniciou.");
        var read = child.StandardOutput.ReadToEndAsync();
        var error = child.StandardError.ReadToEndAsync();
        try { await child.WaitForExitAsync(token); }
        catch (OperationCanceledException) { if (!child.HasExited) child.Kill(true); throw; }
        if (child.ExitCode != 0) throw new IOException($"PdfCraft {action}: {await error} {await read}");
    }
}
