using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.App;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.UI.Merge;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task CombiningMixedFilesPreviewsTheirActualPagesAndAppliesTheSelectedImageCompression() => Sta(async () =>
    {
        using var f = new Fixture();
        var imagePath = Path.Combine(f.Folder, "duas fotos.tif");
        var tiff = new TiffBitmapEncoder();
        var random = new Random(123);
        for (int frame = 0; frame < 2; frame++)
        {
            var rgb = new byte[320 * 200 * 3];
            random.NextBytes(rgb);
            for (int i = 0; i < rgb.Length; i += 3) rgb[i + frame] = 235;
            tiff.Frames.Add(BitmapFrame.Create(BitmapSource.Create(320, 200, 96, 96, PixelFormats.Rgb24, null, rgb, 320 * 3)));
        }
        using (var output = File.Create(imagePath)) tiff.Save(output);
        var textPath = Path.Combine(f.Folder, "primeiro.txt");
        File.WriteAllText(textPath, "PRIMEIRO DOCUMENTO");
        var officePath = Path.Combine(f.Folder, "ultimo.rtf");
        File.WriteAllText(officePath, @"{\rtf1\ansi ULTIMO DOCUMENTO}");
        var original = File.ReadAllBytes(imagePath);
        var picker = new MergeDestination { Output = Path.Combine(f.Folder, "normal.pdf") };
        var merge = new CreatePdfViewModel(new MergePipeline(new QpdfTool(), new LibreOfficeConverter(), true), picker);
        var window = new CreatePdfWindow(merge) { Left = -16000, ShowInTaskbar = false };
        try
        {
            merge.AddFiles([textPath, imagePath, officePath]);
            var photo = merge.Items[1];
            window.Show();
            var panel = window.MergePanel;
            var list = (ListBox)panel.FindName("FileList");
            var quality = (ComboBox)panel.FindName("ImageEncoding");
            Assert.True(panel.GridView);
            async Task<BitmapSource> Card(CreatePdfItemViewModel item, BitmapSource? previous = null)
            {
                list.ScrollIntoView(item);
                list.UpdateLayout();
                var limit = DateTime.UtcNow.AddSeconds(90);
                while (DateTime.UtcNow < limit)
                {
                    var img = Descendants<Image>(list).FirstOrDefault(e => e.DataContext == item);
                    Assert.Null(img?.ToolTip);
                    if (img?.Source is BitmapSource result && result != previous) return result;
                    await Task.Delay(30);
                }
                throw new TimeoutException($"Miniatura de {item.FileName}");
            }
            static byte[] Pixels(BitmapSource source)
            {
                var data = new byte[source.PixelWidth * source.PixelHeight * 4];
                source.CopyPixels(data, source.PixelWidth * 4, 0);
                return data;
            }
            var cards = new[] { await Card(merge.Items[0]), await Card(photo), await Card(merge.Items[2]) };
            var button = Descendants<Button>(list).Single(b => b.DataContext == photo && Equals(b.Content, "Ver"));
            Assert.True(button.IsVisible);
            var open = window.Dispatcher.InvokeAsync(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => window.OwnedWindows.OfType<CombineFilePreview>().Any());
            var preview = window.OwnedWindows.OfType<CombineFilePreview>().Single();
            try
            {
                await WaitFor(() => preview.Position.Text.StartsWith("Página 1", StringComparison.Ordinal));
                var initial = preview.PageImage.Source;
                preview.PageRange.Text = "7";
                preview.ApplyRange.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => preview.ApplyRange.IsEnabled);
                Assert.Same(initial, preview.PageImage.Source);
                Assert.Equal("", photo.PageSelection);
                preview.PageRange.Text = "2,1";
                preview.ApplyRange.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => preview.Position.Text.StartsWith("Página 2", StringComparison.Ordinal));
                var secondPage = Pixels(Assert.IsAssignableFrom<BitmapSource>(preview.PageImage.Source));
                preview.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => preview.Position.Text.StartsWith("Página 1", StringComparison.Ordinal));
                Assert.False(secondPage.AsSpan().SequenceEqual(Pixels(Assert.IsAssignableFrom<BitmapSource>(preview.PageImage.Source))));
            }
            finally { preview.Close(); }
            await open;
            Assert.Equal("2,1", photo.PageSelection);
            cards[1] = await Card(photo, cards[1]);
            await merge.CreateCommand.ExecuteAsync(null);
            using (var pdf = PdfDocument.Open(picker.Output))
            {
                Assert.Equal(4, pdf.NumberOfPages);
                Assert.Contains("PRIMEIRO", pdf.GetPage(1).Text);
                Assert.Contains("ULTIMO", pdf.GetPage(4).Text);
                Assert.DoesNotContain("DCTDecode", Assert.Single(pdf.GetPage(2).GetImages()).ImageDictionary.ToString());
            }
            int[] indices = [0, 1, 3];
            for (int i = 0; i < cards.Length; i++)
            {
                using var expected = PdfiumDocumentService.RenderThumbnail(picker.Output, indices[i], 220, false, default);
                Assert.Equal(expected.GetPixelSpan().ToArray(), Pixels(cards[i]));
            }
            using (var firstFrame = PdfiumDocumentService.RenderThumbnail(picker.Output, 2, 220, false, default))
                Assert.False(firstFrame.GetPixelSpan().SequenceEqual(Pixels(cards[1])));
            long lossless = new FileInfo(picker.Output).Length;
            quality.SelectedValue = 50;
            var jpegCard = await Card(photo, cards[1]);
            picker.Output = Path.Combine(f.Folder, "compactado.pdf");
            await merge.CreateCommand.ExecuteAsync(null);
            using var compact = PdfDocument.Open(picker.Output);
            Assert.Equal(4, compact.NumberOfPages);
            Assert.Contains("DCTDecode", Assert.Single(compact.GetPage(2).GetImages()).ImageDictionary.ToString());
            Assert.True(new FileInfo(picker.Output).Length < lossless);
            using var jpeg = PdfiumDocumentService.RenderThumbnail(picker.Output, 1, 220, false, default);
            Assert.Equal(jpeg.GetPixelSpan().ToArray(), Pixels(jpegCard));
            Assert.Equal(original, File.ReadAllBytes(imagePath));
        }
        finally { window.Close(); }
    }, TimeSpan.FromMinutes(5));

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(25);
        Assert.True(condition());
    }

    [Fact]
    public Task SeparateConversionWritesEachSelectedFileWithoutReplacingSourcesOrPreviousResults() => Sta(async () =>
    {
        using var f = new Fixture();
        string pdf = Path.Combine(f.Folder, "Ficha.pdf"), txt = Path.Combine(f.Folder, "Ficha.txt");
        var doc = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = doc.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        foreach (var label in new[] { "INICIO", "FIM" }) doc.AddPage(200, 120).AddText(label, 14, new(20, 55), font);
        var original = doc.Build();
        File.WriteAllBytes(pdf, original);
        File.WriteAllText(txt, "Outra ficha");
        string existing = Path.Combine(f.Folder, "Ficha (2).pdf");
        File.WriteAllText(existing, "anterior");
        string eps = Path.Combine(f.Folder, "Figura.eps");
        File.WriteAllText(eps, "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 10 20 110 80\n/Helvetica 12 selectfont 20 40 moveto (Detalhe) show showpage\n");
        var picker = new MergeDestination { Output = Path.Combine(f.Folder, "combinado.pdf"), Folder = f.Folder };
        var model = new CreatePdfViewModel(new MergePipeline(new QpdfTool(), null, true), picker);
        model.AddFiles([pdf, txt, Path.Combine(f.Folder, "ausente.txt"), eps]);
        model.Items[0].PageSelection = "2";
        var window = new CreatePdfWindow(model) { Left = -16000, ShowInTaskbar = false, Width = 520, Height = 420 };
        try
        {
            window.MergePanel.GridView = false;
            window.Show();
            ((CheckBox)window.MergePanel.FindName("SeparateOutput")).IsChecked = true;
            await model.CreateCommand.ExecuteAsync(null);
            Assert.Contains("3 de 4", model.StatusText);
            Assert.Contains("Falhas: 1", model.StatusText);
            Assert.NotNull(model.Items[2].FailureReason);
            Assert.Contains("ausente.txt", model.Report);
            Assert.False(File.Exists(picker.Output));
            Assert.Equal(original, File.ReadAllBytes(pdf));
            Assert.Equal("anterior", File.ReadAllText(existing));
            using var selected = PdfDocument.Open(Path.Combine(f.Folder, "Ficha (3).pdf"));
            Assert.Equal("FIM", Assert.Single(selected.GetPages()).Text.Trim());
            using var other = PdfDocument.Open(Path.Combine(f.Folder, "Ficha (4).pdf"));
            Assert.Contains("Outra ficha", Assert.Single(other.GetPages()).Text);
            using var figure = PdfDocument.Open(Path.Combine(f.Folder, "Figura.pdf"));
            var cropped = Assert.Single(figure.GetPages());
            Assert.Equal("Detalhe", cropped.Text.Trim());
            Assert.Equal(100, (double)cropped.Width, 2);
            Assert.Equal(60, (double)cropped.Height, 2);
            Assert.Empty(Directory.GetFiles(f.Folder, ".pdfstudio-*"));
            window.UpdateLayout();
            var list = (ListBox)window.MergePanel.FindName("FileList");
            Assert.True(list.ActualHeight >= 58, $"A lista de arquivos ficou com {list.ActualHeight} unidades de altura.");
            var create = Descendants<Button>(window).Single(b => b.Command == model.CreateCommand);
            var corner = create.TranslatePoint(new Point(create.ActualWidth, create.ActualHeight), window.MergePanel);
            Assert.InRange(corner.X, create.ActualWidth, window.MergePanel.ActualWidth);
            Assert.InRange(corner.Y, create.ActualHeight, window.MergePanel.ActualHeight);
        }
        finally { window.Close(); }
    }, TimeSpan.FromMinutes(2));

    private sealed class StopDuringSecondFile : IMergePipeline
    {
        public TaskCompletionSource Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly MergePipeline _pipeline = new(new QpdfTool());
        private int _count;
        public async Task<MergeReport> RunAsync(IReadOnlyList<MergeItem> items, string outputPath, MergeOptions options,
            IProgress<MergeProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            if (++_count == 1) return await _pipeline.RunAsync(items, outputPath, options, progress, cancellationToken);
            Second.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public Task CancelingSeparateConversionRetainsOnlyCompletedPdfsAndReportsTheirNames() => Sta(async () =>
    {
        using var f = new Fixture();
        var destination = Directory.CreateDirectory(Path.Combine(f.Folder, "resultado")).FullName;
        var picker = new MergeDestination { Output = "", Folder = destination };
        var pipeline = new StopDuringSecondFile();
        using var model = new CreatePdfViewModel(pipeline, picker) { SeparateFiles = true };
        model.AddFiles([f.Source, f.Source]);
        var run = model.CreateCommand.ExecuteAsync(null);
        await pipeline.Second.Task.WaitAsync(TimeSpan.FromSeconds(25));
        model.CancelCommand.Execute(null);
        await run;
        Assert.Contains("Cancelado", model.StatusText);
        Assert.Contains("1 de 2", model.StatusText);
        var output = Assert.Single(Directory.GetFiles(destination));
        Assert.Contains(output, model.Report);
        using var saved = PdfDocument.Open(output);
        Assert.True(saved.NumberOfPages > 0);
    });

    private sealed class PendingCombinePreview : IMergePipeline
    {
        public TaskCompletionSource<string> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;
        public async Task<MergeReport> RunAsync(IReadOnlyList<MergeItem> items, string outputPath, MergeOptions options,
            IProgress<MergeProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            await File.WriteAllTextAsync(outputPath, "temporário", cancellationToken);
            Started.TrySetResult(outputPath);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public Task ClosingTheCombineGridCancelsAThumbnailAndClearsItsTemporaryDocument() => Sta(async () =>
    {
        using var f = new Fixture();
        string source = Path.Combine(f.Folder, "entrada.rtf");
        File.WriteAllText(source, "original");
        var pending = new PendingCombinePreview();
        var picker = new MergeDestination { Output = Path.Combine(f.Folder, "final.pdf") };
        var model = new CreatePdfViewModel(pending, picker);
        model.AddFiles([source, source]);
        var window = new CreatePdfWindow(model) { Left = -16000, ShowInTaskbar = false };
        window.Show();
        string staged;
        try { staged = await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { window.Close(); }
        await window.MergePanel.FinishPreviewsAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, pending.Calls);
        Assert.False(Directory.Exists(Path.GetDirectoryName(staged)));
        Assert.False(File.Exists(picker.Output));
        Assert.Equal("original", File.ReadAllText(source));
    });
}
