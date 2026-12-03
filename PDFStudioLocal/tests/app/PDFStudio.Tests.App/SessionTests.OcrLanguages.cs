using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.Core.Editing;
using PDFStudio.App;
using PDFStudio.OCR;
using PDFStudio.Rendering;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(-17)]
    [InlineData(19)]
    [InlineData(-6)]
    [InlineData(8)]
    [InlineData(90)]
    [InlineData(-90)]
    public Task SearchOnAnInclinedScanFollowsThePrintedBaselineAfterSaving(int angle) => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(360, 180);
        using var scan = new SKBitmap(720, 360);
        using var canvas = new SKCanvas(scan);
        canvas.Clear(SKColors.White);
        using var face = SKTypeface.FromFamilyName("Arial");
        using var font = new SKFont(face, 54);
        using var ink = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        bool sideways = Math.Abs(angle) == 90;
        var anchor = sideways ? new SKPoint(260, angle > 0 ? 24 : 334) : new SKPoint(145, 165);
        canvas.Translate(anchor.X, anchor.Y);
        canvas.RotateDegrees(angle);
        canvas.DrawText("CONTRATO", 0, 0, SKTextAlign.Left, font, ink);
        using var png = scan.Encode(SKEncodedImageFormat.Png, 100);
        page.AddPng(png.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(0, 0, 360, 180));
        File.WriteAllBytes(f.Source, builder.Build());
        await f.Open();
        var treatment = sideways || Math.Abs(angle) <= 15
            ? PDFStudio.Imaging.PreprocessProfile.Scanner : PDFStudio.Imaging.PreprocessProfile.Original;
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        await f.Vm.RecognizePagesAsync((_, _) => new(new[] { 1 }, f.Vm.OcrLanguage, true, Treatment: treatment),
            (recognized, raster) => dispatcher.Invoke(() =>
            {
                var review = new OcrReviewWindow(recognized, raster);
                try
                {
                    var preview = Assert.IsAssignableFrom<BitmapSource>(review.Scan.Source);
                    Assert.True(preview.PixelWidth > preview.PixelHeight * 3, "O trecho precisa aparecer na direção de leitura.");
                    Assert.Equal("CONTRATO", review.Replacement.Text.Trim());
                    return review.Corrections;
                }
                finally { review.Close(); }
            }));
        Assert.True(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var output = Path.Combine(f.Folder, "busca.pdf");
        f.Dialogs.Destination = output;
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        using var doc = PdfDocument.Open(output);
        var letters = doc.GetPage(1).Letters.Where(l => l.RenderingMode == UglyToad.PdfPig.Core.TextRenderingMode.Neither).ToArray();
        Assert.Equal("CONTRATO", string.Concat(letters.Select(l => l.Value)).Trim());
        var start = letters.First().StartBaseLine;
        var end = letters.Last().EndBaseLine;
        double tilt = Math.Atan2(end.Y - start.Y, end.X - start.X) * 180 / Math.PI;
        Assert.InRange(tilt, -angle - 3, -angle + 3);
        Assert.InRange(start.X, anchor.X / 2 - 8, anchor.X / 2 + 8);
        Assert.InRange(start.Y, 180 - anchor.Y / 2 - 8, 180 - anchor.Y / 2 + 8);
        Assert.InRange(letters[0].PointSize, 14, 35);
        using var extractor = new PDFStudio.Analysis.PdfPigTextExtractor(output);
        Assert.Contains(extractor.Extract(0).Words, w => w.Text == "CONTRATO");
        using var original = f.Service.Open(f.Source);
        using var saved = f.Service.Open(output);
        using var before = original.RenderPage(0, 2);
        using var after = saved.RenderPage(0, 2);
        Assert.Equal(before.Bytes, after.Bytes);
    });

    [Fact]
    public Task PreprocessingPreviewsTheSelectedPageAndPendingRedactionsAndKeepsTheConfirmedProfile() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Courier);
        builder.AddPage(180, 100).AddText("CAPA", 18, new(25, 55), font);
        var page = builder.AddPage(225, 140);
        page.AddText("CONTA-6921", 15, new(30, 72), font);
        page.SetTextAndFillColor((byte)255, (byte)0, (byte)0);
        page.DrawRectangle(new(130, 30), 50, 35, 0, true);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        vm.Viewer!.GoToPage(2);
        vm.SelectedRedactionPreset = PDFStudio.Core.Redaction.RedactionPreset.Custom;
        vm.RedactionSearchText = "CONTA-6921";
        vm.RedactSensitiveDataCommand.Execute(null);
        Assert.True(vm.HasUnsavedEdits, vm.StatusText);
        bool inspected = false;
        await vm.ConfigureOcrPreprocessingAsync((source, profile) =>
        {
            Assert.Equal(PDFStudio.Imaging.PreprocessProfile.Original, profile);
            Assert.Equal(450, source.Width);
            Assert.Equal(280, source.Height);
            var window = new ImagePreprocessWindow(source, profile) { Width = 335, Height = 270 };
            Exception? previewError = null;
            async Task CheckPreview()
            {
                var panel = window.ViewModel;
                panel.SelectedProfile = panel.Profiles.Single(p => p.Value == PDFStudio.Imaging.PreprocessProfile.Scanner);
                var until = DateTime.UtcNow.AddSeconds(20);
                while (panel.IsBusy && DateTime.UtcNow < until) await Task.Delay(25);
                Assert.Null(panel.ErrorMessage);
                var before = new FormatConvertedBitmap(panel.BeforeImage, PixelFormats.Bgra32, null, 0);
                var after = new FormatConvertedBitmap(panel.AfterImage, PixelFormats.Bgra32, null, 0);
                byte[] Pixel(BitmapSource frame, int x, int y)
                {
                    byte[] value = new byte[4];
                    frame.CopyPixels(new Int32Rect(x, y, 1, 1), value, 4, 0);
                    return value;
                }
                Assert.Equal(new byte[] { 0, 0, 0, 255 }, Pixel(before, 90, 124));
                byte[] patch = Pixel(before, 309, 183);
                Assert.True(patch[2] > 235 && patch[1] < 20);
                Assert.True(after.PixelWidth > 0 && after.PixelHeight > 0);
                var converted = Pixel(after, after.PixelWidth / 2, after.PixelHeight / 2);
                Assert.Equal(converted[0], converted[2]);
                inspected = true;
                Descendants<Button>(window).Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            window.Loaded += async (_, _) =>
            {
                try { await CheckPreview(); }
                catch (Exception ex) { previewError = ex; window.DialogResult = false; }
            };
            Assert.True(window.ShowDialog() == true, previewError?.ToString());
            return window.ViewModel.SelectedProfile!.Value;
        });
        Assert.True(inspected, f.Dialogs.LastMessage ?? vm.StatusText);
        int reopened = 0;
        for (int i = 0; i < 2; i++) await vm.ConfigureOcrPreprocessingAsync((_, profile) =>
        {
            Assert.Equal(PDFStudio.Imaging.PreprocessProfile.Scanner, profile);
            reopened++;
            return null;
        });
        Assert.Equal(2, reopened);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.True(vm.HasUnsavedEdits);
    });

    [Fact]
    public Task ReviewingOcrCorrectsSearchTextAndCanCancelAfterAConfirmedPage() => Sta(async () =>
    {
        using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        using var face = SKTypeface.FromFamilyName("Arial");
        using var font = new SKFont(face, 48);
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        foreach (var word in new[] { "ALFA", "BETA" })
        {
            var page = pdf.AddPage(250, 120);
            using var image = new SKBitmap(500, 240);
            using var canvas = new SKCanvas(image);
            canvas.Clear(SKColors.White);
            canvas.DrawText(word, 35, 78, SKTextAlign.Left, font, paint);
            canvas.DrawText("TOTAL", 40, 185, SKTextAlign.Left, font, paint);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            page.AddPng(png.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(0, 0, 250, 120));
        }
        byte[] original = pdf.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        bool cancel = true;
        int reviews = 0;
        async Task Review() => await f.Vm.RecognizePagesAsync((count, current) =>
            {
                var options = new OcrPagesWindow(count, current, f.Vm.OcrLanguage);
                Assert.Equal(300, options.Resolution.SelectedItem);
                Assert.Equal(PDFStudio.Imaging.PreprocessProfile.Original, options.Treatment.SelectedValue);
                var treatment = cancel ? PDFStudio.Imaging.PreprocessProfile.Original : PDFStudio.Imaging.PreprocessProfile.Scanner;
                options.Treatment.SelectedValue = treatment;
                options.Resolution.SelectedItem = cancel ? 300 : 150;
                options.Range.Text = "1-2";
                options.Loaded += (_, _) => Descendants<Button>(options).Single(b => b.IsDefault)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(options.ShowDialog());
                Assert.Equal(treatment, options.Selection!.Treatment);
                return options.Selection;
            },
            (page, raster) => dispatcher.Invoke(() =>
            {
                reviews++;
                Assert.Equal(cancel ? 1042 : 521, raster.Width);
                Assert.Equal(cancel ? 500 : 250, raster.Height);
                var window = new OcrReviewWindow(page, raster);
                bool accepted = !(cancel && page.PageIndex == 1);
                window.Loaded += (_, _) =>
                {
                    Assert.Equal(2, window.Lines.Items.Count);
                    var lines = page.Objects.OrderBy(o => o.Confidence).ToArray();
                    for (int i = 0; i < lines.Length; i++)
                    {
                        window.Lines.SelectedIndex = i;
                        Assert.Equal(lines[i].Text, window.Replacement.Text);
                        var snapshot = Assert.IsAssignableFrom<BitmapSource>(window.Scan.Source);
                        Assert.InRange(snapshot.PixelWidth, 10, raster.Width - 1);
                        var pixels = new byte[snapshot.PixelWidth * snapshot.PixelHeight * 4];
                        snapshot.CopyPixels(pixels, snapshot.PixelWidth * 4, 0);
                        Assert.Contains(pixels.Where((_, index) => index % 4 == 0), value => value < 50);
                        window.Replacement.Text = lines[i].Text.Contains("TOTAL", StringComparison.OrdinalIgnoreCase)
                            ? "" : page.PageIndex == 0 ? "ALPHA" : "Café";
                    }
                    if (accepted) window.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else window.DialogResult = false;
                };
                return window.ShowDialog() == true ? window.Corrections : null;
            }));
        await Review();
        Assert.Equal(2, reviews);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        cancel = false;
        await Review();
        Assert.Equal(4, reviews);
        Assert.True(f.Vm.HasUnsavedEdits);
        var saved = Path.Combine(f.Folder, "revisado.pdf");
        f.Dialogs.Destination = saved;
        await f.Vm.SaveAsCommand.ExecuteAsync(null);
        using var parsed = PdfDocument.Open(saved);
        using var before = f.Service.Open(f.Source);
        using var after = f.Service.Open(saved);
        for (int n = 1; n <= 2; n++)
        {
            Assert.Equal(n == 1 ? "ALPHA" : "Café", parsed.GetPage(n).Text.Trim());
            using var a = before.RenderPage(n - 1, 1);
            using var b = after.RenderPage(n - 1, 1);
            Assert.Equal(a.Bytes, b.Bytes);
        }
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task RecognizingSelectedScansSkipsTheOtherPagesAndCanBeCancelledOrUndone() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var native = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        using var type = SKTypeface.FromFamilyName("Arial");
        using var font = new SKFont(type, 52);
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        foreach (string word in new[] { "ALPHA", "BRAVO", "CHARLIE", "DELTA" })
        {
            var page = builder.AddPage(300, 110);
            page.AddText("CABECALHO", 15, new(10, 85), native);
            using var image = new SKBitmap(540, 120);
            using var canvas = new SKCanvas(image);
            canvas.Clear(SKColors.White);
            canvas.DrawText(word, 30, 76, SKTextAlign.Left, font, paint);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            page.AddPng(png.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(12, 5, 282, 65));
        }
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        f.Vm.Viewer!.GoToPage(2);
        var selected = PDFStudio.Core.Split.PageRangeParser.Parse("2-3, 2", 4).Pages;
        var language = f.Vm.OcrLanguage;
        await f.Vm.RecognizePagesAsync((count, current) =>
        {
            var dialog = new OcrPagesWindow(count, current, language);
            Assert.True(dialog.SkipTextPages.IsChecked);
            dialog.Range.Text = "1-4";
            dialog.Loaded += (_, _) => Descendants<Button>(dialog).Single(b => b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialog.ShowDialog());
            return dialog.Selection;
        });
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        var job = f.Vm.RecognizePagesAsync((count, current) =>
        {
            Assert.Equal(4, count);
            Assert.Equal(2, current);
            return new(selected, language, false);
        });
        Assert.True(f.Vm.OcrCancelCommand.CanExecute(null));
        f.Vm.OcrCancelCommand.Execute(null);
        await job;
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.False(f.Vm.IsOcrEmAndamento);
        await f.Vm.RecognizePagesAsync((_, _) => new(selected, language, false));
        Assert.True(f.Vm.NextUndoDescription == "Reconhecer texto em páginas", f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using (var pdf = PdfDocument.Open(f.Source))
        {
            using var before = PdfDocument.Open(original);
            var beforePath = Path.Combine(f.Folder, "antes-do-ocr.pdf");
            File.WriteAllBytes(beforePath, original);
            using var beforeRaster = new PdfiumDocumentService().Open(beforePath);
            using var afterRaster = new PdfiumDocumentService().Open(f.Source);
            Assert.Equal("CABECALHO", pdf.GetPage(1).Text);
            Assert.Equal("CABECALHO", pdf.GetPage(4).Text);
            foreach (var (p, word) in new[] { (2, "BRAVO"), (3, "CHARLIE") })
            {
                var page = pdf.GetPage(p);
                Assert.Equal(before.GetPage(p).GetImages().Single().RawMemory.ToArray(), page.GetImages().Single().RawMemory.ToArray());
                using var originalPage = beforeRaster.RenderPage(p - 1, 1);
                using var savedPage = afterRaster.RenderPage(p - 1, 1);
                Assert.True(originalPage.GetPixelSpan().SequenceEqual(savedPage.GetPixelSpan()));
                Assert.Equal(word, string.Concat(page.Letters.Where(l => l.RenderingMode == UglyToad.PdfPig.Core.TextRenderingMode.Neither).Select(l => l.Value)).Trim());
                Assert.Contains("CABECALHO", page.Text);
            }
        }
        var saved = File.ReadAllBytes(f.Source);
        await f.Vm.RecognizePagesAsync((_, _) => new(selected, language, false));
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(saved, File.ReadAllBytes(f.Source));

    });

    [Fact]
    public Task LanguageSelectionRecognizesScansAndUnicodeSearchSurvivesReOcr() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        using var typeface = SKTypeface.FromFamilyName("Arial");
        using var font = new SKFont(typeface, 44);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        foreach (var (language, text) in new[] { ("el", "Ελληνικό κείμενο"), ("eslav", "Русский текст") })
        {
            f.Vm.OcrLanguage = f.Vm.OcrLanguages.Single(m => m.Id == language);
            using var bitmap = new SKBitmap(540, 105);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawText(text, 32, 70, SKTextAlign.Left, font, paint);
            }
            var result = await Task.Run(() => f.Vm.RecognizePublishedPixels(bitmap, 0, default));
            Assert.Contains(text, string.Join(" ", result.Objects.Select(o => o.Text)));
        }
        f.Vm.OcrLanguage = f.Vm.OcrLanguages.Single(m => m.Id == "arabic");
        const string arabic = "مرحبا بالعالم";
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 520, 100));
            var words = new FormattedText(arabic, CultureInfo.GetCultureInfo("ar"), FlowDirection.RightToLeft,
                new Typeface("Arial"), 40, Brushes.Black, 1);
            drawing.DrawText(words, new Point(485, 12));
        }
        var pixels = new RenderTargetBitmap(520, 100, 96, 96, PixelFormats.Pbgra32);
        pixels.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(pixels));
        using var encoded = new MemoryStream();
        png.Save(encoded);
        using var scan = SKBitmap.Decode(encoded.ToArray());
        var rtl = await Task.Run(() => f.Vm.RecognizePublishedPixels(scan, 0, default));
        Assert.Contains(arabic, string.Join(" ", rtl.Objects.Select(o => o.Text)));
        Assert.Equal("مرحبا AB-12.50 بالعالم", CtcDecoder.ArabicReadingOrder("ملاعلاب AB-12.50 ابحرم"));
        const string allScripts = "€ Ελληνικά Русский 東京 한글 😀";
        var writer = new IncrementalPatchWriter();
        var revised = Path.Combine(f.Folder, "ocr.pdf");
        var corrected = Path.Combine(f.Folder, "ocr-revisto.pdf");
        writer.ApplySearchableLayer(f.Source, revised, [new(0, [new(40, 200, 250, 15, allScripts)])]);
        writer.ApplyScannedEdit(revised, corrected, [new(0, [], [new(40, 200, 250, 15, "ערבית عَرَبِيّ 😀")])]);
        using (var pdf = PdfDocument.Open(revised)) Assert.Contains(allScripts, pdf.GetPage(1).Text);
        using (var pdf = PdfDocument.Open(corrected))
        {
            Assert.Contains("ערבית عَرَبِيّ 😀", pdf.GetPage(1).Text);
            Assert.DoesNotContain("東京", pdf.GetPage(1).Text);
        }
        using var original = new PdfiumDocumentService().Open(f.Source);
        using var changed = new PdfiumDocumentService().Open(corrected);
        using var before = original.RenderPage(0, 1);
        using var after = changed.RenderPage(0, 1);
        Assert.True(before.GetPixelSpan().SequenceEqual(after.GetPixelSpan()));
    });
}
