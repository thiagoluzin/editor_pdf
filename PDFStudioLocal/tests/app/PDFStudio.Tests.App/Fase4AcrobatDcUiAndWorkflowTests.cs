using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Outlines;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed class Fase4AcrobatDcUiAndWorkflowTests
{
    [Fact]
    public Task AcrobatDcShell_SwitchesViewsRailsAndPreservesRequiredNamedControls() => SessionTests.Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        Assert.True(vm.IsHomeViewActive);
        Assert.False(vm.IsDocumentViewActive);

        var main = new MainWindow(vm, new ServiceCollection().BuildServiceProvider())
        {
            Left = -10000,
            Top = -10000,
            ShowInTaskbar = false,
            ShowActivated = false,
        };

        try
        {
            Assert.NotNull(main.FindName("SearchBox"));
            Assert.NotNull(main.FindName("EditModeToggle"));
            Assert.NotNull(main.FindName("InsertModeToggle"));
            Assert.NotNull(main.FindName("InsertImageModeToggle"));
            Assert.NotNull(main.FindName("CommandPaletteBox"));

            await vm.OpenFileAsync(scope.Sample1Page);
            await WaitForAnalysis(vm);

            Assert.True(vm.IsDocumentViewActive);
            Assert.False(vm.IsHomeViewActive);
            Assert.False(vm.IsToolsViewActive);

            vm.ShowToolsCenterCommand.Execute(null);
            Assert.True(vm.IsToolsViewActive);
            Assert.False(vm.IsDocumentViewActive);

            vm.OpenInspectorTabCommand.Execute("Comentar");
            Assert.True(vm.IsDocumentViewActive);
            Assert.True(vm.IsRightInspectorVisible);
            Assert.Equal(4, vm.ActiveInspectorTabIndex);

            vm.SelectLeftRailTabCommand.Execute("1");
            Assert.True(vm.IsLeftRailBookmarksTab);
            Assert.True(vm.IsLeftRailVisible);

            vm.SelectLeftRailTabCommand.Execute("1");
            Assert.False(vm.IsLeftRailExpanded);

            vm.SelectLeftRailTabCommand.Execute("2");
            Assert.True(vm.IsLeftRailCommentsTab);
            Assert.True(vm.IsLeftRailVisible);
        }
        finally
        {
            main.Close();
        }
    });

    [Fact]
    public Task ResizingDocument_KeepsPagesInspectorAndCommandsInView() => SessionTests.Sta(async () =>
    {
        using var scope = new TempScope();
        using var vm = CreateVm(new StubDialogs(scope.Folder));
        var main = new MainWindow(vm, new ServiceCollection().BuildServiceProvider())
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000, Top = -10000
        };
        main.Show();
        try
        {
            await vm.OpenFileAsync(scope.Sample1Page);
            await WaitForAnalysis(vm);
            vm.OpenInspectorTabCommand.Execute("Comentar");
            await vm.ToggleSplitViewCommand.ExecuteAsync(null);
            foreach (var (width, height) in new[] { (1280, 752), (760, 580), (640, 480), (1440, 900) })
            {
                main.Width = width;
                main.Height = height;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                main.UpdateLayout();
                var page = (FrameworkElement)main.FindName("PageArea");
                var split = (FrameworkElement)main.FindName("SplitArea");
                var inspector = (FrameworkElement)main.FindName("Inspector");
                Assert.True(page.ActualWidth >= 180 && page.ActualHeight >= 160);
                Assert.Equal(PdfZoomMode.FitPage, vm.Viewer!.ZoomMode);
                Assert.True(vm.Viewer.Pages[0].Width <= page.ActualWidth + 1);
                Assert.True(vm.Viewer.Pages[0].Height <= page.ActualHeight + 1);
                Assert.InRange(Math.Abs(page.ActualWidth - split.ActualWidth), 0, 2);
                Assert.Equal(width < 820 ? 1 : 0, Grid.GetRow(inspector));
                var content = (FrameworkElement)main.Content;
                foreach (var name in new[] { "PageArea", "SplitArea", "Inspector", "DocumentTools", "DocumentSearch" })
                {
                    var element = (FrameworkElement)main.FindName(name);
                    Assert.True(element.IsVisible);
                    var bounds = element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
                    Assert.InRange(bounds.Left, -1, content.ActualWidth);
                    Assert.InRange(bounds.Right, 0, content.ActualWidth + 1);
                    Assert.InRange(bounds.Bottom, 0, content.ActualHeight + 1);
                }
            }
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task Fase4EndToEnd_AnnotationsStampsBatesWatermarkOutlinesCropAndSavePersist() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        await using var vm = CreateVm(dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        vm.NewBookmarkTitle = "Capa do Contrato";
        vm.AddBookmarkCommand.Execute(null);
        Assert.Single(vm.Bookmarks);
        Assert.Equal("Capa do Contrato", vm.Bookmarks[0].Title);
        Assert.True(vm.HasUnsavedEdits);

        vm.AddHighlightCommand.Execute(null);
        vm.StickyNoteText = "Validado no jurídico";
        vm.AddStickyNoteCommand.Execute(null);
        vm.AddStampCommand.Execute("APROVADO");
        vm.WatermarkText = "CONFIDENCIAL";
        vm.ApplyWatermarkCommand.Execute(null);
        vm.FooterCenterText = "Página {page} de {total}";
        vm.ApplyHeaderFooterCommand.Execute(null);
        vm.BatesPrefix = "LEG-";
        vm.BatesStartNumber = 100;
        vm.ApplyBatesNumberingCommand.Execute(null);
        vm.CropMarginPt = 18.0;
        vm.ApplyCropCurrentPageCommand.Execute(null);

        Assert.True(vm.PageAnnotations.Count >= 6);
        Assert.Contains(vm.PageAnnotations, a => a.Kind == PdfAnnotationKind.Highlight);
        Assert.Contains(vm.PageAnnotations, a => a.Kind == PdfAnnotationKind.Stamp && a.Text == "APROVADO");
        Assert.Contains(vm.PageAnnotations, a => a.Kind == PdfAnnotationKind.Watermark && a.Text == "CONFIDENCIAL");
        Assert.Contains(vm.PageAnnotations, a => a.Kind == PdfAnnotationKind.BatesNumber && a.Text == "LEG-000100");

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(MainViewModel.SaveOutcome.PublishedAndReopened, vm.LastSaveOutcome);
        Assert.NotNull(vm.Viewer);

        // Após salvar e reabrir o arquivo salvo, os marcadores (/Outlines) permanecem no PDF em disco.
        var persistedBookmarks = PdfOutlineEngine.ReadBookmarks(scope.Sample1Page);
        Assert.Single(persistedBookmarks);
        Assert.Equal("Capa do Contrato", persistedBookmarks[0].Title);
    });

    private static MainViewModel CreateVm(StubDialogs dialogs) =>
        new(
            new PdfiumDocumentService(),
            dialogs,
            dialogs,
            dialogs,
            new StubExport(),
            new EditableCopyPreparer(new QpdfTool()),
            dialogs: dialogs);

    private static async Task WaitForAnalysis(MainViewModel vm)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((vm.IsClassifying || vm.IsIndexing) && DateTime.UtcNow < until)
        {
            await Task.Delay(25);
        }

        Assert.NotNull(vm.Viewer);
    }

    private static Task Sta(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var context = new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher);
            SynchronizationContext.SetSynchronizationContext(context);
            _ = Run();
            Dispatcher.Run();

            async Task Run()
            {
                try
                {
                    await action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private sealed class TempScope : IDisposable
    {
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"pdfstudio-f4a-{Guid.NewGuid():N}");
        public string Sample1Page { get; }

        public TempScope()
        {
            Directory.CreateDirectory(Folder);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx")))
            {
                root = root.Parent;
            }

            if (root is null)
            {
                throw new InvalidOperationException("Repository root not found.");
            }

            Sample1Page = Path.Combine(Folder, "s1.pdf");
            File.Copy(Path.Combine(root.FullName, "tests/corpus/pdf/sample-01-texto-1pagina.pdf"), Sample1Page);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Folder))
                {
                    Directory.Delete(Folder, recursive: true);
                }
            }
            catch
            {
                // Melhor esforço de limpeza em diretório temporário de teste.
            }
        }
    }

    private sealed class StubDialogs(string folder) : IFileDialogService, IImageFileDialogs, IProtectedDocumentEditor, IUserDialogs
    {
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => Path.Combine(folder, "out.pdf");
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath) => Path.Combine(folder, $"out.{format}");
        public string? OpenImage() => null;
        public string? SaveImageAs(string suggestedFileName) => null;
        public bool OpenProtectedDocument(string path) => false;
        public MessageBoxResult Show(
            string text,
            string caption,
            MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None) =>
            MessageBoxResult.OK;
    }

    private sealed class StubExport : IOfficeExportPipeline
    {
        public OfficeExportResult Export(
            string pdfPath,
            OfficeExportFormat format,
            string outputPath,
            ExportMode? mode = null,
            CancellationToken cancellationToken = default) =>
            new(format, true, outputPath, null, null, [], 0, 0, 0, 0);
    }
}
