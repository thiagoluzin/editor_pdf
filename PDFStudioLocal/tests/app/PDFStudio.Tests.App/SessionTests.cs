using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using SkiaSharp;
using PDFStudio.App.Services;
using PDFStudio.Analysis;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Office;
using PDFStudio.Layout;
using PDFStudio.Rendering;
using PDFStudio.ScannedEdit;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SaveCommitsActiveTextWithoutLosingFocus(bool saveAs) => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        await OpenLocalRegressionFile(f);
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        foreach (var text in page.TextObjects.Where(t => t.CurrentText.Trim().Length > 10))
        {
            var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
            if (viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y)) is not null) break;
        }
        Assert.True(viewer.IsEditingObject);
        viewer.Pages[0].InlineEdit!.Text = "TESTE SALVO";
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.True(f.Vm.SaveCommand.CanExecute(null));
        f.Dialogs.Destination = Path.Combine(f.Folder, "saved.pdf");
        await (saveAs ? f.Vm.SaveAsCommand : f.Vm.SaveCommand).ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var result = PdfDocument.Open(saveAs ? f.Dialogs.Destination : f.Vm.Viewer!.FilePath);
        Assert.Contains("TESTE SALVO", result.GetPage(1).Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SaveIncludesInsertionFromClickOrDrag(bool click) => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        await OpenLocalRegressionFile(f);
        var viewer = f.Vm.Viewer!;
        viewer.IsInsertMode = true;
        var z = viewer.Zoom;
        Assert.True(viewer.BeginInsertDrag(0, 30 * z, 70 * z));
        Assert.True(viewer.EndInsertDrag(0, (click ? 30 : 270) * z, (click ? 70 : 104) * z), viewer.EditMessage);
        viewer.Pages[0].InlineEdit!.Text = "INSERCAO SALVA";
        Assert.True(f.Vm.SaveCommand.CanExecute(null));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var result = PdfDocument.Open(f.Vm.Viewer!.FilePath);
        Assert.Contains("INSERCAO SALVA", result.GetPage(1).Text);
    });

    [Fact]
    public Task InvalidInsertionPreventsSaveAndRetainsDraft() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        var original = File.ReadAllBytes(f.Source);
        var viewer = f.Vm.Viewer!; viewer.IsInsertMode = true;
        Assert.True(viewer.BeginInsertDrag(0, 30, 70));
        Assert.True(viewer.EndInsertDrag(0, 65, 95));
        viewer.Pages[0].InlineEdit!.Text = new string('W', 200);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(new string('W', 200), viewer.Insertion.Text);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.False(await f.Vm.ConfirmPendingEditsAsync());
        Assert.Same(viewer, f.Vm.Viewer);
    });

    private static async Task OpenLocalRegressionFile(Fixture f)
    {
        var source = Environment.GetEnvironmentVariable("PDFSTUDIO_REGRESSION_PDF");
        if (string.IsNullOrEmpty(source)) return;
        var target = Path.Combine(f.Folder, "real-input.pdf");
        File.Copy(source, target);
        await f.Vm.OpenFileAsync(target);
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((f.Vm.IsClassifying || f.Vm.IsIndexing) && DateTime.UtcNow < until) await Task.Delay(25);
        Assert.False(f.Vm.IsClassifying);
    }
    [Fact]
    public Task ThumbnailContextMenuInvokesThePageManager() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        var panel = new ThumbnailsPanel { DataContext = f.Vm.Thumbnails };
        var host = new Window { Content = panel, Width = 170, Height = 600,
            Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show(); host.UpdateLayout();
            var list = (ListBox)panel.FindName("ThumbList");
            var container = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
            var menu = container.ContextMenu;
            Assert.NotNull(menu);
            menu.PlacementTarget = container;
            menu.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var rotate = Assert.IsType<MenuItem>(menu.Items[0]);
            Assert.NotNull(rotate.Command);
            rotate.Command.Execute(null);
            Assert.True(f.Vm.SaveCommand.CanExecute(null));
            Assert.Equal(90, f.Vm.Thumbnails!.Items[0].Rotation);
            menu.IsOpen = false;
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task ReorderedThumbnailNavigatesToItsSourceAndBlankStaysBlank() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        Assert.Equal(3, thumbs.Items.Select(item => item.Id).Distinct().Count());
        thumbs.MoveSelectionTo(2);
        Assert.Equal(0, thumbs.Items[2].PageIndex);
        thumbs.SelectedIndex = 1;
        Assert.Equal(3, f.Vm.Viewer!.CurrentPage);
        thumbs.SelectedIndex = 2;
        Assert.Equal(1, f.Vm.Viewer.CurrentPage);
        thumbs.InsertBlankCommand.Execute(null);
        var blank = Assert.Single(thumbs.Items, item => item.PageIndex < 0);
        Assert.Null(blank.Image);
        f.Vm.UndoCommand.Execute(null);
        Assert.DoesNotContain(thumbs.Items, item => item.PageIndex < 0);
    });

    [Fact]
    public Task PageEditsEnableSaveAndUndoRefreshesThumbnails() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var vm = f.Vm;
        vm.Thumbnails!.DuplicateCommand.Execute(null);
        Assert.Equal(4, vm.Thumbnails.Items.Count);
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.UndoCommand.CanExecute(null));
        vm.UndoCommand.Execute(null);
        Assert.Equal(3, vm.Thumbnails.Items.Count);
        Assert.False(vm.HasUnsavedEdits);
        vm.RedoCommand.Execute(null);
        Assert.Equal(4, vm.Thumbnails.Items.Count);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits);
        using var result = PdfDocument.Open(f.Source);
        Assert.Equal(4, result.NumberOfPages);
    });

    [Fact]
    public Task FailedSaveKeepsViewerAndUndoHistory() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        var viewer = f.Vm.Viewer; var stack = f.Vm.Stack;
        f.Dialogs.Destination = Path.Combine(f.Folder, "missing", "file.pdf");
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        Assert.Same(viewer, f.Vm.Viewer); Assert.Same(stack, f.Vm.Stack);
        Assert.True(f.Vm.HasUnsavedEdits); Assert.True(f.Vm.UndoCommand.CanExecute(null));
        f.Vm.UndoCommand.Execute(null); Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task FailedOpenPreservesDocumentAndStack() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        var viewer = f.Vm.Viewer; var stack = f.Vm.Stack;
        f.Dialogs.Answer = MessageBoxResult.No;
        await f.Vm.OpenFileAsync(Path.Combine(f.Folder, "nonexistent.pdf"));
        Assert.Same(viewer, f.Vm.Viewer); Assert.Same(stack, f.Vm.Stack);
        Assert.True(f.Vm.HasUnsavedEdits);
        f.Vm.UndoCommand.Execute(null); Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task CancelPendingEditsPreventsOpenAndCloseApproval() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        var viewer = f.Vm.Viewer; f.Dialogs.Answer = MessageBoxResult.Cancel;
        Assert.False(await f.Vm.ConfirmPendingEditsAsync());
        await f.Vm.OpenFileAsync(f.Other);
        Assert.Same(viewer, f.Vm.Viewer); Assert.True(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task SuccessfulOpenClearsOcrStore() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        var layer = new SearchablePageText(0, [new(30, 30, 100, 12, "OLD_DOCUMENT")]);
        f.Vm.ArmazemS20c.Registrar(new OcrPage { PageIndex = 0, BitmapWidth = 600, BitmapHeight = 800 },
            new ScannedPagePlan(PageKind.Scanned, false, "test", []), layer, 300, 400, 1);
        f.Vm.Viewer!.SetPendingScannedLayer(layer); f.Dialogs.Answer = MessageBoxResult.No;
        await f.Vm.OpenFileAsync(f.Other);
        Assert.Empty(f.Vm.ArmazemS20c.Paginas); Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(f.Other, f.Vm.Viewer!.FilePath);
    });

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task OcrOnlySaveAsUsesCurrentDocument(bool existing) => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        var output = Path.Combine(f.Folder, "saved.pdf");
        if (existing) File.Copy(f.Other, output);
        f.Dialogs.Destination = output;
        f.Vm.Viewer!.SetPendingScannedLayer(new SearchablePageText(0, [new(30, 30, 100, 12, "CURRENT_DOCUMENT")]));
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        using var result = PdfDocument.Open(output);
        Assert.Equal(3, result.NumberOfPages); Assert.Contains("CURRENT_DOCUMENT", result.GetPage(1).Text);
        Assert.False(f.Vm.HasUnsavedEdits); Assert.Equal(output, f.Vm.Viewer!.FilePath);
    });

    [Fact]
    public Task ExportStopsWhenRequestedSaveFails() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null); f.Dialogs.Answer = MessageBoxResult.Yes;
        using var locked = new FileStream(f.Source, FileMode.Open, FileAccess.Read, FileShare.Read);
        await f.Vm.ExportWordCommand.ExecuteAsync(null);
        Assert.Equal(0, f.Dialogs.Exports); Assert.True(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task CompressionRespectsCancelWithPendingChanges() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        var opened = false; f.Vm.OpenCompressionRequested += (_, _) => opened = true;
        f.Dialogs.Answer = MessageBoxResult.Cancel;
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)f.Vm.CompressCommand).ExecuteAsync(null);
        Assert.False(opened); Assert.True(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task SaveAsCopiesUneditedDocument() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        f.Dialogs.Destination = Path.Combine(f.Folder, "copy.pdf");
        Assert.True(f.Vm.SaveAsCommand.CanExecute(null));
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        Assert.Equal(File.ReadAllBytes(f.Source), File.ReadAllBytes(f.Dialogs.Destination));
    });

    private static readonly Lazy<Dispatcher> TestDispatcher = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                _ = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown,
                    Resources = new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/PDFStudio.UI;component/Themes/Generic.xaml")
                    }
                };
                ready.SetResult(dispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    internal static async Task Sta(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = TestDispatcher.Value.BeginInvoke(new Action(async () =>
        {
            try { await action(); done.TrySetResult(); }
            catch (Exception ex) { done.TrySetException(ex); }
        }));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(90));
    }

    [Theory]
    [InlineData(false, "rotate")] [InlineData(true, "rotate")]
    [InlineData(false, "duplicate")] [InlineData(true, "duplicate")]
    [InlineData(false, "delete")] [InlineData(true, "delete")]
    [InlineData(false, "text")] [InlineData(true, "text")]
    public Task PublishedSaveRetriesOnlyReopening(bool saveAs, string operation) => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        if (operation == "rotate") f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        if (operation == "duplicate") f.Vm.Thumbnails!.DuplicateCommand.Execute(null);
        if (operation == "delete") f.Vm.Thumbnails!.DeleteCommand.Execute(null);
        if (operation == "text")
        {
            var viewer = f.Vm.Viewer!; viewer.IsEditMode = true;
            var page = viewer.ObjectProvider!.GetPageModel(0)!;
            foreach (var text in page.TextObjects.Where(t => t.CurrentText.Trim().Length > 10))
            {
                var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
                if (viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y)) is not null) break;
            }
            Assert.True(viewer.IsEditingObject);
            viewer.Pages[0].InlineEdit!.Text = "TEXTO ALTERADO";
        }
        f.Dialogs.Destination = Path.Combine(f.Folder, "saved.pdf");
        f.Service.FailSnapshots = true;
        await (saveAs ? f.Vm.SaveAsCommand : f.Vm.SaveCommand).ExecuteAsync(null);
        Assert.Equal(MainViewModel.SaveOutcome.PublishedReopenPending, f.Vm.LastSaveOutcome);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.False(f.Vm.CanInteract);
        Assert.False(f.Vm.UndoCommand.CanExecute(null));
        var destination = saveAs ? f.Dialogs.Destination : f.Source;
        var published = File.ReadAllBytes(destination);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(published, File.ReadAllBytes(destination));
        Assert.False(await f.Vm.ConfirmPendingEditsAsync());
        await f.Vm.ExportWordCommand.ExecuteAsync(null);
        Assert.Equal(0, f.Dialogs.Exports);
        f.Service.FailSnapshots = false;
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(MainViewModel.SaveOutcome.PublishedAndReopened, f.Vm.LastSaveOutcome);
        Assert.True(f.Vm.CanInteract);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(published, File.ReadAllBytes(destination));
        Assert.Equal(destination, f.Vm.Viewer!.FilePath);
        using var result = PdfDocument.Open(destination);
        Assert.Equal(operation == "duplicate" ? 4 : operation == "delete" ? 2 : 3, result.NumberOfPages);
        if (operation == "text") Assert.Contains("TEXTO ALTERADO", result.GetPage(1).Text);
        if (operation == "rotate") Assert.Equal(90, result.GetPage(1).Rotation.Value);
        var evidence = Environment.GetEnvironmentVariable("PDFSTUDIO_EVIDENCE_DIR");
        if (!string.IsNullOrEmpty(evidence)) File.Copy(destination, Path.Combine(evidence, $"recovery-{saveAs}-{operation}.pdf"), true);
    });

    [Fact]
    public Task ExternalChangeSaveConflictKeepsWorkAndCopyUsesVisibleDocument() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        f.Vm.Thumbnails!.DuplicateCommand.Execute(null);
        File.Copy(f.Other, f.Source, true);
        var external = File.ReadAllBytes(f.Source);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(external, File.ReadAllBytes(f.Source));
        f.Dialogs.Destination = Path.Combine(f.Folder, "copy.pdf");
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        using var copy = PdfDocument.Open(f.Dialogs.Destination);
        Assert.Equal(4, copy.NumberOfPages);
    });

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task RetryingPublishedSaveNeverWritesAnotherRevision(bool saveAs) => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        var original = File.ReadAllBytes(f.Source);
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        f.Dialogs.Destination = Path.Combine(f.Folder, "saved.pdf");
        f.Service.FailSnapshots = true;
        await (saveAs ? f.Vm.SaveAsCommand : f.Vm.SaveCommand).ExecuteAsync(null);
        var destination = saveAs ? f.Dialogs.Destination : f.Source;
        var published = File.ReadAllBytes(destination);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(published, File.ReadAllBytes(destination));
        if (saveAs) Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    private sealed class Fixture : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("pdfstudio-session-").FullName;
        public string Source => Path.Combine(Folder, "source.pdf");
        public string Other => Path.Combine(Folder, "other.pdf");
        public Dialogs Dialogs { get; } = new();
        public MainViewModel Vm { get; }
        public FailingSnapshotService Service { get; } = new();
        public Fixture()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
            if (root is null) throw new InvalidOperationException("Repository root not found");
            File.Copy(Path.Combine(root.FullName, "tests/corpus/pdf/sample-02-texto-3paginas.pdf"), Source);
            File.Copy(Path.Combine(root.FullName, "tests/corpus/pdf/sample-01-texto-1pagina.pdf"), Other);
            Vm = new MainViewModel(Service, Dialogs, Dialogs, Dialogs, Dialogs,
                new EditableCopyPreparer(new QpdfTool()), dialogs: Dialogs);
        }
        public async Task Open()
        {
            await Vm.OpenFileAsync(Source);
            var until = DateTime.UtcNow.AddSeconds(20);
            while ((Vm.IsClassifying || Vm.IsIndexing) && DateTime.UtcNow < until) await Task.Delay(25);
            Assert.NotNull(Vm.Viewer); Assert.False(Vm.IsClassifying); Assert.False(Vm.IsIndexing);
        }
        public void Dispose() => Vm.Dispose();
    }

    private sealed class FailingSnapshotService : IPdfDocumentService
    {
        private readonly PdfiumDocumentService _real = new();
        public bool FailSnapshots { get; set; }
        public IPdfDocument Open(string path, string? password = null) => _real.Open(path, password);
        public IPdfDocument OpenSnapshot(string path, string? password = null)
        {
            if (FailSnapshots) throw new IOException("injected reopen failure after publication");
            return _real.OpenSnapshot(path, password);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task RealPanelsKeepPaletteBindingsUndoAndSavedColor(bool insertion) => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        var viewer = f.Vm.Viewer!;
        TextObject? target = null;
        if (insertion)
        {
            viewer.IsInsertMode = true;
            Assert.True(viewer.BeginInsertDrag(0, 30 * viewer.Zoom, 70 * viewer.Zoom));
            Assert.True(viewer.EndInsertDrag(0, 270 * viewer.Zoom, 104 * viewer.Zoom));
            viewer.Pages[0].InlineEdit!.Text = "PALETA COR SALVA";
        }
        else
        {
            viewer.IsEditMode = true;
            viewer.SelectAdjacentObject(1);
            target = Assert.IsType<TextObject>(viewer.SelectedObject);
        }
        var oldText = target?.CurrentText;
        var oldBounds = target?.BoundingBox;
        var panel = insertion ? (FrameworkElement)new InsertTextPanel { DataContext = viewer.Insertion }
            : new ObjectInspectorPanel { DataContext = viewer };
        var host = new Window { Content = panel, Width = 350, Height = 900,
            Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show(); host.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var palette = Assert.Single(Descendants<TextColorPalette>(panel));
            Assert.All(Descendants<System.Windows.Shapes.Rectangle>(palette), r =>
            {
                Assert.True(r.ActualWidth >= 16);
                Assert.True(r.ActualHeight >= 16);
            });
            host.Activate();
            var focusButton = Descendants<Button>(palette).First();
            Assert.True(focusButton.IsTabStop);
            Assert.True(focusButton.Focus());
            Assert.True(focusButton.IsKeyboardFocused);
            Assert.True(focusButton.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
            foreach (var color in new[] { new ModelColor(255, 255, 0, 0), new ModelColor(255, 0, 0, 255), new ModelColor(255, 255, 0, 0) })
            {
                var button = Assert.Single(Descendants<Button>(palette), b => b.DataContext is TextColorSwatch swatch && swatch.Color == color);
                Assert.True(button.Focusable);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                var peer = new ButtonAutomationPeer(button);
                Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke)).Invoke();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(color, insertion ? viewer.Insertion.SelectedColor : viewer.TextStyle.SelectedColor);
            }
            if (insertion) { viewer.Insertion.Red = 17; viewer.Insertion.Green = 34; viewer.Insertion.Blue = 51; }
            else { viewer.TextStyle.Red = 17; viewer.TextStyle.Green = 34; viewer.TextStyle.Blue = 51; }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(new ModelColor(255, 17, 34, 51), palette.SelectedColor);
            var evidence = Environment.GetEnvironmentVariable("PDFSTUDIO_EVIDENCE_DIR");
            if (!string.IsNullOrEmpty(evidence))
            {
                var capture = new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth), (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                capture.Render(panel);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(capture));
                using var stream = File.Create(Path.Combine(evidence, $"palette-panel-{insertion}.png"));
                encoder.Save(stream);
            }
            if (!insertion)
            {
                Assert.True(viewer.TextStyle.ApplyCommand.CanExecute(null), viewer.TextStyle.Message);
                viewer.TextStyle.ApplyCommand.Execute(null);
                Assert.Equal(new ModelColor(255, 17, 34, 51), target!.CurrentFillColor);
                f.Vm.UndoCommand.Execute(null);
                Assert.Null(target.CurrentFillColor);
                f.Vm.RedoCommand.Execute(null);
                Assert.Equal(new ModelColor(255, 17, 34, 51), target.CurrentFillColor);
            }
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var model = new PdfAnalyzer().Analyze(f.Source);
            var saved = Assert.Single(model.Pages[0].TextObjects, t => t.OriginalText == (insertion ? "PALETA COR SALVA" : oldText));
            Assert.Equal(new ModelColor(255, 17, 34, 51), saved.FillColor);
            if (oldBounds is { } bounds) Assert.Equal(bounds, saved.BoundingBox);
            using var doc = new PdfiumDocumentService().Open(f.Source);
            using var bitmap = doc.RenderPage(0, 2);
            Assert.True(bitmap.Pixels.Count(p => Math.Abs(p.Red - 17) < 4 && Math.Abs(p.Green - 34) < 4 && Math.Abs(p.Blue - 51) < 4) > 10);
            if (!string.IsNullOrEmpty(evidence))
            {
                File.Copy(f.Source, Path.Combine(evidence, $"palette-saved-{insertion}.pdf"), true);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(evidence, $"palette-render-{insertion}.png"), data.ToArray());
            }
        }
        finally { host.Close(); }
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private sealed class Dialogs : IFileDialogService, IImageFileDialogs, IPasswordPrompt, IUserDialogs, IOfficeExportPipeline
    {
        public MessageBoxResult Answer { get; set; } = MessageBoxResult.Cancel;
        public string? Destination { get; set; }
        public int Exports { get; private set; }
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => Destination;
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath) => "unused.docx";
        public string? OpenImage() => null;
        public string? SaveImageAs(string suggestedFileName) => null;
        public string? PedirSenha(string arquivo, string? motivo) => null;
        public MessageBoxResult Show(string text, string caption, MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
            => buttons == MessageBoxButton.OK ? MessageBoxResult.OK : Answer;
        public OfficeExportResult Export(string pdfPath, OfficeExportFormat format, string outputPath,
            ExportMode? mode = null, CancellationToken cancellationToken = default)
        {
            Exports++; return new(format, true, outputPath, null, null, [], 0, 0, 0, 0);
        }
    }
}
