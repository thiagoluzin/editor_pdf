using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Core.Editing;
using PDFStudio.Imaging;
using PDFStudio.Rendering;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(PreprocessProfile.PaperBackground)]
    [InlineData(PreprocessProfile.IsolatedSpecks)]
    [InlineData(PreprocessProfile.PrintedHalftone)]
    [InlineData(PreprocessProfile.EdgeShadows)]
    [InlineData(PreprocessProfile.TextHalos)]
    public Task CleaningSelectedScanPreservesTextAndSharedImageOnOtherPages(PreprocessProfile profile) => Sta(async () =>
    {
        using var f = new Fixture();
        const int width = 480, height = 160;
        using var scan = new SKBitmap(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                byte shade = (byte)(145 + 90 * x / width);
                if (profile == PreprocessProfile.EdgeShadows)
                    shade = (byte)(224 - Math.Max(Math.Max(0, (32 - x) * 6), Math.Max((17 - width + 1 + x) * 8,
                        Math.Max((14 - y) * 10, (16 - height + 1 + y) * 9))));
                if (x is >= 325 and < 450 && y is >= 95 and < 145)
                    shade = (byte)((x + y) % 2 == 0 ? 135 : 215);
                scan.SetPixel(x, y, profile == PreprocessProfile.PaperBackground
                    ? new SKColor((byte)(shade + 15), (byte)(shade + 8), shade) : new SKColor(shade, shade, shade));
            }
        scan.SetPixel(28, 125, SKColors.Black);
        if (profile == PreprocessProfile.TextHalos)
        {
            for (int x = 128; x <= 198; x++)
                for (int y = 114; y <= 124; y++)
                {
                    int distance = Math.Abs(y - 119);
                    var color = distance <= 2 ? new SKColor(18, 24, 40) :
                        y < 119 ? new SKColor(221, 221, 221) : new SKColor(130, 130, 130);
                    scan.SetPixel(x, y, color);
                }
            scan.SetPixel(148, 115, new SKColor(130, 160, 210));
        }
        for (int y = 100; y < 120; y++)
            for (int x = 267; x < 289; x++) scan.SetPixel(x, y, new SKColor(0, 255, 0, 128));
        using (var canvas = new SKCanvas(scan))
        using (var face = SKTypeface.FromFamilyName("Arial"))
        using (var font = new SKFont(face, 48))
        using (var paint = new SKPaint { Color = new SKColor(12, 26, 85), IsAntialias = true })
        {
            canvas.DrawText("CONTRATO", 48, 77, SKTextAlign.Left, font, paint);
            canvas.DrawRect(65, 108, 16, 16, paint);
            canvas.DrawRect(69, 104, 3, 2, paint); // Detached ink next to the stamp.
        }
        var pdf = SharedScanDocument(scan);
        File.WriteAllBytes(f.Source, pdf);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var page = viewer.GetPageModel(0)!;
        var original = Assert.Single(page.ImageObjects);
        Assert.Equal(original.XObjectObjectNumber, Assert.Single(viewer.GetPageModel(1)!.ImageObjects).XObjectObjectNumber);
        viewer.SetZoom(1);
        var box = original.BoundingBox;
        if (profile == PreprocessProfile.PrintedHalftone)
        {
            viewer.IsEditMode = true;
            Assert.Same(original, viewer.SelectImageAt(0, box.CenterX, page.HeightPt - box.CenterY));
        }
        else Assert.Null(viewer.SelectedImage);
        await f.Vm.CleanScanImageAsync(_ => null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.CleanScanImageAsync(source =>
        {
            var dialog = new ImagePreprocessWindow(source, profile, cleanupOnly: true)
                { Left = -18000, ShowInTaskbar = false, Width = 510, Height = 370 };
            bool synced = false;
            dialog.Loaded += async (_, _) =>
            {
                try
                {
                    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    while (dialog.ViewModel.IsBusy) await Task.Delay(15, wait.Token);
                    var panel = Descendants<PDFStudio.UI.Viewing.ImagePreprocessPanel>(dialog).Single();
                    var actualSize = (CheckBox)panel.FindName("ActualPixels");
                    var before = (ScrollViewer)panel.FindName("BeforeScroll");
                    var after = (ScrollViewer)panel.FindName("AfterScroll");
                    actualSize.IsChecked = true;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    before.ScrollToHorizontalOffset(100);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    synced = Math.Abs(before.HorizontalOffset - 100) < 1 && Math.Abs(before.HorizontalOffset - after.HorizontalOffset) < 1;
                    if (dialog.ApplyButton.IsEnabled) dialog.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            };
            Assert.True(dialog.ShowDialog(), dialog.ViewModel.ErrorMessage);
            Assert.True(synced, "A comparação em tamanho real deve acompanhar a rolagem da imagem original.");
            return dialog.ViewModel.AfterImage;
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal(pdf, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Null(original.Replacement);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        Assert.NotNull(original.Replacement);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var result = PdfiumDocumentService.ReadImagePixels(f.Source, 1, 0);
        using var neighbour = PdfiumDocumentService.ReadImagePixels(f.Source, 2, 0);
        Assert.Equal((width, height), (result.Width, result.Height));
        Assert.Equal((byte)128, result.GetPixel(277, 110).Alpha);
        Assert.Equal(scan.Pixels, neighbour.Pixels);
        Assert.Equal(box, Assert.Single(new PdfAnalyzer().Analyze(f.Source).Pages[0].ImageObjects).BoundingBox);
        using (var saved = PdfDocument.Open(f.Source)) Assert.Equal("Rodape", saved.GetPage(1).Text);
        SKColor ink = result.GetPixel(73, 116);
        Assert.True(ink.Blue > ink.Red + 38 && ink.Red < 45, ink.ToString());
        switch (profile)
        {
            case PreprocessProfile.PaperBackground:
                foreach (int x in new[] { 20, 280 })
                {
                    var paper = result.GetPixel(x, 92);
                    Assert.True(Math.Min(paper.Red, Math.Min(paper.Green, paper.Blue)) >= 246, paper.ToString());
                }
                break;
            case PreprocessProfile.IsolatedSpecks:
                Assert.InRange(result.GetPixel(28, 125).Red, (byte)145, (byte)155);
                Assert.Equal(scan.GetPixel(70, 104), result.GetPixel(70, 104));
                break;
            case PreprocessProfile.PrintedHalftone:
                Assert.InRange(Math.Abs(result.GetPixel(380, 124).Red - result.GetPixel(381, 124).Red), 0, 8);
                Assert.InRange(result.GetPixel(380, 124).Red, (byte)165, (byte)185);
                break;
            case PreprocessProfile.EdgeShadows:
                foreach (var (x, y) in new[] { (2, 75), (475, 89), (200, 2), (225, 155), (2, 2) })
                    Assert.InRange(result.GetPixel(x, y).Red, (byte)220, (byte)228);
                Assert.Equal(scan.GetPixel(70, 104), result.GetPixel(70, 104));
                break;
            case PreprocessProfile.TextHalos:
                int background = scan.GetPixel(160, 98).Red;
                Assert.InRange(Math.Abs(result.GetPixel(160, 115).Red - background), 0, 3);
                Assert.InRange(Math.Abs(result.GetPixel(160, 123).Red - background), 0, 3);
                foreach (var (x, y) in new[] { (160, 119), (148, 115), (70, 104), (380, 124) })
                    Assert.Equal(scan.GetPixel(x, y), result.GetPixel(x, y));
                break;
        }
        await f.Vm.RecognizePagesAsync((_, _) => new([1], f.Vm.OcrLanguage, false, Treatment: profile), null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var searchable = PdfDocument.Open(f.Source);
        Assert.Contains("CONTRATO", searchable.GetPage(1).Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Rodape", searchable.GetPage(2).Text);
    });

    private static byte[] SharedScanDocument(SKBitmap scan)
    {
        using var png = scan.Encode(SKEncodedImageFormat.Png, 100);
        var pixels = ImageStreamBuilder.BuildFromBytes(png.ToArray(), "Digitalização.png");
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "q 240 0 0 80 10 22 cm /Scan Do Q BT /F1 9 Tf 10 7 Td (Rodape) Tj ET";
        return PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 260 115] /Resources 5 0 R /Contents 6 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 260 115] /Resources 5 0 R /Contents 6 0 R >>")),
            (5,B("<< /XObject << /Scan 7 0 R >> /Font << /F1 8 0 R >> >>")),
            (6,B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (7,[..B($"<< /Type /XObject /Subtype /Image /Width {scan.Width} /Height {scan.Height} /ColorSpace /DeviceRGB /SMask 9 0 R /BitsPerComponent 8 /Filter /FlateDecode /Length {pixels.Data.Length} >>\nstream\n"),..pixels.Data,..B("\nendstream")]),
            (8,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (9,[..B($"<< /Type /XObject /Subtype /Image /Width {scan.Width} /Height {scan.Height} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode /Length {pixels.CompressedAlpha!.Length} >>\nstream\n"),..pixels.CompressedAlpha,..B("\nendstream")])]);
    }
}
