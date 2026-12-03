using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using PDFStudio.App;
using PDFStudio.Analysis;
using PDFStudio.Core.Compare;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ComparingScansReadsThePixelsAndExportsTheRecognizedChangesWithoutAddingTextToTheOriginals() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] Scan(string text)
        {
            using var bitmap = new SkiaSharp.SKBitmap(900, 240);
            using var canvas = new SkiaSharp.SKCanvas(bitmap);
            canvas.Clear(SkiaSharp.SKColors.White);
            using var face = SkiaSharp.SKTypeface.FromFamilyName("Arial");
            using var font = new SkiaSharp.SKFont(face, 64);
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = true };
            canvas.DrawText(text, 50, 145, SkiaSharp.SKTextAlign.Left, font, paint);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            var doc = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            doc.AddPage(300, 80).AddPng(png.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(0, 0, 300, 80));
            return doc.Build();
        }
        var old = Scan("TOTAL 1200");
        var updated = Scan("TOTAL 9800");
        File.WriteAllBytes(f.Source, old);
        File.WriteAllBytes(f.Other, updated);
        await f.Open();
        using (var original = UglyToad.PdfPig.PdfDocument.Open(f.Source)) Assert.Empty(original.GetPage(1).Text);
        DocumentCompareReport? report = null;
        f.Vm.ComparisonReady += (_, _, _, value) => report = value;
        await f.Vm.CompareAgainstPathAsync(f.Other, (_, _, _, _) => throw new Exception("Seleção após cancelar"),
            new CancellationToken(canceled: true));
        Assert.Null(report);
        Assert.Contains("cancelada", f.Vm.CompareSummaryText);
        await f.Vm.CompareAgainstPathAsync(f.Other, (left, l, right, r) =>
        {
            var picker = new ComparisonPagesWindow(left, l, right, r) { Left = -16000, ShowInTaskbar = false };
            picker.Loaded += (_, _) =>
            {
                picker.Scanned.IsChecked = true;
                Assert.True(picker.RecognitionLanguage.IsEnabled);
                picker.CompareButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            Assert.True(picker.ShowDialog());
            return picker.Selection;
        });
        Assert.True(report is not null, f.Vm.CompareSummaryText);
        var page = Assert.Single(report.Pages);
        Assert.Contains(page.RemovedLines, line => line.Contains("1200"));
        Assert.Contains(page.AddedLines, line => line.Contains("9800"));
        var window = new ComparisonWindow(f.Source, f.Source, f.Other, report) { Left=-16000,ShowInTaskbar=false };
        try
        {
            window.Show();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!window.Page.IsEnabled || window.CurrentImage.Source==null) await Task.Delay(15,timeout.Token);
            Assert.Contains("1200",window.Details.Text);
            window.TextChanges.IsChecked=false;
            window.TextChanges.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Assert.DoesNotContain("1200",window.Details.Text);
            Assert.DoesNotContain("9800",window.Details.Text);
            var hidden=(BitmapSource)window.CurrentImage.Source;
            window.TextChanges.IsChecked=true;
            window.TextChanges.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            var marked=(BitmapSource)window.CurrentImage.Source;
            var off=new int[hidden.PixelWidth*hidden.PixelHeight]; var on=new int[off.Length];
            hidden.CopyPixels(off,hidden.PixelWidth*4,0); marked.CopyPixels(on,marked.PixelWidth*4,0);
            Assert.True(off.Where((value,i) => value!=on[i]).Take(20).Count()==20);
            var destination = Path.Combine(f.Folder, "revisao.pdf");
            await window.SaveReportAsync(destination);
            using var saved = UglyToad.PdfPig.PdfDocument.Open(destination);
            string text = string.Join(" ", saved.GetPages().Select(p => p.Text));
            Assert.Contains("OCR local", text);
            Assert.Contains("1200", text);
            Assert.Contains("9800", text);
        }
        finally { window.Close(); }
        Assert.Equal(old, File.ReadAllBytes(f.Source));
        Assert.Equal(updated, File.ReadAllBytes(f.Other));
        Assert.False(f.Vm.HasUnsavedEdits);
    }, TimeSpan.FromMinutes(2));

    [Fact]
    public Task ComparingIndependentPageRangesKeepsOriginalPageNumbersInPreviewsAndReports() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] Make(params string[] lines)
        {
            var doc = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var font = doc.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
            foreach (var line in lines) doc.AddPage(220, 180).AddText(line, 12, new(10, 120), font);
            return doc.Build();
        }
        var source = Make("FORA A", "Igual", "OUTRA A", "Anterior");
        var other = Make("Igual", "FORA B", "Corrigido", "Extra", "OUTRA B");
        File.WriteAllBytes(f.Source, source);
        File.WriteAllBytes(f.Other, other);
        await f.Open();
        DocumentCompareReport? report = null;
        f.Vm.ComparisonReady += (_, _, _, result) => report = result;
        await f.Vm.CompareAgainstPathAsync(f.Other, (_, _, _, _) => null);
        Assert.Null(report);
        await f.Vm.CompareAgainstPathAsync(f.Other, (left, l, right, r) =>
        {
            Assert.Equal(4, l);
            Assert.Equal(5, r);
            var choose = new ComparisonPagesWindow(left, l, right, r) { Left = -16000, Top = -16000, ShowInTaskbar = false };
            choose.Loaded += (_, _) =>
            {
                choose.CurrentRange.Text = "2,9";
                Assert.False(choose.CompareButton.IsEnabled);
                choose.CurrentRange.Text = "4,2";
                choose.OtherRange.Text = "1,3-4";
                Assert.True(choose.CompareButton.IsEnabled);
                Assert.Contains("sem par", choose.Feedback.Text);
                choose.CompareButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            Assert.True(choose.ShowDialog());
            return choose.Selection;
        });
        Assert.NotNull(report);
        Assert.Equal(4, f.Vm.Viewer!.CurrentPage);
        Assert.Equal(new int?[] { 2, 4, null }, report.Pages.Select(p => p.CurrentPage));
        Assert.Equal(new int?[] { 1, 3, 4 }, report.Pages.Select(p => p.OtherPage));
        Assert.False(report.Pages[0].HasChanges);
        Assert.Equal(2, report.ChangedPageCount);
        Assert.Equal("Página adicionada", report.Pages[^1].OtherChange);
        var window = new ComparisonWindow(f.Source, f.Source, f.Other, report) { Left = -16000, Top = -16000, ShowInTaskbar = false };
        window.Show();
        try
        {
            async Task WaitForPair()
            {
                var until = DateTime.UtcNow.AddSeconds(15);
                while (!window.Page.IsEnabled && DateTime.UtcNow < until) await Task.Delay(20);
                Assert.True(window.Page.IsEnabled);
            }
            await WaitForPair();
            Assert.Equal(report.Pages[1], window.Page.SelectedItem);
            Assert.Contains("Anterior", window.Details.Text);
            Assert.Contains("Corrigido", window.Details.Text);
            Assert.NotNull(window.CurrentImage.Source);
            Assert.NotNull(window.OtherImage.Source);
            window.Page.SelectedIndex = 1;
            await WaitForPair();
            Assert.Null(window.CurrentImage.Source);
            Assert.NotNull(window.OtherImage.Source);
            Assert.Contains("Extra", window.Details.Text);
            foreach (string ext in new[] { ".pdf", ".txt" })
            {
                string path = Path.Combine(f.Folder, "comparadas" + ext);
                await window.SaveReportAsync(path);
                string contents;
                if (ext == ".pdf")
                {
                    using var saved = UglyToad.PdfPig.PdfDocument.Open(path);
                    contents = string.Join(" ", saved.GetPages().Select(p => p.Text));
                }
                else contents = File.ReadAllText(path);
                Assert.Contains(report.Pages[1].PageLabel, contents);
                Assert.Contains("Anterior", contents);
                Assert.Contains("Corrigido", contents);
                Assert.Contains("Extra", contents);
                Assert.DoesNotContain("FORA", contents);
                Assert.DoesNotContain("OUTRA", contents);
            }
        }
        finally { window.Close(); }
        var shifted = DocumentCompareEngine.CompareRawFiles(f.Source, f.Source, new("2", "4"));
        Assert.True(Assert.Single(shifted.Pages).HasChanges);
        Assert.Equal(source, File.ReadAllBytes(f.Source));
        Assert.Equal(other, File.ReadAllBytes(f.Other));
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task CompareShowsPendingTypingAndHighlightsTheChangedPixels() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/mixed-form-move.pdf"), f.Source, true);
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var text = page.TextObjects.First(t => t.OriginalText == "AB");
        var quad = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
        viewer.BeginInlineEdit(0, quad.Average(p => p.X), quad.Average(p => p.Y));
        Assert.IsType<InlineTextEdit>(viewer.TextDraft).Text = "BA";
        DocumentCompareReport? result = null;
        string? transient = null;
        f.Vm.ComparisonReady += (current, _, other, report) =>
        {
            result = report;
            transient = current;
            Assert.Equal(f.Source, other);
            File.Copy(current, f.Other, true);
        };
        await f.Vm.CompareAgainstPathAsync(f.Source);
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.NotEqual(f.Source, transient);
        Assert.False(File.Exists(transient));
        Assert.True(result is not null, f.Vm.CompareSummaryText + " " + viewer.EditMessage + " " + f.Vm.StatusText);
        Assert.Equal(1, result.ChangedPageCount);
        Assert.Contains("BA", result.Summary);
        var window = new ComparisonWindow(f.Other, f.Source, f.Source, result) { Left = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            var image = Assert.IsType<Image>(window.FindName("CurrentImage"));
            var until = DateTime.UtcNow.AddSeconds(20);
            while (image.Source is null && DateTime.UtcNow < until) await Task.Delay(30);
            static byte[] Pixels(BitmapSource picture)
            {
                var data = new byte[picture.PixelWidth * picture.PixelHeight * 4];
                picture.CopyPixels(data, picture.PixelWidth * 4, 0);
                return data;
            }
            var colored = Pixels(Assert.IsAssignableFrom<BitmapSource>(image.Source));
            var toggle = Assert.IsType<CheckBox>(window.FindName("Highlight"));
            toggle.IsChecked = false;
            toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var plain = Pixels(Assert.IsAssignableFrom<BitmapSource>(image.Source));
            var changed = colored.Zip(plain, (a,b) => a != b).Count(different => different);
            Assert.InRange(changed, 25, plain.Length / 20);
            window.Width = 820;
            window.Height = 410;
            ((ComboBox)window.FindName("Zoom")).SelectedIndex = 3;
            window.UpdateLayout();
            var left = (ScrollViewer)window.FindName("CurrentScroll");
            var right = (ScrollViewer)window.FindName("OtherScroll");
            Assert.True(left.ScrollableHeight > 30 && left.ScrollableWidth > 30);
            left.ScrollToVerticalOffset(30);
            left.ScrollToHorizontalOffset(24);
            window.UpdateLayout();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(30, right.VerticalOffset, 1);
            Assert.Equal(24, right.HorizontalOffset, 1);
            right.ScrollToVerticalOffset(9);
            window.UpdateLayout();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(9, left.VerticalOffset, 1);
            var output = Path.Combine(f.Folder, "relatório.pdf");
            await window.SaveReportAsync(output);
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(output);
            var exported = string.Join(" ", pdf.GetPages().Select(p => p.Text));
            Assert.Contains("Página 1", exported);
            Assert.Contains("BA", exported);
            Assert.Contains("AB", exported);
            Assert.Contains("Documento atual", exported);
            await Assert.ThrowsAsync<IOException>(() => window.SaveReportAsync(f.Source));
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { window.Close(); }
    });
}
