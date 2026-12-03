using PDFStudio.Analysis;
using PDFStudio.Storage;
using System.Windows.Threading;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task OpenAndFindTextBesideALargeAttachment() => Sta(async () =>
    {
        var f = new Fixture();
        bool gigabytes = Environment.GetEnvironmentVariable("PDFSTUDIO_TEST_GIGABYTE_PDF") == "1";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Measure(string stage)
        {
            if (Environment.GetEnvironmentVariable("PDFSTUDIO_TEST_LARGE_LOG") is not { Length: > 0 } log) return;
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            File.AppendAllText(log, $"{stage} {watch.Elapsed.TotalSeconds:0.0} s, pico {process.PeakWorkingSet64 / 1048576} MiB{Environment.NewLine}");
        }
        try
        {
            PDFStudio.Tests.Unit.Support.SyntheticPdf.WriteWithAttachment(f.Source,
                gigabytes ? (1L << 31) + 1024 * 1024 : 32 * 1024 * 1024);
            Measure("Preparação");
            await f.Open();
            Measure("Abertura, classificação e índice");
            f.Vm.SearchText = "Contrato";
            await f.Vm.SearchAsync();
            Measure("Busca");
            Assert.Equal(1, f.Vm.MatchCount);
            var viewer = f.Vm.Viewer!;
            var originalText = Assert.Single(viewer.GetPageModel(0)!.TextObjects);
            long originalLength = new FileInfo(f.Source).Length;
            byte[] originalHash;
            using (var source = File.OpenRead(f.Source))
                originalHash = System.Security.Cryptography.SHA256.HashData(source);
            var replace = new PDFStudio.App.FindReplaceWindow(viewer);
            try
            {
                replace.Query.Text = "Contrato";
                replace.Replacement.Text = "Contato";
                await replace.FindAsync();
                Assert.Single(replace.Results.Items);
                replace.All.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.True(f.Vm.HasUnsavedEdits);
                Measure("Edição");
                await f.Vm.SaveCommand.ExecuteAsync(null);
                Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
                Measure("Salvamento e reabertura");
            }
            finally { replace.Close(); }
            var savedText = Assert.Single(new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects);
            Assert.Equal("Contato", savedText.CurrentText);
            Assert.Equal(originalText.TransformMatrix, savedText.TransformMatrix);
            Assert.Equal(originalText.Font?.BaseFont, savedText.Font?.BaseFont);
            using (var saved = File.OpenRead(f.Source))
            using (var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
            {
                Assert.True(saved.Length > originalLength);
                var buffer = new byte[65536];
                while (saved.Position < originalLength)
                {
                    int take = (int)Math.Min(buffer.Length, originalLength - saved.Position);
                    saved.ReadExactly(buffer, 0, take);
                    hash.AppendData(buffer, 0, take);
                }
                Assert.Equal(originalHash, hash.GetHashAndReset());
            }
            Measure("Verificação de todos os bytes originais");
            if (gigabytes)
            {
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                Assert.InRange(process.PeakWorkingSet64, 1, 768L * 1024 * 1024);
            }
        }
        finally
        {
            f.Dispose();
        }
    }, TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("PDFSTUDIO_TEST_GIGABYTE_PDF") == "1" ? 420 : 90));

    [Fact]
    public Task FindUsesTheCurrentTypingAndDropsItAfterUndoWithoutSaving() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var original = System.IO.File.ReadAllBytes(f.Source);
        viewer.IsInsertMode = true;
        Assert.True(viewer.BeginInsertDrag(0, 30 * viewer.Zoom, 70 * viewer.Zoom));
        Assert.True(viewer.EndInsertDrag(0, 320 * viewer.Zoom, 125 * viewer.Zoom));
        viewer.TextDraft!.Text = "PESQUISAR ESTA PALAVRA";
        f.Vm.SearchText = "PESQUISAR";
        await f.Vm.SearchAsync();
        Assert.Equal(1, f.Vm.MatchCount);
        f.Vm.UndoCommand.Execute(null);
        await f.Vm.SearchAsync();
        Assert.Equal(0, f.Vm.MatchCount);
        Assert.Equal(original, System.IO.File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task ClosingOrSwitchingWhileExtractingKeepsDispatcherAlive(bool switchDocument) => Sta(async () =>
    {
        using var f = new Fixture();
        using var extractor = new PausedSearchExtractor();
        DocumentSearchService? previous = null;
        f.Vm.SearchFactoryForTest = (_, count) => previous = new DocumentSearchService(extractor,
            SearchIndex.OpenOrCreate(Guid.NewGuid().ToString("N"), f.Folder), count);
        await f.Vm.OpenFileAsync(f.Source);
        await extractor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var sourceViewer = f.Vm.Viewer;
        f.Vm.SearchFactoryForTest = null;
        var closing = switchDocument ? f.Vm.OpenFileAsync(f.Other) : f.Vm.DisposeAsync().AsTask();
        try
        {
            // This marker executes while the worker is paused; no Dispatcher wait.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(closing.IsCompleted);
            Assert.Equal(0, extractor.Disposals);
            extractor.Release.Set();
            await closing.WaitAsync(TimeSpan.FromSeconds(15));
            await previous!.Completion;
            Assert.Equal(1, extractor.Disposals);
            Assert.NotSame(sourceViewer, f.Vm.Viewer);
            if (switchDocument)
            {
                Assert.Equal(f.Other, f.Vm.Viewer!.FilePath);
                f.Vm.SearchText = "Pagina";
                await f.Vm.SearchAsync();
                Assert.Equal(f.Other, f.Vm.Viewer.FilePath);
            }
            else Assert.Null(f.Vm.Viewer);
        }
        finally { extractor.Release.Set(); await f.Vm.DisposeAsync(); }
    });

    [Fact]
    public Task QueuedProgressFromOldSessionCannotMutateNewSession() => Sta(async () =>
    {
        using var f = new Fixture();
        using var first = new PausedSearchExtractor();
        using var second = new PausedSearchExtractor();
        IProgress<(int Done, int Total)>? stale = null;
        f.Vm.IndexProgressForTest = progress => stale = progress;
        f.Vm.SearchFactoryForTest = (_, count) => new DocumentSearchService(first,
            SearchIndex.OpenOrCreate(Guid.NewGuid().ToString("N"), f.Folder), count);
        await f.Vm.OpenFileAsync(f.Source);
        await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Vm.IndexProgressForTest = null;
        f.Vm.SearchFactoryForTest = (_, count) => new DocumentSearchService(second,
            SearchIndex.OpenOrCreate(Guid.NewGuid().ToString("N"), f.Folder), count);
        var switching = f.Vm.OpenFileAsync(f.Other);
        try
        {
            first.Release.Set();
            await switching.WaitAsync(TimeSpan.FromSeconds(15));
            await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var before = f.Vm.IndexProgress;
            stale!.Report((999, 1000));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(f.Vm.IsIndexing);
            Assert.Equal(before, f.Vm.IndexProgress);
            Assert.Equal(f.Other, f.Vm.Viewer!.FilePath);
        }
        finally { first.Release.Set(); second.Release.Set(); await f.Vm.DisposeAsync(); }
    });

    [Fact]
    public Task SaveReopenThenImmediateCloseDrainsNewIndex() => Sta(async () =>
    {
        using var f = new Fixture(); await f.Open();
        using var extractor = new PausedSearchExtractor();
        f.Vm.SearchFactoryForTest = (_, count) => new DocumentSearchService(extractor,
            SearchIndex.OpenOrCreate(Guid.NewGuid().ToString("N"), f.Folder), count);
        f.Vm.Thumbnails!.RotateClockwiseCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        await extractor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var close = f.Vm.DisposeAsync().AsTask();
        try
        {
            Assert.False(close.IsCompleted);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            extractor.Release.Set();
            await close.WaitAsync(TimeSpan.FromSeconds(10));
            await f.Vm.DisposeAsync();
            Assert.Equal(1, extractor.Disposals);
        }
        finally { extractor.Release.Set(); await close; }
    });

    private sealed class PausedSearchExtractor : IPageTextExtractor, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public int Disposals { get; private set; }
        public int PageCount => 3;
        public int GetPageRotation(int pageIndex) => 0;
        public PageText Extract(int pageIndex)
        {
            Entered.TrySetResult();
            Assert.True(Release.Wait(TimeSpan.FromSeconds(15)));
            Assert.Equal(0, Disposals);
            return new PageText(pageIndex, [new WordBox("OLD_SESSION", new(0, 0, 20, 20))]);
        }
        public void Dispose() { Disposals++; }
    }
}
