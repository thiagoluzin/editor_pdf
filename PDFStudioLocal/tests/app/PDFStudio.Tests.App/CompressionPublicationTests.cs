using PDFStudio.App.Services;
using PDFStudio.Compression;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;

namespace PDFStudio.Tests.App;

public sealed class CompressionPublicationTests
{
    [Fact]
    public async Task CancellationWhileNativeWriterFinishesPreservesExistingOutput()
    {
        var folder = Directory.CreateTempSubdirectory("compression-publication-").FullName;
        var source = Path.Combine(folder, "source.pdf");
        var destination = Path.Combine(folder, "output.pdf");
        File.WriteAllText(source, "original");
        File.WriteAllText(destination, "existing output");
        using var cancellation = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var writer = new PausedWriter(release);
        var service = new CompressionService(new PdfiumDocumentService(), writer, new PdfImageStreamSizer());
        var operation = Task.Run(() => service.Comprimir(source, [], destination, default, cancellation.Token));
        try
        {
            await writer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
            Assert.Equal("original", File.ReadAllText(source));
            Assert.Equal("existing output", File.ReadAllText(destination));
            Assert.Empty(Directory.GetFiles(folder, ".pdfstudio-compress-*.pdf"));
        }
        finally { release.Set(); }
    }

    private sealed class PausedWriter(ManualResetEventSlim release) : ICompressionWriter
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CompressionResult Write(string sourcePath, string outputPath, IReadOnlyList<PageModel> pages,
            CompressionProfile profile, string? tempDirectory = null, bool compact = false,
            IPdfCompactor? compactor = null, CompactionOptions? compactionOptions = null,
            bool dedupe = true, IImageDeduplicator? deduplicator = null)
        {
            File.WriteAllText(outputPath, "late output");
            Entered.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            return new(profile, outputPath, 20, 10, 0, 0, 0, [], compact, null);
        }
    }
}
