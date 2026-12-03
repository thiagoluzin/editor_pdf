using System.Windows;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Compression;
using SkiaSharp;

namespace PDFStudio.Tests.App;

public sealed class CompressionLifetimeTests
{
    [Fact]
    public Task CompressionSettingsAndPagePreviewRemainReachableInASmallWindow() => SessionTests.Sta(async () =>
    {
        using var service = new PausedService("");
        using var vm = new CompressionViewModel(service, new Picker(""));
        var window = new CompressionWindow(vm) { Width = 340, Height = 355, Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            vm.Escolhido = vm.Perfis.First(p => p.Perfil.ExigeAviso());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var panel = Assert.IsType<CompressionPanel>(window.Content);
            var scroll = (System.Windows.Controls.ScrollViewer)panel.FindName("ContentScroll");
            var button = (System.Windows.Controls.Button)panel.FindName("Compress");
            Assert.InRange(window.ActualWidth, 310, 345);
            Assert.InRange(window.ActualHeight, 280, 360);
            Assert.True(scroll.ScrollableHeight > 0);
            var bottom = button.TranslatePoint(new Point(button.ActualWidth, button.ActualHeight), panel);
            Assert.InRange(bottom.Y, 1, panel.ActualHeight);
            Assert.InRange(bottom.X, 1, panel.ActualWidth);
            scroll.ScrollToEnd();
            window.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);
            Assert.Equal(bottom, button.TranslatePoint(new Point(button.ActualWidth, button.ActualHeight), panel));
            window.Height = 680;
            window.Width = 720;
            window.UpdateLayout();
            Assert.Equal(System.Windows.Controls.ScrollBarVisibility.Disabled, scroll.VerticalScrollBarVisibility);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("estimate")] [InlineData("render")] [InlineData("compress")]
    public Task ClosingRealWindowRejectsLateCompletionAndReleasesBitmap(string stage) => SessionTests.Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("compression-close-").FullName;
        var input = Path.Combine(folder, "contract.pdf");
        File.WriteAllText(input, "%PDF-1.7\nDiagnostic length only; service is controlled.\n");
        using var service = new PausedService(stage);
        using var vm = new CompressionViewModel(service, new Picker(Path.Combine(folder, "output.pdf")));
        var window = new CompressionWindow(vm) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        var exceptions = new List<Exception>();
        void Unhandled(object sender, DispatcherUnhandledExceptionEventArgs e) { exceptions.Add(e.Exception); e.Handled = true; }
        Application.Current.DispatcherUnhandledException += Unhandled;
        window.Inicializar(input, input, [new PageModel { PageIndex = 0, WidthPt = 100, HeightPt = 100 }]);
        var mutations = 0;
        var closed = false;
        vm.PropertyChanged += (_, _) => { if (closed) mutations++; };
        try
        {
            window.Show();
            Task operation;
            if (stage == "compress")
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await window.Initialization.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.NotNull(vm.Amostra);
                operation = vm.ConfirmarCommand.ExecuteAsync(null);
            }
            else operation = window.Initialization;
            await service.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // Loaded necessarily ran before the worker entered the barrier.
            if (stage != "compress") operation = window.Initialization;
            window.Close();
            closed = true;
            Assert.False(vm.Completion.IsCompleted);
            var rendersAtClose = service.Renders;
            service.Release.Set();
            await operation.WaitAsync(TimeSpan.FromSeconds(10));
            await vm.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Empty(exceptions);
            Assert.Equal(0, mutations);
            Assert.Equal(rendersAtClose, service.Renders);
            if (stage == "estimate") Assert.Equal(0, service.Renders);
            if (stage != "estimate") Assert.True(service.TokenAtExit.IsCancellationRequested);
            if (service.LastBitmap is { } bitmap) Assert.Equal(IntPtr.Zero, bitmap.Handle);
            Assert.False(vm.ConfirmarCommand.CanExecute(null));
            Assert.False(vm.VerAmostraCommand.CanExecute(null));
            vm.Dispose();
            await vm.Completion;
        }
        finally
        {
            service.Release.Set(); window.Close();
            await vm.Completion;
            Application.Current.DispatcherUnhandledException -= Unhandled;
        }
    });

    private sealed class Picker(string path) : ICompressionTargetPicker
    {
        public string? EscolherDestino(string filePath) => path;
    }

    private sealed class PausedService(string stage) : ICompressionService, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public int Renders { get; private set; }
        public SKBitmap? LastBitmap { get; private set; }
        public CancellationToken TokenAtExit { get; private set; }
        private void Pause(string operation)
        {
            if (stage != operation) return;
            Entered.SetResult();
            Assert.True(Release.Wait(TimeSpan.FromSeconds(10)));
        }
        public CompressionPreview? Estimar(string path, IReadOnlyList<PageModel> pages) { Pause("estimate"); return null; }
        public SKBitmap Renderizar(string path, int page, CancellationToken token)
        {
            Renders++;
            Pause("render");
            TokenAtExit = token;
            // Deliberately ignores cancellation, as a native operation may finish late.
            return LastBitmap = new SKBitmap(2, 2);
        }
        public CompressionResult Comprimir(string path, IReadOnlyList<PageModel> pages, string output, CompressionProfile profile, CancellationToken token)
        {
            Pause("compress"); TokenAtExit = token;
            return new(profile, output, 100, 80, 0, 0, 0, [], true, null);
        }
        public void Dispose() { Release.Set(); Release.Dispose(); }
    }
}
