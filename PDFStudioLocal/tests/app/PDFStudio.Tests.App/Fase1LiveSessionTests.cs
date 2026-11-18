using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed class Fase1LiveSessionTests
{
    [Fact]
    public Task EditingText_RefreshesCanvasBitmapBeforeSave_AndKeepsOriginalFileUntouched() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = new MainViewModel(
            new PdfiumDocumentService(),
            dialogs,
            dialogs,
            dialogs,
            new StubExport(),
            new EditableCopyPreparer(new QpdfTool()),
            dialogs: dialogs);

        var originalBytes = File.ReadAllBytes(scope.Sample1Page);
        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        var viewer = vm.Viewer!;
        viewer.UpdateViewport(0, 1200, 1000);
        await WaitUntil(() => viewer.Pages[0].Image is not null);
        var beforeBitmap = (BitmapSource)viewer.Pages[0].Image!;
        var beforeRevision = viewer.RenderRevision;

        viewer.IsInsertMode = true;
        var z = viewer.Zoom;
        Assert.True(viewer.BeginInsertDrag(0, 40 * z, 90 * z));
        Assert.True(viewer.EndInsertDrag(0, 280 * z, 140 * z), viewer.EditMessage);
        viewer.Pages[0].InlineEdit!.Text = "TEXTO LIVE PREVIEW";
        viewer.CommitInsertText();
        Assert.True(viewer.Insertion.CanApplyNow, viewer.Insertion.Message);
        viewer.Insertion.ApplyCommand.Execute(null);

        // Sem chamar SaveCommand: o canvas re-renderiza automaticamente com a WorkingRevision.
        await WaitUntil(() => viewer.RenderRevision > beforeRevision, timeoutMs: 8000);

        var afterBitmap = (BitmapSource)viewer.Pages[0].Image!;
        Assert.False(BitmapsIdentical(beforeBitmap, afterBitmap), "O bitmap do canvas deveria refletir a edição antes do Ctrl+S.");
        Assert.Equal(originalBytes, File.ReadAllBytes(scope.Sample1Page));
        Assert.True(vm.HasUnsavedEdits);
    });

    [Fact]
    public Task UndoAndRedo_WorkContinuouslyAfterSave_AndSaveRevertedState() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = new MainViewModel(
            new PdfiumDocumentService(),
            dialogs,
            dialogs,
            dialogs,
            new StubExport(),
            new EditableCopyPreparer(new QpdfTool()),
            dialogs: dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        var viewer = vm.Viewer!;
        viewer.IsInsertMode = true;
        var z = viewer.Zoom;
        Assert.True(viewer.BeginInsertDrag(0, 40 * z, 90 * z));
        Assert.True(viewer.EndInsertDrag(0, 280 * z, 140 * z), viewer.EditMessage);
        viewer.Pages[0].InlineEdit!.Text = "MARCA_CONT_UNDO";
        viewer.CommitInsertText();
        Assert.True(viewer.Insertion.CanApplyNow, viewer.Insertion.Message);
        viewer.Insertion.ApplyCommand.Execute(null);

        await vm.SaveCommand.ExecuteAsync(null);
        await WaitForAnalysis(vm);

        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        Assert.True(vm.UndoCommand.CanExecute(null));
        Assert.NotNull(vm.NextUndoDescription);

        using (var savedDoc = PdfDocument.Open(scope.Sample1Page))
        {
            Assert.Contains("MARCA_CONT_UNDO", savedDoc.GetPage(1).Text);
        }

        // Ctrl+Z imediatamente após Ctrl+S cruza o checkpoint de salvamento.
        vm.UndoCommand.Execute(null);
        Assert.True(vm.HasUnsavedEdits);
        Assert.True(vm.RedoCommand.CanExecute(null));
        Assert.True(vm.SaveCommand.CanExecute(null));

        // Ctrl+Y retorna ao estado já salvo em disco.
        vm.RedoCommand.Execute(null);
        var modelAfterRedo = (vm.Viewer?.ObjectProvider as PDFStudio.Analysis.PdfDocumentObjectProvider)?.Document;
        var plansAfterRedo = vm.Viewer?.GetDirtyEditPlans().Count ?? -1;
        var insertedCount = modelAfterRedo?.Pages.Sum(p => p.InsertedTextObjects.Count) ?? -1;
        Assert.False(
            vm.HasUnsavedEdits,
            $"viewerDirty={vm.Viewer?.HasUnsavedEdits}, plans={plansAfterRedo}, inserted={insertedCount}, undo={vm.NextUndoDescription}, redo={vm.NextRedoDescription}, canUndo={vm.UndoCommand.CanExecute(null)}, canRedo={vm.RedoCommand.CanExecute(null)}");

        // Desfaz de novo e salva o estado revertido em disco.
        vm.UndoCommand.Execute(null);
        Assert.True(vm.HasUnsavedEdits);
        await vm.SaveCommand.ExecuteAsync(null);
        await WaitForAnalysis(vm);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);

        using (var revertedDoc = PdfDocument.Open(scope.Sample1Page))
        {
            Assert.DoesNotContain("MARCA_CONT_UNDO", revertedDoc.GetPage(1).Text);
        }
    });

    [Fact]
    public Task CrashRecovery_PersistsDirtyWorkingRevisionInWal_AndRecoversDraftAfterRestart() => Sta(async () =>
    {
        using var scope = new TempScope();
        var recoveryDir = Path.Combine(scope.Folder, "wal-recovery");
        var dialogs = new StubDialogs(scope.Folder);
        var originalBytes = File.ReadAllBytes(scope.Sample1Page);

        using (var storeBeforeCrash = new PDFStudio.Storage.SessionRecoveryStore(recoveryDir))
        {
            // Usa MainViewModel sem chamar Dispose() (ou remove depois do teste) — aqui testamos
            // que o autosave grava no WAL antes de fechar e permanece recuperável se a limpeza normal não rodar.
            var vm = new MainViewModel(
                new PdfiumDocumentService(),
                dialogs,
                dialogs,
                dialogs,
                new StubExport(),
                new EditableCopyPreparer(new QpdfTool()),
                dialogs: dialogs,
                sessionRecovery: storeBeforeCrash);

            await vm.OpenFileAsync(scope.Sample1Page);
            await WaitForAnalysis(vm);

            var viewer = vm.Viewer!;
            viewer.IsInsertMode = true;
            var z = viewer.Zoom;
            Assert.True(viewer.BeginInsertDrag(0, 40 * z, 90 * z));
            Assert.True(viewer.EndInsertDrag(0, 280 * z, 140 * z), viewer.EditMessage);
            viewer.Pages[0].InlineEdit!.Text = "RASCUNHO WAL CRASH";
            viewer.CommitInsertText();
            Assert.True(viewer.Insertion.CanApplyNow, viewer.Insertion.Message);
            viewer.Insertion.ApplyCommand.Execute(null);

            await WaitUntil(() => storeBeforeCrash.FindRecoverableSessions(_ => false).Count == 1, timeoutMs: 8000);
            Assert.Equal(originalBytes, File.ReadAllBytes(scope.Sample1Page));
        }

        using var storeAfterRestart = new PDFStudio.Storage.SessionRecoveryStore(recoveryDir);
        var recovered = Assert.Single(storeAfterRestart.FindRecoverableSessions(_ => false));
        using var recoveredVm = new MainViewModel(
            new PdfiumDocumentService(),
            dialogs,
            dialogs,
            dialogs,
            new StubExport(),
            new EditableCopyPreparer(new QpdfTool()),
            dialogs: dialogs,
            sessionRecovery: storeAfterRestart);

        Assert.True(await recoveredVm.OpenRecoveredSessionAsync(recovered));
        using (var draftDoc = PdfDocument.Open(recoveredVm.Viewer!.SourcePath))
        {
            Assert.Contains("RASCUNHO WAL CRASH", draftDoc.GetPage(1).Text);
        }

        Assert.Empty(storeAfterRestart.FindRecoverableSessions(_ => false));
    });

    private static async Task WaitForAnalysis(MainViewModel vm)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((vm.IsClassifying || vm.IsIndexing) && DateTime.UtcNow < until)
        {
            await Task.Delay(25);
        }

        Assert.NotNull(vm.Viewer);
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < until)
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            await Task.Delay(25);
        }

        Assert.True(condition(), "Tempo esgotado aguardando atualização da sessão/renderização.");
    }

    private static bool BitmapsIdentical(BitmapSource a, BitmapSource b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight)
        {
            return false;
        }

        var stride = a.PixelWidth * 4;
        var bufA = new byte[stride * a.PixelHeight];
        var bufB = new byte[stride * b.PixelHeight];
        a.CopyPixels(bufA, stride, 0);
        b.CopyPixels(bufB, stride, 0);
        return bufA.AsSpan().SequenceEqual(bufB);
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
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"pdfstudio-f1-{Guid.NewGuid():N}");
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

    private sealed class StubDialogs(string folder) : IFileDialogService, IImageFileDialogs, IPasswordPrompt, IUserDialogs
    {
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => Path.Combine(folder, "out.pdf");
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath) => Path.Combine(folder, $"out.{format}");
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
