using PDFStudio.Analysis;
using PDFStudio.Storage;
using System.Windows.Threading;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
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
