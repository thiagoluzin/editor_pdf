using System.IO;
using System.Windows;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Redaction;
using PDFStudio.Core.Signatures;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed class Fase6AppSecurityAndCompareTests
{
    [Fact]
    public Task SecurityWorkflow_RedactsSignPfxVerifiesPdfAAndCompares() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        // 1. Insere texto sensível (CPF) com fonte Arial, redige de forma real e confere remoção + tarja
        var page = vm.Viewer!.ObjectProvider!.GetPageModel(0)!;
        var cpfText = new TextObject
        {
            Id = "p0/cpf-test",
            PageIndex = 0,
            BoundingBox = new ModelBounds(60, 500, 200, 14),
            OriginalText = "Titular CPF 123.456.789-00",
            CurrentText = "Titular CPF 123.456.789-00",
        };
        var originalList = page.TextObjects.Concat([cpfText]).ToList();
        var pageWithCpf = new PageModel
        {
            PageIndex = 0,
            WidthPt = page.WidthPt,
            HeightPt = page.HeightPt,
            Rotation = page.Rotation,
            MediaBox = page.MediaBox,
            CropBox = page.CropBox,
            TextObjects = originalList,
            ImageObjects = page.ImageObjects,
            VectorPaths = page.VectorPaths,
        };
        var docModelWithCpf = new PdfDocumentModel
        {
            FilePath = vm.Viewer.SourcePath,
            Pages = [pageWithCpf],
        };
        vm.Viewer.ObjectProvider = new PdfDocumentObjectProvider(docModelWithCpf);

        vm.SelectedRedactionPreset = RedactionPreset.Cpf;
        vm.RedactSensitiveDataCommand.Execute(null);
        Assert.DoesNotContain("123.456.789-00", cpfText.CurrentText);
        Assert.Contains(pageWithCpf.Annotations, a => a.Kind == PdfAnnotationKind.Redaction);

        vm.UndoCommand.Execute(null);
        Assert.Contains("123.456.789-00", cpfText.CurrentText);
        Assert.DoesNotContain(pageWithCpf.Annotations, a => a.Kind == PdfAnnotationKind.Redaction);

        // 2. Valida e aplica conformidade PDF/A-2b
        await vm.ValidatePdfAComplianceCommand.ExecuteAsync(null);
        Assert.DoesNotContain("validado pelo veraPDF", vm.PdfAStatusText);

        await vm.ConvertToPdfAComplianceCommand.ExecuteAsync(null);
        await WaitForAnalysis(vm);
        Assert.DoesNotContain("validado pelo veraPDF", vm.PdfAStatusText);

        // 3. Assina digitalmente com PFX autoassinado e verifica assinatura
        var pfxPath = Path.Combine(scope.Folder, "assinatura.pfx");
        PdfDigitalSigner.CreateSelfSignedPfx("Cartorio Local", "abc123", pfxPath);
        vm.PfxCertificatePath = pfxPath;
        vm.PfxPassword = "abc123";
        vm.SignatureReason = "Conferido em Cartório";

        await vm.SignWithPfxCommand.ExecuteAsync(null);
        await WaitForAnalysis(vm);

        Assert.Contains("VÁLIDA", vm.SignatureStatusText);
        Assert.True(vm.TemAssinatura);

        // 4. Compara contra cópia original
        await vm.CompareAgainstPathAsync(scope.CleanCopy);
        Assert.NotEqual(File.ReadAllBytes(scope.CleanCopy), File.ReadAllBytes(vm.Viewer!.SourcePath));
        Assert.Contains("Página 1 — Aparência da página alterada", vm.CompareSummaryText);
        Assert.Contains("− Campo · Assinatura_", vm.CompareSummaryText);
    });

    [Fact]
    public Task SaveRedactions_OpensCleanCopyAndKeepsOriginal() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        await using var vm = CreateVm(dialogs);
        var original = File.ReadAllBytes(scope.Sample1Page);
        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);
        vm.SelectedRedactionPreset = RedactionPreset.Custom;
        vm.RedactionSearchText = "uma pagina";
        vm.RedactSensitiveDataCommand.Execute(null);
        Assert.True(vm.HasUnsavedEdits);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(scope.Folder, "out.pdf"), vm.Viewer!.FilePath);
        Assert.Equal(original, File.ReadAllBytes(scope.Sample1Page));
        Assert.DoesNotContain("uma pagina", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(vm.Viewer.FilePath)));
        Assert.False(vm.UndoCommand.CanExecute(null));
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
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"pdfstudio-f6a-{Guid.NewGuid():N}");
        public string Sample1Page { get; }
        public string CleanCopy { get; }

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

            var corpus = Path.Combine(root.FullName, "tests/corpus/pdf/sample-01-texto-1pagina.pdf");
            Sample1Page = Path.Combine(Folder, "s1.pdf");
            CleanCopy = Path.Combine(Folder, "clean.pdf");
            File.Copy(corpus, Sample1Page);
            File.Copy(corpus, CleanCopy);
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
