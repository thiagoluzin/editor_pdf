using System.IO.Compression;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Compression;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Layout;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.UI.Compression;
using PDFStudio.UI.Viewing;
using SkiaSharp;

namespace PDFStudio.Tests.App;

public sealed class DocumentPathIdentityTests
{
    public static IEnumerable<object[]> OfficeCases() =>
        from format in Enum.GetValues<OfficeExportFormat>()
        from state in new[] { "opened", "save-as", "recovered", "external-change" }
        select new object[] { format, state };

    [Theory, MemberData(nameof(OfficeCases))]
    public Task OfficeDialogUsesDocumentIdentityAndEngineReadsSnapshot(OfficeExportFormat format, string state)
        => SessionTests.Sta(async () =>
    {
        using var f = new Fixture();
        await f.Prepare(state);
        var identity = f.Vm.Viewer!.FilePath;
        var source = f.Vm.Viewer.SourcePath;
        var revision = File.ReadAllBytes(source);
        Assert.NotEqual(identity, source);
        var command = format switch
        {
            OfficeExportFormat.Word => f.Vm.ExportWordCommand,
            OfficeExportFormat.Excel => f.Vm.ExportExcelCommand,
            _ => f.Vm.ExportPowerPointCommand
        };
        await command.ExecuteAsync(null);
        Assert.Equal(identity, f.Dialogs.OfficeIdentity);
        var extension = format switch { OfficeExportFormat.Word => ".docx", OfficeExportFormat.Excel => ".xlsx", _ => ".pptx" };
        var dialog = Assert.Single(f.Dialogs.Shown);
        Assert.Equal(Path.GetFileNameWithoutExtension(identity) + extension, dialog.Name);
        Assert.Equal(Path.GetDirectoryName(identity), dialog.Directory);
        Assert.Equal(source, f.Export.Source);
        Assert.Equal(revision, f.Export.Revision);
        Assert.Equal(Path.Combine(dialog.Directory, dialog.Name), f.Export.Destination);
        Assert.True(f.Export.Result!.Success, f.Export.Result.Refusal ?? f.Vm.StatusText);
        using var zip = ZipFile.OpenRead(f.Export.Destination!);
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        if (format != OfficeExportFormat.PowerPoint)
        {
            var xmlParts = zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal));
            var contents = string.Join("\n", xmlParts.Select(e =>
            {
                using var reader = new StreamReader(e.Open());
                return reader.ReadToEnd();
            }));
            Assert.Contains("Parafuso M8", contents);
            Assert.Contains("Arruela lisa", contents);
        }
        else
        {
            Assert.NotNull(zip.GetEntry("ppt/slides/slide1.xml"));
            Assert.Contains(zip.Entries, e => e.FullName.StartsWith("ppt/media/", StringComparison.Ordinal));
            Assert.Equal(1, f.Export.Result.SlideCount);
        }
        Assert.Equal(revision, File.ReadAllBytes(source));
        f.KeepOutput(f.Export.Destination!, $"office-{state}{extension}");
    });

    [Theory]
    [InlineData("opened")] [InlineData("save-as")] [InlineData("recovered")] [InlineData("external-change")]
    public Task MainWindowTransportsBothPathsThroughCompressionWindow(string state) => SessionTests.Sta(async () =>
    {
        using var f = new Fixture();
        await f.Prepare(state);
        var identity = f.Vm.Viewer!.FilePath;
        var source = f.Vm.Viewer.SourcePath;
        var revision = File.ReadAllBytes(source);
        var original = File.ReadAllBytes(identity);
        var service = new RecordingCompression();
        using var compressionVm = new CompressionViewModel(service, f.Dialogs);
        var window = new CompressionWindow(compressionVm) { Left = -10000, Top = -10000, ShowInTaskbar = false };
        using var provider = new ServiceCollection().AddSingleton(window).BuildServiceProvider();
        var main = new MainWindow(f.Vm, provider) { Left = -10000, Top = -10000, ShowInTaskbar = false };
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Loaded += async (_, _) =>
        {
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while ((compressionVm.IsBusy || compressionVm.Amostra is null) && DateTime.UtcNow < deadline)
                    await Task.Delay(20);
                Assert.NotNull(compressionVm.Amostra);
                Assert.Equal(Path.GetFileName(identity), compressionVm.NomeDoArquivo);
                Assert.Equal(source, Assert.Single(service.Estimates));
                Assert.Equal(source, Assert.Single(service.Renders));
                f.Dialogs.Shown.Clear();
                await compressionVm.ConfirmarCommand.ExecuteAsync(null);
                Assert.Equal(identity, f.Dialogs.CompressionIdentity);
                var dialog = Assert.Single(f.Dialogs.Shown);
                Assert.Equal(Path.GetFileNameWithoutExtension(identity) + "-comprimido.pdf", dialog.Name);
                Assert.Equal(Path.GetDirectoryName(identity), dialog.Directory);
                Assert.Equal(source, service.Source);
                Assert.Equal(revision, service.Revision);
                Assert.Equal(Path.Combine(dialog.Directory, dialog.Name), service.Destination);
                using var result = UglyToad.PdfPig.PdfDocument.Open(service.Destination!);
                using var expected = UglyToad.PdfPig.PdfDocument.Open(source);
                Assert.Equal(expected.NumberOfPages, result.NumberOfPages);
                Assert.Equal(expected.GetPage(1).Text, result.GetPage(1).Text);
                using var doc = new PdfiumDocumentService().Open(service.Destination!);
                using var rendered = doc.RenderPage(0, 1);
                Assert.Equal(service.SamplePixels, rendered.Pixels);
                Assert.Equal(original, File.ReadAllBytes(identity));
                Assert.Equal(revision, File.ReadAllBytes(source));
                f.KeepOutput(service.Destination!, $"compression-{state}.pdf");
                finished.SetResult();
            }
            catch (Exception ex) { finished.SetException(ex); }
            finally { window.Close(); }
        };
        try
        {
            main.Show();
            await ((IAsyncRelayCommand)f.Vm.CompressCommand).ExecuteAsync(null);
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { window.Close(); main.Close(); }
    });

    [Theory]
    [InlineData("cancel")] [InlineData("original")] [InlineData("snapshot")]
    public Task CompressionDoesNotWriteWithoutDistinctChosenDestination(string target) => SessionTests.Sta(async () =>
    {
        using var f = new Fixture(); await f.Prepare("opened");
        var source = f.Vm.Viewer!.SourcePath;
        var bytes = File.ReadAllBytes(f.Source);
        var service = new RecordingCompression();
        using var vm = new CompressionViewModel(service, f.Dialogs);
        await vm.InicializarAsync(source, f.Source, f.Vm.AlvoDeCompressao!.Value.Modelo.Pages);
        f.Dialogs.Cancel = target == "cancel";
        f.Dialogs.Destination = target == "original" ? f.Source : source;
        await vm.ConfirmarCommand.ExecuteAsync(null);
        Assert.Null(service.Source);
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
    });

    private sealed class Fixture : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("pdfstudio-identity-").FullName;
        public string Source => Path.Combine(Folder, "contrato.pdf");
        public RecordingDialogs Dialogs { get; } = new();
        public RecordingExport Export { get; } = new();
        public SnapshotService Documents { get; } = new();
        public MainViewModel Vm { get; }
        private readonly string _corpus;
        public Fixture()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
            _corpus = Path.Combine(root!.FullName, "tests/corpus/pdf");
            File.Copy(Path.Combine(_corpus, "hard-14-tabela-grade.pdf"), Source);
            Vm = new MainViewModel(Documents, Dialogs, Dialogs, Dialogs, Export,
                new EditableCopyPreparer(new QpdfTool()), dialogs: Dialogs);
        }
        public async Task Prepare(string state)
        {
            await Vm.OpenFileAsync(Source);
            await WaitForAnalysis();
            if (state is "save-as" or "recovered")
            {
                Directory.CreateDirectory(Path.Combine(Folder, "novo-destino"));
                Dialogs.Destination = Path.Combine(Folder, "novo-destino", "contrato-revisado.pdf");
                Documents.FailSnapshots = state == "recovered";
                await Vm.SaveAsCommand.ExecuteAsync(null);
                if (state == "recovered")
                {
                    Assert.Equal(MainViewModel.SaveOutcome.PublishedReopenPending, Vm.LastSaveOutcome);
                    // An external replacement must not change the published recovery revision.
                    File.Copy(Path.Combine(_corpus, "sample-02-texto-3paginas.pdf"), Dialogs.Destination, true);
                    Documents.FailSnapshots = false;
                    await Vm.SaveCommand.ExecuteAsync(null);
                }
                Assert.Equal(MainViewModel.SaveOutcome.PublishedAndReopened, Vm.LastSaveOutcome);
                Assert.Equal(Dialogs.Destination, Vm.Viewer!.FilePath);
                Dialogs.Destination = null;
                await WaitForAnalysis();
            }
            if (state == "external-change")
                File.Copy(Path.Combine(_corpus, "sample-02-texto-3paginas.pdf"), Source, true);
            Dialogs.Shown.Clear();
        }
        private async Task WaitForAnalysis()
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while ((Vm.IsClassifying || Vm.IsIndexing) && DateTime.UtcNow < deadline) await Task.Delay(20);
            Assert.NotNull(Vm.Viewer); Assert.False(Vm.IsClassifying); Assert.NotNull(Vm.AlvoDeCompressao);
        }
        public void KeepOutput(string path, string name)
        {
            var evidence = Environment.GetEnvironmentVariable("PDFSTUDIO_EVIDENCE_DIR");
            if (!string.IsNullOrEmpty(evidence)) File.Copy(path, Path.Combine(evidence, name), true);
        }
        public void Dispose() => Vm.Dispose();
    }

    private sealed class SnapshotService : IPdfDocumentService
    {
        private readonly PdfiumDocumentService _real = new();
        public bool FailSnapshots { get; set; }
        public IPdfDocument Open(string path, string? password = null) => _real.Open(path, password);
        public IPdfDocument OpenSnapshot(string path, string? password = null)
        {
            if (FailSnapshots) throw new IOException("injected reopen failure");
            return _real.OpenSnapshot(path, password);
        }
    }

    private sealed class RecordingDialogs : IFileDialogService, IImageFileDialogs, IPasswordPrompt, IUserDialogs, ICompressionTargetPicker
    {
        private readonly FileDialogService _real;
        public List<(string Name, string Directory)> Shown { get; } = [];
        public string? OfficeIdentity { get; private set; }
        public string? CompressionIdentity { get; private set; }
        public string? Destination { get; set; }
        public bool Cancel { get; set; }
        public RecordingDialogs() => _real = new FileDialogService(dialog =>
        {
            Shown.Add((dialog.FileName, dialog.InitialDirectory));
            if (Cancel) return false;
            dialog.FileName = Destination ?? Path.Combine(dialog.InitialDirectory, dialog.FileName);
            return true;
        });
        public string? OpenPdf() => null;
        public string? SavePdfAs(string? initialPath) => _real.SavePdfAs(initialPath);
        public string? SaveOfficeAs(OfficeExportFormat format, string? sourcePath)
        { OfficeIdentity = sourcePath; return _real.SaveOfficeAs(format, sourcePath); }
        public string? EscolherDestino(string origem)
        { CompressionIdentity = origem; return _real.EscolherDestino(origem); }
        public string? OpenImage() => null;
        public string? SaveImageAs(string suggestedFileName) => null;
        public string? PedirSenha(string arquivo, string? motivo) => null;
        public MessageBoxResult Show(string text, string caption, MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
            => buttons == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.No;
    }

    private sealed class RecordingExport : IOfficeExportPipeline
    {
        public string? Source { get; private set; }
        public string? Destination { get; private set; }
        public byte[]? Revision { get; private set; }
        public OfficeExportResult? Result { get; private set; }
        public OfficeExportResult Export(string pdfPath, OfficeExportFormat format, string outputPath,
            ExportMode? mode = null, CancellationToken cancellationToken = default)
        {
            Source = pdfPath; Destination = outputPath; Revision = File.ReadAllBytes(pdfPath);
            return Result = new OfficeExportPipeline().Export(pdfPath, format, outputPath, mode, cancellationToken);
        }
    }

    private sealed class RecordingCompression : ICompressionService
    {
        private readonly CompressionService _real = new(new PdfiumDocumentService(), new CompressionWriter(), new PdfImageStreamSizer());
        public List<string> Estimates { get; } = [];
        public List<string> Renders { get; } = [];
        public string? Source { get; private set; }
        public string? Destination { get; private set; }
        public byte[]? Revision { get; private set; }
        public SKColor[]? SamplePixels { get; private set; }
        public CompressionPreview? Estimar(string pdfPath, IReadOnlyList<PageModel> paginas)
        { Estimates.Add(pdfPath); return _real.Estimar(pdfPath, paginas); }
        public SKBitmap Renderizar(string pdfPath, int pageIndex, CancellationToken cancellationToken)
        {
            Renders.Add(pdfPath);
            var bitmap = _real.Renderizar(pdfPath, pageIndex, cancellationToken);
            SamplePixels = bitmap.Pixels; return bitmap;
        }
        public CompressionResult Comprimir(string pdfPath, IReadOnlyList<PageModel> paginas, string destino,
            CompressionProfile perfil, CancellationToken cancellationToken)
        {
            Source = pdfPath; Destination = destino; Revision = File.ReadAllBytes(pdfPath);
            return _real.Comprimir(pdfPath, paginas, destino, perfil, cancellationToken);
        }
    }
}
