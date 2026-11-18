using System.IO;
using System.Windows;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.ScannedEdit;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed class Fase3EditingAndScanUxTests
{
    [Fact]
    public Task MergeAndSplitTextBlocks_WorkThroughViewerCommandsAndUndoRedo() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        var viewer = vm.Viewer!;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var stack = viewer.Stack!;

        var line1 = InsertTextCommand.NewBlock(
            0, ModelBounds.FromEdges(60, 620, 260, 640), "Primeira linha", "Arial", 12, ModelColor.Black, sequence: 10);
        var line2 = InsertTextCommand.NewBlock(
            0, ModelBounds.FromEdges(60, 598, 260, 618), "segunda linha", "Arial", 12, ModelColor.Black, sequence: 11);

        var engine = new TextEngine();
        stack.Push(new InsertTextCommand(page, line1, engine));
        stack.Push(new InsertTextCommand(page, line2, engine));

        viewer.IsEditMode = true;
        var geom = TextObjectHitTester.DisplayGeometry(page, viewer.Zoom);
        var center1 = geom.ToPixels(120, 630);
        viewer.SelectObjectAt(0, center1.X, center1.Y);

        Assert.Same(line1, viewer.SelectedObject);
        Assert.True(viewer.MergeSelectedWithNextLineCommand.CanExecute(null));

        viewer.MergeSelectedWithNextLineCommand.Execute(null);
        Assert.Equal("Primeira linha segunda linha", line1.CurrentText);
        Assert.True(line2.IsDeleted);

        vm.UndoCommand.Execute(null);
        Assert.Equal("Primeira linha", line1.CurrentText);
        Assert.False(line2.IsDeleted);

        // Divide um bloco multi-linha inserido e testa Undo.
        var multi = InsertTextCommand.NewBlock(
            0, ModelBounds.FromEdges(60, 420, 280, 500), "Alfa\nBeta", "Arial", 12, ModelColor.Black, sequence: 12);
        stack.Push(new InsertTextCommand(page, multi, engine));

        var centerMulti = geom.ToPixels(120, 460);
        viewer.SelectObjectAt(0, centerMulti.X, centerMulti.Y);
        Assert.Same(multi, viewer.SelectedObject);
        Assert.True(viewer.SplitSelectedBlockLinesCommand.CanExecute(null));

        var beforeSplitCount = page.InsertedTextObjects.Count;
        viewer.SplitSelectedBlockLinesCommand.Execute(null);
        Assert.Equal(beforeSplitCount + 1, page.InsertedTextObjects.Count);
        Assert.Contains(page.InsertedTextObjects, b => b.CurrentText == "Alfa");
        Assert.Contains(page.InsertedTextObjects, b => b.CurrentText == "Beta");

        vm.UndoCommand.Execute(null);
        Assert.Equal(beforeSplitCount, page.InsertedTextObjects.Count);
        Assert.Contains(multi, page.InsertedTextObjects);
    });

    [Fact]
    public Task DirectClickOnScannedPage_SelectsOcrRegionAndFocusesOcrInspectorTab() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        var viewer = vm.Viewer!;
        var pageVm = viewer.Pages[0];

        var ocrObj = new OCRObject
        {
            Id = "p0/ocr1",
            PageIndex = 0,
            Text = "Total R$ 420,00",
            Confidence = 0.97,
            X = 250,
            Y = 700,
            Width = 300,
            Height = 60,
            Baseline = 745,
            Quad = new OcrQuad(
                new OcrPoint(250, 700),
                new OcrPoint(550, 700),
                new OcrPoint(550, 760),
                new OcrPoint(250, 760)),
        };

        var ocrPage = new OcrPage
        {
            PageIndex = 0,
            BitmapWidth = 1000,
            BitmapHeight = 1400,
            Objects = [ocrObj],
        };

        var imageObj = new ImageObject
        {
            Id = "p0/scan0",
            PageIndex = 0,
            IsInline = false,
            ResourceName = "Im0",
            XObjectObjectNumber = 10,
            WidthInSamples = 1000,
            HeightInSamples = 1400,
            BitsPerComponent = 8,
        };

        var classification = new PageClassification { PageIndex = 0, Kind = PageKind.Scanned, Confidence = 0.99 };
        var plan = ScannedEditPlanner.Plan(classification, ocrPage, [imageObj], pageRotation: 0);
        Assert.True(plan.SupportsRegionEditing, plan.Reason);

        var pageModel = viewer.ObjectProvider!.GetPageModel(0)!;
        var layer = SearchableTextLayerBuilder.FromOcr(ocrPage, pageModel.WidthPt, pageModel.HeightPt);
        vm.ArmazemS20c.Registrar(ocrPage, plan, layer, pageModel.WidthPt, pageModel.HeightPt, sharedReferenceCount: 1);

        viewer.IsEditMode = true;

        // Clica no centro normalizado da região OCR (400/1000 = 0.40, 730/1400 = 0.5214) em área livre de texto digital.
        var clickX = 0.40 * pageVm.Width;
        var clickY = (730.0 / 1400.0) * pageVm.Height;
        viewer.SelectObjectAt(0, clickX, clickY);

        Assert.True(vm.IsPainelRegioesVisivel);
        Assert.True(vm.IsRightInspectorVisible);
        Assert.Equal(3, vm.ActiveInspectorTabIndex);
        Assert.Equal("Total R$ 420,00", vm.PainelRegioes.NovoTexto);
        var selectedRow = Assert.Single(vm.PainelRegioes.Rows, r => r.IsSelected);
        Assert.Equal("p0/ocr1", selectedRow.Region.Text.Id);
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
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"pdfstudio-f3-{Guid.NewGuid():N}");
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
