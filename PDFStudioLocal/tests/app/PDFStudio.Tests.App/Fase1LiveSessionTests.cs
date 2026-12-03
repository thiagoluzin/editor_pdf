using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.Storage;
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
    public Task MovingATabFlushesBothWindowsPendingRecoveryCopiesBeforeTransfer() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var store = new SessionRecoveryStore(Path.Combine(scope.Folder, "recovery"));
        MainViewModel Editor() => new(new PdfiumDocumentService(), dialogs, dialogs, dialogs, new StubExport(),
            new EditableCopyPreparer(new QpdfTool()), dialogs: dialogs, sessionRecovery: store);
        await using var source = Editor();
        await using var destination = Editor();
        var other = Path.Combine(scope.Folder, "outro.pdf");
        File.Copy(scope.Sample1Page, other);
        var original = File.ReadAllBytes(other);
        await source.OpenFileAsync(scope.Sample1Page);
        await destination.OpenFileAsync(other);
        await WaitForAnalysis(source);
        await WaitForAnalysis(destination);
        source.NewBookmarkTitle = "Aba movida";
        source.AddBookmarkCommand.Execute(null);
        destination.NewBookmarkTitle = "Aba de destino";
        destination.AddBookmarkCommand.Execute(null);
        Assert.True(await source.MoveTabToWindowAsync(source.ActiveTab!, destination));
        var entries = store.FindRecoverableSessions(_ => false).ToDictionary(e => e.OriginalPath);
        Assert.Equal(2, entries.Count);
        foreach (var (path, title) in new[] { (scope.Sample1Page, "Aba movida"), (other, "Aba de destino") })
        {
            Assert.Contains(PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(entries[path].SnapshotPdfPath),
                bookmark => bookmark.Title == title);
            Assert.Equal(original, File.ReadAllBytes(path));
        }
    });

    [Fact]
    public Task DocumentRecoveryIntervalCapturesContinuousEditsAndTheLastIdleRevision() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        var history = new DocumentHistory(Path.Combine(scope.Folder, "preferences.json"));
        Assert.True(history.SetDocumentPreferences(0, 1));
        using var store = new SessionRecoveryStore(Path.Combine(scope.Folder, "recovery"));
        await using var vm = new MainViewModel(new PdfiumDocumentService(), dialogs, dialogs, dialogs, new StubExport(),
            new EditableCopyPreparer(new QpdfTool()), dialogs: dialogs, sessionRecovery: store, history: history);
        var original = File.ReadAllBytes(scope.Sample1Page);
        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        int edits = 0;
        string? snapshot = null;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var editing = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(35) };
        editing.Tick += (_, _) =>
        {
            vm.NewBookmarkTitle = $"Marca {++edits}";
            vm.AddBookmarkCommand.Execute(null);
            snapshot = store.FindRecoverableSessions(_ => false).SingleOrDefault()?.SnapshotPdfPath;
            if (snapshot != null || elapsed.Elapsed > TimeSpan.FromSeconds(6)) frame.Continue = false;
        };
        editing.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { editing.Stop(); }
        Assert.NotNull(snapshot);
        Assert.Contains(PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(snapshot), b => b.Title == "Marca 1");
        var lastTitle = $"Marca {edits}";
        await WaitUntil(() =>
        {
            var entry = store.FindRecoverableSessions(_ => false).SingleOrDefault();
            if (entry == null) return false;
            return PDFStudio.Core.Outlines.PdfOutlineEngine.ReadBookmarks(entry.SnapshotPdfPath).Any(b => b.Title == lastTitle);
        });
        Assert.Empty(history.Read().Recent);
        Assert.Equal(original, File.ReadAllBytes(scope.Sample1Page));
    });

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
            await using var vm = new MainViewModel(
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

            await WaitUntil(() => storeBeforeCrash.FindRecoverableSessions(_ => false) is [{ PendingTextJson: null }], timeoutMs: 8000);
            Assert.Equal(originalBytes, File.ReadAllBytes(scope.Sample1Page));
            // Simula a interrupção do WAL antes do encerramento normal do editor.
            storeBeforeCrash.Dispose();
        }

        using var storeAfterRestart = new PDFStudio.Storage.SessionRecoveryStore(recoveryDir);
        var recovered = Assert.Single(storeAfterRestart.FindRecoverableSessions(_ => false));
        await using var recoveredVm = new MainViewModel(
            new PdfiumDocumentService(),
            dialogs,
            dialogs,
            dialogs,
            new StubExport(),
            new EditableCopyPreparer(new QpdfTool()),
            dialogs: dialogs,
            sessionRecovery: storeAfterRestart);

        storeAfterRestart.UpsertAutosave("outro-rascunho", scope.Sample1Page, scope.Sample1Page, scope.Sample1Page);
        var entries = storeAfterRestart.FindRecoverableSessions(_ => false);
        var picker = new SessionRecoveryWindow(entries);
        picker.Loaded += (_, _) => picker.Dispatcher.BeginInvoke(() => picker.Close());
        Assert.NotEqual(true, picker.ShowDialog());
        Assert.Empty(picker.SelectedDrafts);
        Assert.Equal(2, storeAfterRestart.FindRecoverableSessions(_ => false).Count);

        await recoveredVm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(recoveredVm);
        var firstTab = recoveredVm.ActiveTab;
        var firstViewer = recoveredVm.Viewer!;
        firstViewer.IsInsertMode = true;
        Assert.True(firstViewer.BeginInsertDrag(0, 40 * firstViewer.Zoom, 90 * firstViewer.Zoom));
        Assert.True(firstViewer.EndInsertDrag(0, 280 * firstViewer.Zoom, 140 * firstViewer.Zoom));
        firstViewer.TextDraft!.Text = "DIGITANDO NA PRIMEIRA ABA";
        Assert.True(await recoveredVm.OpenRecoveredSessionAsync(recovered));
        Assert.Equal(2, recoveredVm.Tabs.Count);
        Assert.Equal("DIGITANDO NA PRIMEIRA ABA", firstTab!.Viewer!.TextDraft!.Text);
        Assert.False(File.Exists(recovered.SnapshotPdfPath));
        var durablePath = recoveredVm.Viewer!.FilePath;
        Assert.True(File.Exists(durablePath));
        using (var draftDoc = PdfDocument.Open(recoveredVm.Viewer!.SourcePath))
        {
            Assert.Contains("RASCUNHO WAL CRASH", draftDoc.GetPage(1).Text);
        }

        var second = Assert.Single(storeAfterRestart.FindRecoverableSessions(_ => false), e => e.SessionId == "outro-rascunho");
        var select = new SessionRecoveryWindow([second]);
        select.Loaded += (_, _) => select.Dispatcher.BeginInvoke(() =>
            ((Button)select.FindName("Recover")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        Assert.True(select.ShowDialog());
        Assert.True(await recoveredVm.OpenRecoveredSessionAsync(Assert.Single(select.SelectedDrafts)));
        Assert.Equal(3, recoveredVm.Tabs.Count);
        Assert.NotEqual(durablePath, recoveredVm.Viewer!.FilePath);
        await WaitForAnalysis(recoveredVm);
        var secondViewer = recoveredVm.Viewer!;
        secondViewer.IsInsertMode = true;
        Assert.True(secondViewer.BeginInsertDrag(0, 40 * secondViewer.Zoom, 90 * secondViewer.Zoom));
        Assert.True(secondViewer.EndInsertDrag(0, 280 * secondViewer.Zoom, 140 * secondViewer.Zoom));
        secondViewer.TextDraft!.Text = "SALVO NA COPIA";
        await recoveredVm.SaveCommand.ExecuteAsync(null);
        using var saved = PdfDocument.Open(recoveredVm.Viewer!.FilePath);
        Assert.Contains("SALVO NA COPIA", saved.GetPage(1).Text);
        using var firstRecovered = PdfDocument.Open(durablePath);
        Assert.Contains("RASCUNHO WAL CRASH", firstRecovered.GetPage(1).Text);
        Assert.Equal(originalBytes, File.ReadAllBytes(scope.Sample1Page));
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task RestoresTypingBeforeApplyAtItsOriginalPosition(bool insert, bool archive) => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        var source = scope.Sample1Page;
        if (archive)
        {
            source = Path.Combine(scope.Folder, "Arquivo para revisão.pdf");
            PDFStudio.Core.Pdf.PdfXmpPacket.Write(scope.Sample1Page, source,
                """<rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:a="http://www.aiim.org/pdfa/ns/id/" a:part="2" a:conformance="B"/></rdf:RDF>""", default);
        }
        var before = File.ReadAllBytes(source);
        using var store = new SessionRecoveryStore(Path.Combine(scope.Folder, "rascunhos"));
        MainViewModel OpenEditor() => new(new PdfiumDocumentService(), dialogs, dialogs, dialogs, new StubExport(),
            new EditableCopyPreparer(new QpdfTool()), dialogs: dialogs, sessionRecovery: store);
        await using var first = OpenEditor();
        await first.OpenFileAsync(source);
        if (archive)
        {
            Assert.True(first.IsArchiveReadOnly);
            await first.EnableArchiveEditingAsync();
        }
        await WaitForAnalysis(first);
        var viewer = first.Viewer!;
        if (insert)
        {
            viewer.IsInsertMode = true;
            Assert.True(viewer.BeginInsertDrag(0, 42 * viewer.Zoom, 90 * viewer.Zoom));
            Assert.True(viewer.EndInsertDrag(0, 260 * viewer.Zoom, 130 * viewer.Zoom));
            viewer.Insertion.SizePt = 17;
        }
        else
        {
            viewer.IsEditMode = true;
            var obj = viewer.ObjectProvider!.GetPageModel(0)!.TextObjects.First(t => t.IsNativelyEditable);
            var area = viewer.Pages[0].ObjectOverlays.First(o => o.ObjectId == obj.Id);
            Assert.NotNull(viewer.BeginInlineEdit(0, (area.Points[0].X + area.Points[2].X) / 2,
                (area.Points[0].Y + area.Points[2].Y) / 2));
        }
        var originalDraft = viewer.TextDraft!;
        var startingZoom = viewer.Zoom;
        originalDraft.Text = "SOL";
        var firstBackup = Assert.Single(store.FindRecoverableSessions(_ => false));
        Assert.NotNull(firstBackup.PendingTextJson);
        var time = File.GetLastWriteTimeUtc(firstBackup.SnapshotPdfPath);
        viewer.SetZoom(startingZoom * 1.75);
        originalDraft.Text = "LUA";
        var latest = Assert.Single(store.FindRecoverableSessions(_ => false));
        Assert.Equal(time, File.GetLastWriteTimeUtc(latest.SnapshotPdfPath));
        await using var restored = OpenEditor();
        Assert.True(await restored.OpenRecoveredSessionAsync(latest));
        var restoredViewer = restored.Viewer!;
        var draft = Assert.IsType<InlineTextEdit>(restoredViewer.TextDraft);
        Assert.Equal("LUA", draft.Text);
        Assert.Equal(insert, restoredViewer.IsInsertingText);
        Assert.Equal(originalDraft.X / startingZoom, draft.X / restoredViewer.Zoom, 3);
        Assert.Equal(originalDraft.Y / startingZoom, draft.Y / restoredViewer.Zoom, 3);
        if (insert)
        {
            Assert.Equal(17, restoredViewer.Insertion.SizePt);
            Assert.Equal(218, draft.Width / restoredViewer.Zoom, 3);
            Assert.Equal(40, draft.Height / restoredViewer.Zoom, 3);
        }
        else Assert.Equal(originalDraft.FontFamily, draft.FontFamily);
        Assert.False(File.Exists(latest.SnapshotPdfPath));
        Assert.True(restored.HasUnsavedEdits);
        await restored.SaveCommand.ExecuteAsync(null);
        using var doc = PdfDocument.Open(restored.Viewer!.FilePath);
        Assert.Contains("LUA", doc.GetPage(1).Text);
        await first.SaveAsCommand.ExecuteAsync(null);
        Assert.False(first.HasUnsavedEdits, first.StatusText);
        Assert.NotEqual(restored.Viewer.FilePath, first.Viewer!.FilePath);
        using var expected = new PdfiumDocumentService().Open(first.Viewer!.FilePath);
        using var actual = new PdfiumDocumentService().Open(restored.Viewer.FilePath);
        using var expectedPage = expected.RenderPage(0, 1.5);
        using var actualPage = actual.RenderPage(0, 1.5);
        Assert.True(expectedPage.Pixels.AsSpan().SequenceEqual(actualPage.Pixels),
            "A página recuperada deve reproduzir a posição, a fonte e o tamanho da edição salva diretamente.");
        Assert.Equal(before, File.ReadAllBytes(source));
    });

    [Fact]
    public Task SwitchingTabsImmediatelyKeepsTheBookmarkAndSearchableLayerInRecovery() => Sta(async () =>
    {
        using var scope = new TempScope();
        using var store = new SessionRecoveryStore(Path.Combine(scope.Folder, "journal"));
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = new MainViewModel(new PdfiumDocumentService(), dialogs, dialogs, dialogs, new StubExport(),
            new EditableCopyPreparer(new QpdfTool()), dialogs: dialogs, sessionRecovery: store);
        var before = File.ReadAllBytes(scope.Sample1Page);
        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);
        var first = vm.ActiveTab!;
        first.Viewer!.SetPendingScannedLayer(new(0, [new(30, 30, 120, 14, "CAMADA RECUPERADA")]));
        vm.NewBookmarkTitle = "Revisão marcada";
        vm.AddBookmarkCommand.Execute(null);
        var copy = Path.Combine(scope.Folder, "outro.pdf");
        File.Copy(scope.Sample1Page, copy);
        Assert.True(await vm.OpenInNewTabAsync(copy));
        await WaitUntil(() => store.FindRecoverableSessions(_ => false).Count == 1);
        using var baselineRaster = first.OcrDocument!.RenderPage(0, 1);
        Assert.True(baselineRaster.Width > 10);
        var entry = Assert.Single(store.FindRecoverableSessions(_ => false));
        Assert.True(await vm.OpenRecoveredSessionAsync(entry));
        Assert.Contains(vm.Bookmarks, b => b.Title == "Revisão marcada");
        using var recovered = PdfDocument.Open(vm.Viewer!.FilePath);
        Assert.Contains("CAMADA RECUPERADA", recovered.GetPage(1).Text);
        Assert.Equal(before, File.ReadAllBytes(scope.Sample1Page));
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

    private sealed class StubDialogs(string folder) : IFileDialogService, IImageFileDialogs, IProtectedDocumentEditor, IUserDialogs
    {
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => Path.Combine(folder, "out.pdf");
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath) => Path.Combine(folder, $"out.{format}");
        public string? OpenImage() => null;
        public string? SaveImageAs(string suggestedFileName) => null;
        public bool OpenProtectedDocument(string path) => false;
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
