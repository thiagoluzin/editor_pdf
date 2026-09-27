using PDFStudio.Core.Merge;
using PDFStudio.UI.Merge;

namespace PDFStudio.Tests.App;

public sealed class ConversionResponsivenessTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ConversionAllowsCancelAndWindowClose(bool close) => SessionTests.Sta(async () =>
    {
        var pipeline = new BlockingPipeline();
        using var vm = new CreatePdfViewModel(pipeline, new Dialogs());
        vm.AddFiles(["fixture.docx"]);
        var operation = vm.CreateCommand.ExecuteAsync(null);
        await pipeline.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(operation.IsCompleted, "The UI thread was blocked by the converter.");
        Assert.True(vm.IsBusy);
        Assert.True(vm.CancelCommand.CanExecute(null));
        if (close) vm.Dispose();
        else vm.CancelCommand.Execute(null);
        await operation.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(pipeline.Canceled);
        Assert.False(vm.IsBusy);
        Assert.Contains("Cancelado", vm.StatusText);
    });

    private sealed class Dialogs : IMergeFileDialog
    {
        public IReadOnlyList<string>? SelectFiles() => null;
        public string? SelectOutputPath() => "unused-conversion.pdf";
    }

    private sealed class BlockingPipeline : IMergePipeline
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Canceled { get; private set; }
        public Task<MergeReport> RunAsync(IReadOnlyList<MergeItem> items, string outputPath,
            MergeOptions options, IProgress<MergeProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            Canceled = cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new MergeReport { Items = items });
        }
    }
}
