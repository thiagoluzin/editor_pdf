using System.IO;
using System.Windows;
using System.Windows.Threading;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed class Fase7AppAutomationTests
{
    [Fact]
    public Task ActionWizardAndLocalSummarizer_WorkInMainViewModelWithClickableCitations() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        vm.OpenInspectorTabCommand.Execute("Automacao");
        Assert.True(vm.IsAutomationPaneOpen);
        Assert.Equal(7, vm.ActiveInspectorTabIndex);

        // 1. Assistente Local Offline gera resumo e citações clicáveis
        vm.GenerateLocalSummaryCommand.Execute(null);
        Assert.Contains("Resumo Local Offline", vm.LocalSummaryText);
        Assert.NotEmpty(vm.SummaryCitations);

        vm.NavigateToCitationCommand.Execute(vm.SummaryCitations[0]);
        Assert.Equal(vm.SummaryCitations[0].OneBasedPageNumber, vm.Viewer!.CurrentPage);

        // 2. Action Wizard executa fluxo automatizado ("Preparar Processo Jurídico" com Marca d'Água + Bates + PDF/A-2b)
        vm.SelectedActionWizardPreset = vm.ActionWizardPresets[0];
        vm.Thumbnails!.SelectedIndex = 0;
        vm.Thumbnails.RotateClockwiseCommand.Execute(null);
        Assert.True(vm.HasUnsavedEdits);
        await vm.RunActionWizardCommand.ExecuteAsync(null);
        await WaitForAnalysis(vm);

        Assert.True(vm.ActionWizardStatusText.Contains("Preparar Processo Jurídico"), vm.ActionWizardStatusText);
        Assert.Equal(90, new PDFStudio.Analysis.PdfAnalyzer().Analyze(scope.Sample1Page).Pages[0].Rotation);
        Assert.False(vm.HasUnsavedEdits);
        Assert.False(PdfAEngine.Validate(scope.Sample1Page).IsCompliant);
    });

    [Fact]
    public Task CustomIconAndQuickInstaller_WorkInMainViewModel() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        var sourceDir = Path.Combine(scope.Folder, "src-app");
        var targetDir = Path.Combine(scope.Folder, "installed-app");
        Directory.CreateDirectory(sourceDir);
        await File.WriteAllTextAsync(Path.Combine(sourceDir, "PDFStudio.App.exe"), "stub-exe");

        // Personaliza tema e selo ao vivo
        vm.SelectedIconPreset = vm.IconPresets[1]; // Indigo Studio
        vm.CustomIconBadgeText = "LEX";
        Assert.Equal("LEX", vm.CustomIconBadgeText);

        vm.InstallerSourceDirectory = sourceDir;
        vm.InstallerTargetDirectory = targetDir;

        vm.ExportCustomIconCommand.Execute(null);
        Assert.True(File.Exists(Path.Combine(targetDir, "appicon.ico")));
        Assert.True(File.Exists(Path.Combine(targetDir, "appicon.png")));

        await vm.RunQuickInstallerCommand.ExecuteAsync(null);
        Assert.Equal(100, vm.InstallerProgressPercent);
        Assert.True(File.Exists(Path.Combine(targetDir, "PDFStudio.App.exe")));
        Assert.True(File.Exists(Path.Combine(targetDir, "install-manifest.json")));
    });

    [Fact]
    public Task Wizard_KeepsReorderedAndDeletedPages() => Sta(async () =>
    {
        using var scope = new TempScope();
        await using var vm = CreateVm(new StubDialogs(scope.Folder));
        var input = scope.CopySample("sample-02-texto-3paginas.pdf");
        await vm.OpenFileAsync(input);
        await WaitForAnalysis(vm);
        var thumbnails = vm.Thumbnails!;
        thumbnails.SelectedIndex = 2;
        thumbnails.MoveSelectionTo(0);
        thumbnails.SelectedIndex = 1;
        thumbnails.DeleteCommand.Execute(null);
        vm.SelectedActionWizardPreset = vm.ActionWizardPresets[0];
        await vm.RunActionWizardCommand.ExecuteAsync(null);
        using var saved = UglyToad.PdfPig.PdfDocument.Open(input);
        Assert.Equal(2, saved.NumberOfPages);
        Assert.Contains("Pagina 3 de 3", saved.GetPage(1).Text);
        Assert.Contains("Pagina 2 de 3", saved.GetPage(2).Text);
        Assert.False(vm.HasUnsavedEdits);
    });

    [Fact]
    public Task FailedWizard_PreservesPendingRotationAndOriginalBytes() => Sta(async () =>
    {
        using var scope = new TempScope();
        using var vm = CreateVm(new StubDialogs(scope.Folder));
        var input = scope.CopySample("hard-15-misto-imagem-texto.pdf");
        var original = File.ReadAllBytes(input);
        await vm.OpenFileAsync(input);
        await WaitForAnalysis(vm);
        vm.Thumbnails!.SelectedIndex = 0;
        vm.Thumbnails.RotateClockwiseCommand.Execute(null);
        vm.SelectedActionWizardPreset = vm.ActionWizardPresets[1];
        await vm.RunActionWizardCommand.ExecuteAsync(null);
        Assert.True(vm.HasUnsavedEdits);
        Assert.False(File.Exists(Path.Combine(scope.Folder, "out.pdf")));
        Assert.Equal(original, File.ReadAllBytes(input));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits);
        Assert.Equal(90, new PDFStudio.Analysis.PdfAnalyzer().Analyze(input).Pages[0].Rotation);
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
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"pdfstudio-f7a-{Guid.NewGuid():N}");
        public string Sample1Page { get; }

        public TempScope() => Sample1Page = CopySample("sample-01-texto-1pagina.pdf");

        public string CopySample(string name)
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

            var copy = Path.Combine(Folder, name);
            File.Copy(Path.Combine(root.FullName, "tests/corpus/pdf", name), copy);
            return copy;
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
