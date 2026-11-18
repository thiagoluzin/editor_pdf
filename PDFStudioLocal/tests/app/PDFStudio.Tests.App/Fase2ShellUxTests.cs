using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.Security;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed class Fase2ShellUxTests
{
    [Fact]
    public void PrintRangeParser_AndCommandPaletteFilter_WorkEndToEnd()
    {
        Assert.Equal([0, 1, 2], PrintRangeParser.ResolveZeroBasedPages(3, PrintPageScope.All, 1, null));
        Assert.Equal([2], PrintRangeParser.ResolveZeroBasedPages(5, PrintPageScope.CurrentPage, 3, null));
        Assert.Equal([0, 2, 3], PrintRangeParser.ResolveZeroBasedPages(5, PrintPageScope.CustomRange, 1, "1, 3-4"));

        var enabledCmd = new RelayCommand(() => { }, () => true);
        var disabledCmd = new RelayCommand(() => { }, () => false);
        CommandPaletteItem[] items =
        [
            new("print", "Imprimir...", "Arquivo", "Ctrl+P", enabledCmd),
            new("split", "Dividir PDF...", "Ferramentas", "", enabledCmd),
            new("disabled", "Desabilitado", "Ferramentas", "", disabledCmd),
        ];

        Assert.Equal(2, CommandPaletteFilter.Filter(items, null).Count);
        var match = Assert.Single(CommandPaletteFilter.Filter(items, "imprimir"));
        Assert.Equal("print", match.Id);
        var byShortcut = Assert.Single(CommandPaletteFilter.Filter(items, "ctrl+p"));
        Assert.Equal("print", byShortcut.Id);
    }

    [Fact]
    public Task CommandPalette_FiltersAndExecutesSplitCommand() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        var splitRequested = false;
        vm.OpenSplitRequested += (_, _) => splitRequested = true;

        vm.ToggleCommandPaletteCommand.Execute(null);
        Assert.True(vm.IsCommandPaletteOpen);

        vm.CommandPaletteQuery = "dividir";
        var item = Assert.Single(vm.FilteredCommandPaletteItems);
        Assert.Equal("split-pdf", item.Id);

        vm.ExecuteCommandPaletteItemCommand.Execute(item);
        Assert.False(vm.IsCommandPaletteOpen);
        Assert.True(splitRequested);
    });

    [Fact]
    public Task PrintCommand_InvokesPrintServiceWithActiveDocument() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        var printService = new RecordingPrintService();
        using var vm = CreateVm(dialogs, printService);

        Assert.False(vm.PrintCommand.CanExecute(null));
        await vm.OpenFileAsync(scope.Sample1Page);

        Assert.True(vm.PrintCommand.CanExecute(null));
        vm.PrintCommand.Execute(null);

        var req = Assert.Single(printService.Requests);
        Assert.Equal("s1.pdf", req.DocumentTitle);
        Assert.Equal(1, req.CurrentPageOneBased);
    });

    [Fact]
    public Task MultiTabAndSplitView_IsolateTabsAndPopulateSecondaryViewer() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        Assert.NotNull(vm.Viewer);
        await WaitForAnalysis(vm);
        var tab1 = vm.ActiveTab;
        Assert.NotNull(tab1);
        Assert.Single(vm.Tabs);
        var viewer1 = vm.Viewer!;

        Assert.True(await vm.OpenInNewTabAsync(scope.Sample3Pages));
        await WaitForAnalysis(vm);
        var tab2 = vm.ActiveTab;
        Assert.NotNull(tab2);
        Assert.NotSame(tab1, tab2);
        Assert.Equal(2, vm.Tabs.Count);
        var viewer2 = vm.Viewer!;
        Assert.NotSame(viewer1, viewer2);

        // Edita somente a aba 2; aba 1 continua limpa.
        viewer2.IsInsertMode = true;
        var z = viewer2.Zoom;
        Assert.True(viewer2.BeginInsertDrag(0, 40 * z, 90 * z));
        Assert.True(viewer2.EndInsertDrag(0, 280 * z, 140 * z), viewer2.EditMessage);
        viewer2.Pages[0].InlineEdit!.Text = "EDICAO ABA 2";
        viewer2.CommitInsertText();
        Assert.True(viewer2.Insertion.CanApplyNow, viewer2.Insertion.Message);
        viewer2.Insertion.ApplyCommand.Execute(null);
        Assert.True(vm.HasUnsavedEdits);

        // Alterna para aba 1 e liga Split View (mostra aba 2 no painel secundário).
        vm.SelectTabCommand.Execute(tab1);
        Assert.Same(tab1, vm.ActiveTab);
        Assert.Same(viewer1, vm.Viewer);
        Assert.False(vm.HasUnsavedEdits);
        Assert.True(tab2!.IsDirty);

        await vm.ToggleSplitViewCommand.ExecuteAsync(null);
        Assert.True(vm.IsSplitViewActive);
        Assert.Same(viewer2, vm.SecondaryViewer);

        // Fecha aba 2 e depois desliga Split View.
        await vm.CloseTabCommand.ExecuteAsync(tab2);
        Assert.Single(vm.Tabs);
        Assert.False(vm.IsSplitViewActive);
        Assert.Null(vm.SecondaryViewer);
    });

    [Fact]
    public Task SmartDarkModeAndUnifiedInspector_SyncViewerAndActiveTabIndex() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        Assert.False(vm.IsRightInspectorVisible);
        Assert.False(vm.Viewer!.IsSmartDarkMode);

        vm.ToggleSmartPageInvertCommand.Execute(null);
        Assert.True(vm.IsSmartPageInvert);
        Assert.True(vm.Viewer!.IsSmartDarkMode);

        vm.Viewer.IsEditMode = true;
        Assert.True(vm.IsRightInspectorVisible);
        Assert.Equal(0, vm.ActiveInspectorTabIndex);

        vm.Viewer.IsInsertMode = true;
        Assert.Equal(1, vm.ActiveInspectorTabIndex);

        vm.ToggleDiagnosticsCommand.Execute(null);
        Assert.True(vm.IsDiagnosticsVisible);
        Assert.Equal(2, vm.ActiveInspectorTabIndex);

        vm.AbrirPainelRegioesCommand.Execute(null);
        Assert.True(vm.IsPainelRegioesVisivel);
        Assert.Equal(3, vm.ActiveInspectorTabIndex);
    });

    private static MainViewModel CreateVm(StubDialogs dialogs, IPdfPrintService? printService = null) =>
        new(
            new PdfiumDocumentService(),
            dialogs,
            dialogs,
            dialogs,
            new StubExport(),
            new EditableCopyPreparer(new QpdfTool()),
            dialogs: dialogs,
            printService: printService);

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

    private sealed class RecordingPrintService : IPdfPrintService
    {
        public List<PrintRequest> Requests { get; } = [];

        public bool Print(IPdfDocument document, PrintRequest request)
        {
            Requests.Add(request);
            return true;
        }
    }

    private sealed class TempScope : IDisposable
    {
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"pdfstudio-f2-{Guid.NewGuid():N}");
        public string Sample1Page { get; }
        public string Sample3Pages { get; }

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
            Sample3Pages = Path.Combine(Folder, "s3.pdf");
            File.Copy(Path.Combine(root.FullName, "tests/corpus/pdf/sample-01-texto-1pagina.pdf"), Sample1Page);
            File.Copy(Path.Combine(root.FullName, "tests/corpus/pdf/sample-02-texto-3paginas.pdf"), Sample3Pages);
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

    private sealed class StubDialogs(string folder) : IFileDialogService, IImageFileDialogs, IPasswordPrompt, IUserDialogs
    {
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => Path.Combine(folder, "out.pdf");
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath) => Path.Combine(folder, $"out.{format}");
        public string? OpenImage() => null;
        public string? SaveImageAs(string suggestedFileName) => null;
        public string? PedirSenha(string arquivo, string? motivo) => null;
        public MessageBoxResult Show(
            string text,
            string caption,
            MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None) =>
            buttons == MessageBoxButton.YesNo ? MessageBoxResult.Yes : MessageBoxResult.OK;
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
