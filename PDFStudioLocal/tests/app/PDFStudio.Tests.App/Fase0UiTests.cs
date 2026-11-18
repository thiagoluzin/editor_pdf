using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.Security;
using PDFStudio.UI.Split;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed class Fase0UiTests
{
    [Fact]
    public async Task SplitViewModel_PlansAndSplitsThreePagePdf()
    {
        using var scope = new TempScope();
        var qpdf = new QpdfTool();
        var pipeline = new SplitPipeline(qpdf);
        var dialog = new StubSplitDialog(scope.OutputDir);
        using var vm = new SplitViewModel(pipeline, qpdf, dialog);

        vm.Initialize(scope.Sample3Pages, scope.Sample3Pages, hasUnsavedEdits: false);
        vm.SelectedMode = SplitMode.FixedSize;
        vm.PagesPerFileText = "2";
        vm.OutputDirectory = scope.OutputDir;
        vm.NamePattern = "parte_{n}.pdf";
        vm.Overwrite = true;

        Assert.Equal(3, vm.PageCount);
        Assert.NotNull(vm.CurrentPlan);
        Assert.False(vm.CurrentPlan!.HasErrors, string.Join("; ", vm.ValidationMessages));
        Assert.Equal(2, vm.PreviewParts.Count);
        Assert.True(vm.SplitCommand.CanExecute(null));

        await vm.SplitCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.ReportItems.Count);
        Assert.All(vm.ReportItems, part => Assert.True(part.Success, part.FailureReason));
        Assert.Equal(2, qpdf.PageCount(vm.ReportItems[0].FullPath));
        Assert.Equal(1, qpdf.PageCount(vm.ReportItems[1].FullPath));
    }

    [Fact]
    public async Task ProtectPdfViewModel_ProtectsAndRemovesPassword()
    {
        using var scope = new TempScope();
        var protector = new PdfProtector();
        var unprotector = new PdfUnprotector();
        var dialogs = new StubAppDialogs(scope.Folder);
        var vm = new ProtectPdfViewModel(protector, unprotector, dialogs);

        var protectedPath = Path.Combine(scope.Folder, "protegido.pdf");
        var unlockedPath = Path.Combine(scope.Folder, "desbloqueado.pdf");

        vm.Initialize(scope.Sample1Page, protectMode: true);
        vm.DestinationPath = protectedPath;

        var protResult = await vm.ProtectAsync("abrir123", "dono456");
        Assert.True(protResult.Sucesso, protResult.Mensagem);
        Assert.True(File.Exists(protectedPath));
        Assert.ThrowsAny<Exception>(() =>
        {
            using var locked = PdfDocument.Open(protectedPath);
        });

        vm.IsUnprotectMode = true;
        vm.SourcePath = protectedPath;
        vm.DestinationPath = unlockedPath;

        var unprotResult = await vm.UnprotectAsync("abrir123");
        Assert.True(unprotResult.Sucesso, unprotResult.Mensagem);
        Assert.True(File.Exists(unlockedPath));

        using var opened = PdfDocument.Open(unlockedPath);
        Assert.Equal(1, opened.NumberOfPages);
    }

    [Fact]
    public Task OfficeExportCommands_PassExplicitEditableAndFidelityModes() => Sta(async () =>
    {
        using var scope = new TempScope();
        var export = new RecordingOfficeExport();
        var dialogs = new StubAppDialogs(scope.Folder);
        using var vm = new MainViewModel(
            new PdfiumDocumentService(),
            dialogs,
            dialogs,
            dialogs,
            export,
            new EditableCopyPreparer(new QpdfTool()),
            dialogs: dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((vm.IsClassifying || vm.IsIndexing) && DateTime.UtcNow < until)
        {
            await Task.Delay(25);
        }

        await vm.ExportWordCommand.ExecuteAsync(null);
        await vm.ExportWordFidelityCommand.ExecuteAsync(null);
        await vm.ExportPowerPointCommand.ExecuteAsync(null);
        await vm.ExportPowerPointEditableCommand.ExecuteAsync(null);

        Assert.Collection(export.Calls,
            call => Assert.Equal((OfficeExportFormat.Word, ExportMode.Editable), call),
            call => Assert.Equal((OfficeExportFormat.Word, ExportMode.Fidelity), call),
            call => Assert.Equal((OfficeExportFormat.PowerPoint, ExportMode.Fidelity), call),
            call => Assert.Equal((OfficeExportFormat.PowerPoint, ExportMode.Editable), call));
    });

    [Fact]
    public Task Viewer_MultilineInsertionAndDeleteSelectedText_UpdatesAndUndoes() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubAppDialogs(scope.Folder);
        var export = new RecordingOfficeExport();
        using var vm = new MainViewModel(
            new PdfiumDocumentService(),
            dialogs,
            dialogs,
            dialogs,
            export,
            new EditableCopyPreparer(new QpdfTool()),
            dialogs: dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((vm.IsClassifying || vm.IsIndexing) && DateTime.UtcNow < until)
        {
            await Task.Delay(25);
        }

        var viewer = vm.Viewer!;
        viewer.IsInsertMode = true;
        var z = viewer.Zoom;
        Assert.True(viewer.BeginInsertDrag(0, 30 * z, 70 * z));
        Assert.True(viewer.EndInsertDrag(0, 270 * z, 150 * z), viewer.EditMessage);
        viewer.Pages[0].InlineEdit!.Text = "LINHA_UM\nLINHA_DOIS";
        viewer.CommitInsertText();
        Assert.True(viewer.Insertion.CanApplyNow, viewer.Insertion.Message);
        viewer.Insertion.ApplyCommand.Execute(null);
        viewer.IsInsertMode = false;
        viewer.IsEditMode = true;

        var pageModel = viewer.ObjectProvider!.GetPageModel(0)!;
        var draftBlock = Assert.Single(pageModel.InsertedTextObjects);
        var centerX = (draftBlock.BoundingBox.Left + draftBlock.BoundingBox.Right) * 0.5;
        var centerY = (draftBlock.BoundingBox.Bottom + draftBlock.BoundingBox.Top) * 0.5;
        var px = TextObjectHitTester.DisplayGeometry(pageModel, z).ToPixels(centerX, centerY);
        viewer.SelectObjectAt(0, px.X, px.Y);
        Assert.Same(draftBlock, viewer.SelectedObject);
        Assert.True(viewer.DeleteSelectedTextCommand.CanExecute(null));
        viewer.DeleteSelectedTextCommand.Execute(null);
        Assert.Empty(pageModel.InsertedTextObjects);

        vm.UndoCommand.Execute(null);
        Assert.Single(pageModel.InsertedTextObjects);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);

        until = DateTime.UtcNow.AddSeconds(20);
        while ((vm.IsClassifying || vm.IsIndexing) && DateTime.UtcNow < until)
        {
            await Task.Delay(25);
        }

        viewer = vm.Viewer!;
        using (var savedDoc = PdfDocument.Open(viewer.FilePath))
        {
            var pageText = savedDoc.GetPage(1).Text;
            Assert.Contains("LINHA_UM", pageText);
            Assert.Contains("LINHA_DOIS", pageText);
        }

        viewer.IsEditMode = true;
        var refreshedPage = viewer.ObjectProvider!.GetPageModel(0)!;
        for (var i = 0; i < refreshedPage.TextObjects.Count + 5; i++)
        {
            viewer.SelectAdjacentObject(1);
            if (viewer.SelectedObject?.CurrentText.Contains("LINHA_UM", StringComparison.Ordinal) == true)
            {
                break;
            }
        }

        var savedTarget = viewer.SelectedObject;
        Assert.NotNull(savedTarget);
        Assert.Contains("LINHA_UM", savedTarget!.CurrentText);
        Assert.True(viewer.DeleteSelectedTextCommand.CanExecute(null));
        viewer.DeleteSelectedTextCommand.Execute(null);
        Assert.Equal(string.Empty, savedTarget.CurrentText);

        vm.UndoCommand.Execute(null);
        Assert.Contains("LINHA_UM", savedTarget.CurrentText);

        vm.RedoCommand.Execute(null);
        Assert.Equal(string.Empty, savedTarget.CurrentText);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);

        using (var deletedDoc = PdfDocument.Open(viewer.FilePath))
        {
            var pageText = deletedDoc.GetPage(1).Text;
            Assert.DoesNotContain("LINHA_UM", pageText);
        }
    });

    [Fact]
    public Task DiContainer_ResolvesSplitAndProtectWindows() => Sta(async () =>
    {
        var services = new ServiceCollection();
        PDFStudio.App.App.ConfigureServices(new HostBuilderContext(new Dictionary<object, object>()), services);
        using var provider = services.BuildServiceProvider();

        using var splitVm = provider.GetRequiredService<SplitViewModel>();
        Assert.NotNull(splitVm);
        var protectVm = provider.GetRequiredService<ProtectPdfViewModel>();
        Assert.NotNull(protectVm);
        Assert.NotNull(provider.GetRequiredService<ISplitPipeline>());
        Assert.NotNull(provider.GetRequiredService<IPdfUnprotector>());

        var splitWindow = provider.GetRequiredService<SplitWindow>();
        var protectWindow = provider.GetRequiredService<ProtectPdfWindow>();
        foreach (var win in new System.Windows.Window[] { splitWindow, protectWindow })
        {
            win.Left = -10000;
            win.Top = -10000;
            win.ShowActivated = false;
            win.ShowInTaskbar = false;
            win.Show();
        }

        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        splitWindow.Close();
        protectWindow.Close();
    });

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
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"pdfstudio-f0-{Guid.NewGuid():N}");
        public string OutputDir { get; }
        public string Sample1Page { get; }
        public string Sample3Pages { get; }

        public TempScope()
        {
            Directory.CreateDirectory(Folder);
            OutputDir = Path.Combine(Folder, "out");
            Directory.CreateDirectory(OutputDir);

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

    private sealed class StubSplitDialog(string outputDir) : ISplitFileDialog
    {
        public string? OpenSourcePdf() => null;
        public string? SelectOutputFolder() => outputDir;
    }

    private sealed class StubAppDialogs(string folder) : IFileDialogService, IImageFileDialogs, IPasswordPrompt, IUserDialogs
    {
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => Path.Combine(folder, "destino.pdf");
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath) =>
            Path.Combine(folder, $"export_{Guid.NewGuid():N}.{format}");
        public string? OpenImage() => null;
        public string? SaveImageAs(string suggestedFileName) => null;
        public string? PedirSenha(string arquivo, string? motivo) => null;
        public System.Windows.MessageBoxResult Show(
            string text,
            string caption,
            System.Windows.MessageBoxButton buttons = System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage icon = System.Windows.MessageBoxImage.None,
            System.Windows.MessageBoxResult defaultResult = System.Windows.MessageBoxResult.None) =>
            System.Windows.MessageBoxResult.OK;
    }

    private sealed class RecordingOfficeExport : IOfficeExportPipeline
    {
        public List<(OfficeExportFormat Format, ExportMode? Mode)> Calls { get; } = [];

        public OfficeExportResult Export(
            string pdfPath,
            OfficeExportFormat format,
            string outputPath,
            ExportMode? mode = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((format, mode));
            return new OfficeExportResult(format, true, outputPath, null, null, [], 1, 0, 0, 0);
        }
    }
}
