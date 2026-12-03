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
    public Task RenderShellSnapshots() => SessionTests.Sta(async () =>
    {
        var outDir = Environment.GetEnvironmentVariable("PDFSTUDIO_UI_SNAPSHOT_DIR");
        if (string.IsNullOrWhiteSpace(outDir))
        {
            return;
        }

        Directory.CreateDirectory(outDir);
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
            Width = 1280,
            Height = 752,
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
                var view = Assert.IsType<PdfViewerControl>(main.FindName("PrimaryViewerControl"));
                var host = Assert.IsType<System.Windows.Controls.Border>(view.FindName("DraftHost"));
                var panel = Assert.IsType<TextDraftPanel>(host.Child);
                var editor = Assert.IsType<System.Windows.Controls.TextBox>(panel.FindName("DraftEditor"));
                Assert.True(editor.ActualWidth > 300 && editor.ActualHeight > 80, $"{editor.ActualWidth} × {editor.ActualHeight}");
                var origin = host.TranslatePoint(new Point(), view);
                Assert.InRange(origin.X + host.ActualWidth, 1, view.ActualWidth);
                Assert.InRange(origin.Y + host.ActualHeight, 1, view.ActualHeight);
                Assert.Empty(main.OwnedWindows.OfType<TextDraftWindow>());
                Save(main, Path.Combine(outDir, "04-editando-texto.png"));
                var grip = Assert.IsType<System.Windows.Controls.Primitives.Thumb>(panel.FindName("SizeGrip"));
                var beforeWidth = host.ActualWidth;
                var beforeHeight = host.ActualHeight;
                grip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(65, 30)
                    { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
                await Pump(150);
                Assert.True(host.ActualWidth > beforeWidth && host.ActualHeight > beforeHeight);
                var handle = Assert.IsType<System.Windows.Controls.Primitives.Thumb>(panel.FindName("MoveGrip"));
                handle.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(-1500, -1500)
                    { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
                await Pump(150);
                Assert.InRange(System.Windows.Controls.Canvas.GetLeft(host), 0, 5);
                Assert.InRange(System.Windows.Controls.Canvas.GetTop(host), 0, 5);
                main.Width = 760;
                main.Height = 580;
                await Pump(300);
                var corner = host.TranslatePoint(new Point(host.ActualWidth, host.ActualHeight), view);
                Assert.InRange(corner.X, 1, view.ActualWidth);
                Assert.InRange(corner.Y, 1, view.ActualHeight);
                Assert.Same(panel, host.Child);
                Save(main, Path.Combine(outDir, "07-edicao-redimensionada.png"));
                vm.Viewer.CancelInlineEdit();
                main.Width = 1280;
                main.Height = 752;
            }

            vm.ShowToolsCenterCommand.Execute(null);
            await Pump(500);
            Save(main, Path.Combine(outDir, "05-ferramentas.png"));
            main.Width = 760;
            main.Height = 580;
            vm.OpenInspectorTabCommand.Execute("Comentar");
            await Pump(400);
            Save(main, Path.Combine(outDir, "06-janela-compacta.png"));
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
        var origin = content.TranslatePoint(new Point(), window);
        var w = (int)Math.Ceiling(content.ActualWidth + Math.Max(0, origin.X) + content.Margin.Right);
        var h = (int)Math.Ceiling(content.ActualHeight + Math.Max(0, origin.Y) + content.Margin.Bottom);
        var rtb = new RenderTargetBitmap(Math.Max(w, 1), Math.Max(h, 1), 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            var bounds = new Rect(0, 0, w, h);
            dc.DrawRectangle(new VisualBrush(window) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds },
                null, bounds);
        }
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private sealed class Dialogs(string folder) : IFileDialogService, IImageFileDialogs, IProtectedDocumentEditor, IUserDialogs
    {
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => Path.Combine(folder, "out.pdf");
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath) => Path.Combine(folder, "out.docx");
        public string? OpenImage() => null;
        public string? SaveImageAs(string suggestedFileName) => null;
        public bool OpenProtectedDocument(string path) => false;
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
