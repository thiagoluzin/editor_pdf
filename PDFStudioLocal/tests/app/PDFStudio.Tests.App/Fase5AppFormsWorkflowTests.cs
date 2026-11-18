using System.IO;
using System.Windows;
using System.Windows.Threading;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed class Fase5AppFormsWorkflowTests
{
    [Fact]
    public Task CreateFillUndoSaveAndFlattenAcroForms_WorkEndToEndInMainViewModel() => Sta(async () =>
    {
        using var scope = new TempScope();
        var dialogs = new StubDialogs(scope.Folder);
        using var vm = CreateVm(dialogs);

        await vm.OpenFileAsync(scope.Sample1Page);
        await WaitForAnalysis(vm);

        vm.NewFormFieldName = "RazaoSocial";
        vm.AddTextFormFieldCommand.Execute(null);
        vm.AddCheckBoxFormFieldCommand.Execute(null);

        Assert.Equal(2, vm.FormFields.Count);
        Assert.True(vm.HasUnsavedEdits);

        vm.SelectedFormField = vm.FormFields[0];
        vm.FormFieldEditValue = "Acme Ltda";
        vm.UpdateSelectedFormFieldCommand.Execute(null);
        Assert.Equal("Acme Ltda", vm.FormFields[0].Value);

        vm.SelectedFormField = vm.FormFields[1];
        vm.FormFieldEditChecked = true;
        vm.UpdateSelectedFormFieldCommand.Execute(null);
        Assert.True(vm.FormFields[1].IsChecked);

        // Fill & Sign marcações rápidas
        vm.SignerNameText = "Carlos Diretor";
        vm.FillSignSignatureCommand.Execute(null);
        vm.FillSignCheckCommand.Execute(null);
        Assert.Contains(vm.PageAnnotations, a => a.Kind == PdfAnnotationKind.Stamp && a.Text == "CARLOS DIRETOR");

        // Salva no disco e confere persistência dos campos AcroForm
        await vm.SaveCommand.ExecuteAsync(null);
        await WaitForAnalysis(vm);
        Assert.Equal(MainViewModel.SaveOutcome.PublishedAndReopened, vm.LastSaveOutcome);

        var persisted = AcroFormEngine.ReadFields(scope.Sample1Page);
        Assert.Equal(2, persisted.Count);
        Assert.Contains(persisted, f => f.Name == "RazaoSocial" && f.Value == "Acme Ltda");
        Assert.Contains(persisted, f => f.IsChecked);

        // Achata (Flatten) e salva novamente: widgets deixam de existir após Flatten
        Assert.True(vm.FlattenFormsCommand.CanExecute(null));
        vm.FlattenFormsCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        await WaitForAnalysis(vm);

        var postFlatten = AcroFormEngine.ReadFields(scope.Sample1Page);
        Assert.Empty(postFlatten);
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
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"pdfstudio-f5a-{Guid.NewGuid():N}");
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
