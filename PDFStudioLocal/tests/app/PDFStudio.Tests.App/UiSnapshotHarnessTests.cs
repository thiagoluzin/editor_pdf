using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

/// <summary>
/// Gera capturas PNG da janela real (Início, Documento, Edição) para revisão visual.
/// Só roda quando PDFSTUDIO_UI_SNAPSHOT_DIR está definido; caso contrário é no-op.
/// </summary>
public sealed class UiSnapshotHarnessTests
{
    [Fact]
    public Task RenderShellSnapshots() => Sta(async () =>
    {
        var outDir = Environment.GetEnvironmentVariable("PDFSTUDIO_UI_SNAPSHOT_DIR");
        if (string.IsNullOrWhiteSpace(outDir))
        {
            return;
        }

        Directory.CreateDirectory(outDir);
        if (Application.Current is null)
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }

        if (!Application.Current!.Resources.MergedDictionaries.Any())
        {
            Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PDFStudio.UI;component/Themes/Generic.xaml"),
            });
        }

        var pdf = Environment.GetEnvironmentVariable("PDFSTUDIO_UI_SNAPSHOT_PDF");
        var folder = Path.Combine(Path.GetTempPath(), $"pdfstudio-snap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var local = Path.Combine(folder, "documento.pdf");
        File.Copy(pdf!, local);

        var dialogs = new Dialogs(folder);
        using var vm = new MainViewModel(new PdfiumDocumentService(), dialogs, dialogs, dialogs,
            new NoExport(), new EditableCopyPreparer(new QpdfTool()), dialogs: dialogs);
        var main = new MainWindow(vm, new ServiceCollection().BuildServiceProvider())
        {
            Width = 1600,
            Height = 960,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
        };
        main.Show();
        try
        {
            await Pump(400);
            Save(main, Path.Combine(outDir, "01-inicio.png"));

            await vm.OpenFileAsync(local);
            var until = DateTime.UtcNow.AddSeconds(30);
            while ((vm.IsClassifying || vm.IsIndexing) && DateTime.UtcNow < until) await Task.Delay(50);
            await Pump(1500);
            Save(main, Path.Combine(outDir, "02-documento.png"));

            vm.Viewer!.IsEditMode = true;
            await Pump(800);
            Save(main, Path.Combine(outDir, "03-editar.png"));

            var page = vm.Viewer.ObjectProvider!.GetPageModel(0)!;
            var target = page.TextObjects.FirstOrDefault(t => t.CurrentText.Trim().Length > 10);
            if (target is not null)
            {
                var corners = TextObjectHitTester.DeviceCorners(
                    TextObjectHitTester.DisplayGeometry(page, vm.Viewer.Zoom), target.Quad);
                vm.Viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
                await Pump(800);
                Save(main, Path.Combine(outDir, "04-editando-texto.png"));
                vm.Viewer.CancelInlineEdit();
            }

            vm.ShowToolsCenterCommand.Execute(null);
            await Pump(500);
            Save(main, Path.Combine(outDir, "05-ferramentas.png"));
        }
        finally
        {
            main.Close();
        }
    });

    private static async Task Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }

    private static void Save(Window window, string path)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var w = (int)Math.Ceiling(content.ActualWidth);
        var h = (int)Math.Ceiling(content.ActualHeight);
        var rtb = new RenderTargetBitmap(Math.Max(w, 1), Math.Max(h, 1), 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, w, h));
        }
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static Task Sta(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            _ = Run();
            Dispatcher.Run();
            async Task Run()
            {
                try { await action(); tcs.TrySetResult(); }
                catch (Exception ex) { tcs.TrySetException(ex); }
                finally { Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private sealed class Dialogs(string folder) : IFileDialogService, IImageFileDialogs, IPasswordPrompt, IUserDialogs
    {
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => Path.Combine(folder, "out.pdf");
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath) => Path.Combine(folder, "out.docx");
        public string? OpenImage() => null;
        public string? SaveImageAs(string suggestedFileName) => null;
        public string? PedirSenha(string arquivo, string? motivo) => null;
        public MessageBoxResult Show(string text, string caption, MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None) =>
            buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel ? MessageBoxResult.No : MessageBoxResult.OK;
    }

    private sealed class NoExport : IOfficeExportPipeline
    {
        public OfficeExportResult Export(string pdfPath, OfficeExportFormat format, string outputPath,
            ExportMode? mode = null, CancellationToken cancellationToken = default) =>
            new(format, true, outputPath, null, null, [], 0, 0, 0, 0);
    }
}
