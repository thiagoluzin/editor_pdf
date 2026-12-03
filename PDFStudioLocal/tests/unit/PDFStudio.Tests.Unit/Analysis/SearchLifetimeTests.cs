using System.Collections;
using PDFStudio.Analysis;
using PDFStudio.Storage;

namespace PDFStudio.Tests.Unit.Analysis;

public sealed class SearchLifetimeTests
{
    [Fact]
    public async Task EmptyPagesAndConcurrentBuildersKeepTheCorrectResumePoint()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-index-vazio-").FullName;
        await Task.WhenAll(new[] { 0, 2 }.Select(page => Task.Run(() =>
        {
            using var index = SearchIndex.OpenOrCreate("revisao", folder);
            index.InsertPage(page, page == 0 ? [] : ["terceira"]);
        })));
        using var reopened = SearchIndex.OpenOrCreate("revisao", folder);
        Assert.Equal(1, reopened.IndexedPageCount);
        reopened.InsertPage(1, []);
        Assert.Equal(3, reopened.IndexedPageCount);
        Assert.Equal(2, Assert.Single(reopened.Query("terceira")).PageIndex);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CloseDrainsExtractionOrPreInsertionAndRejectsNewWork(bool beforeInsertion)
    {
        var folder = Directory.CreateTempSubdirectory("search-lifetime-").FullName;
        using var barrier = new BarrierPoint();
        var extractor = new Extractor(beforeInsertion ? null : barrier.Pause);
        using var index = SearchIndex.OpenOrCreate("document", folder);
        var service = new DocumentSearchService(extractor, index, 1);
        if (beforeInsertion) service.BeforeInsertForTest = _ => barrier.Pause();
        using var cancel = new CancellationTokenSource();
        var build = service.BuildIndexAsync(cancellationToken: cancel.Token);
        try
        {
            await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancel.Cancel();
            service.Dispose();
            var close = service.DisposeAsync().AsTask();
            Assert.False(close.IsCompleted);
            Assert.Equal(0, extractor.DisposeCount);
            Assert.Throws<ObjectDisposedException>(() => service.Search("word"));
            Assert.Throws<ObjectDisposedException>(() => service.GetPageText(0));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => service.BuildIndexAsync());
            barrier.Release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => build);
            await close.WaitAsync(TimeSpan.FromSeconds(10));
            await service.DisposeAsync();
            Assert.Equal(1, extractor.DisposeCount);
            using var reopened = SearchIndex.OpenOrCreate("document", folder);
            Assert.Equal(0, reopened.IndexedPageCount);
        }
        finally { barrier.Release.Set(); await service.DisposeAsync(); }
    }

    [Fact]
    public async Task ClosingDuringTransactionWaitsAndRepeatedDisposalIsSafe()
    {
        var folder = Directory.CreateTempSubdirectory("index-lifetime-").FullName;
        using var barrier = new BarrierPoint();
        using var index = SearchIndex.OpenOrCreate("document", folder);
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        index.ClosingForTest = () => closing.TrySetResult();
        var insert = Task.Run(() => index.InsertPage(0, new Words(barrier)));
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var close = Task.Run(index.Dispose);
        try
        {
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(close.IsCompleted);
            barrier.Release.Set();
            await Task.WhenAll(insert, close).WaitAsync(TimeSpan.FromSeconds(10));
            index.Dispose();
            Assert.Throws<ObjectDisposedException>(() => index.Query("word"));
            using var reopened = SearchIndex.OpenOrCreate("document", folder);
            Assert.Single(reopened.Query("word"));
        }
        finally { barrier.Release.Set(); await Task.WhenAll(insert, close); }
    }

    [Fact]
    public async Task ConcurrentQueriesSeeCommittedInsertion()
    {
        using var barrier = new BarrierPoint();
        using var index = SearchIndex.OpenOrCreate("document", Directory.CreateTempSubdirectory("index-query-").FullName);
        var insert = Task.Run(() => index.InsertPage(0, new Words(barrier)));
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var query = Task.Run(() => { entered.SetResult(); return index.Query("word"); });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            barrier.Release.Set();
            await insert;
            Assert.Single(await query.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally { barrier.Release.Set(); await insert; }
    }

    [Fact]
    public async Task RepeatedBuildSharesOneTaskAndDisposesExtractorAfterCompletion()
    {
        using var barrier = new BarrierPoint();
        var extractor = new Extractor(barrier.Pause);
        using var index = SearchIndex.OpenOrCreate("document", Directory.CreateTempSubdirectory("search-build-").FullName);
        await using var service = new DocumentSearchService(extractor, index, 1);
        var first = service.BuildIndexAsync();
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = service.BuildIndexAsync();
        barrier.Release.Set();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, extractor.Extractions);
        Assert.Single(service.Search("word"));
        await service.DisposeAsync();
        Assert.Equal(1, extractor.DisposeCount);
    }

    private sealed class Extractor(Action? pause) : IPageTextExtractor, IDisposable
    {
        public int Extractions { get; private set; }
        public int DisposeCount { get; private set; }
        public int PageCount => 1;
        public int GetPageRotation(int pageIndex) => 0;
        public PageText Extract(int pageIndex)
        {
            Extractions++;
            pause?.Invoke();
            Assert.Equal(0, DisposeCount);
            return new PageText(pageIndex, [new WordBox("word", new(0, 0, 10, 10))]);
        }
        public void Dispose() => DisposeCount++;
    }

    private sealed class BarrierPoint : IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public void Pause()
        {
            Entered.TrySetResult();
            Assert.True(Release.Wait(TimeSpan.FromSeconds(10)), "Barrier timed out");
        }
        public void Dispose() { Release.Set(); Release.Dispose(); }
    }

    private sealed class Words(BarrierPoint barrier) : IReadOnlyList<string>
    {
        public int Count => 1;
        public string this[int index] { get { barrier.Pause(); return "word"; } }
        public IEnumerator<string> GetEnumerator() { yield return this[0]; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
