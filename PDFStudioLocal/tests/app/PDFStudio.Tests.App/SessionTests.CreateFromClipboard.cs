using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.App;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using PDFStudio.Rendering;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private sealed class MergeDestination : PDFStudio.UI.Merge.IMergeFileDialog
    {
        public required string Output { get; set; }
        public string? SelectOutputPath() => Output;
        public string? Folder { get; set; }
        public string? SelectOutputFolder() => Folder;
        public IReadOnlyList<string>? SelectFiles() => null;
    }

    [Fact]
    public Task CombinePageRangesShowTheFirstChosenPageAndSaveGroupOrder() => Sta(async () =>
    {
        using var f = new Fixture();
        string Make(string name, int count)
        {
            var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Courier);
            for (int i = 1; i <= count; i++) builder.AddPage(200, 200).AddText(name + i, 22, new(22, 100), font);
            var path = Path.Combine(f.Folder, name + ".pdf");
            File.WriteAllBytes(path, builder.Build());
            return path;
        }
        var paths = new[] { Make("A", 3), Make("B", 1), Make("C", 1), Make("D", 1) };
        var original = File.ReadAllBytes(paths[0]);
        var picker = new MergeDestination { Output = Path.Combine(f.Folder, "combinado.pdf") };
        var merge = new PDFStudio.UI.Merge.CreatePdfViewModel(new MergePipeline(new QpdfTool(), null, true), picker);
        var viewFile = Path.Combine(f.Folder, "preferencias.json");
        var window = new CreatePdfWindow(merge, viewFile) { Left = -16000, ShowInTaskbar = false };
        try
        {
            merge.AddFiles(paths);
            var a = merge.Items[0];
            var c = merge.Items[2];
            window.Show();
            var list = (System.Windows.Controls.ListBox)window.MergePanel.FindName("FileList");
            var grid = (System.Windows.Controls.CheckBox)window.MergePanel.FindName("ShowGrid");
            grid.IsChecked = false;
            list.UpdateLayout();
            var range = Descendants<System.Windows.Controls.TextBox>(list).Single(box => box.DataContext == a && box.Name == "PagesToInclude");
            range.Text = "3, 9";
            File.WriteAllBytes(picker.Output, original);
            await merge.CreateCommand.ExecuteAsync(null);
            Assert.Contains("9", a.FailureReason);
            Assert.Equal(original, File.ReadAllBytes(picker.Output));
            range.Text = "3, 1-2, 1";
            grid.IsChecked = true;
            list.UpdateLayout();
            void DropAt(int index, bool after)
            {
                list.UpdateLayout();
                var row = Assert.IsType<System.Windows.Controls.ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(index));
                var at = row.TranslatePoint(new Point(row.ActualWidth * (after ? .8 : .2), row.ActualHeight / 2), list);
                window.MergePanel.MoveFilesAt([c, a], at);
            }
            DropAt(3, true);
            Assert.Equal(new[] { paths[1], paths[3], paths[0], paths[2] }, merge.Items.Select(it => it.Path));
            Assert.Contains(a, list.SelectedItems.Cast<object>());
            Assert.Contains(c, list.SelectedItems.Cast<object>());
            DropAt(0, false);
            Assert.Equal(new[] { paths[0], paths[2], paths[1], paths[3] }, merge.Items.Select(it => it.Path));
            merge.UndoListCommand.Execute(null);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            System.Windows.Controls.Image? shown = null;
            while (DateTime.UtcNow < deadline)
            {
                shown = Descendants<System.Windows.Controls.Image>(list).FirstOrDefault(image => image.DataContext == a && image.Source != null);
                if (shown != null) break;
                await Task.Delay(30);
            }
            Assert.NotNull(shown);
            var thumbnail = Assert.IsAssignableFrom<BitmapSource>(shown.Source);
            using var expected = PdfiumDocumentService.RenderThumbnail(paths[0], 2, 220, false, default);
            var actual = new byte[thumbnail.PixelWidth * thumbnail.PixelHeight * 4];
            thumbnail.CopyPixels(actual, thumbnail.PixelWidth * 4, 0);
            Assert.Equal(expected.GetPixelSpan().ToArray(), actual);
            var openPreview = Descendants<System.Windows.Controls.Button>(list).Single(button =>
                button.DataContext == a && Equals(button.Content, "Ver"));
            Assert.True(openPreview.IsVisible);
            var open = window.Dispatcher.InvokeAsync(() => openPreview.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)));
            static async Task Until(Func<bool> ready)
            {
                var limit = DateTime.UtcNow.AddSeconds(15);
                while (!ready() && DateTime.UtcNow < limit) await Task.Delay(20);
                Assert.True(ready());
            }
            await Until(() => window.OwnedWindows.OfType<PDFStudio.UI.Merge.CombineFilePreview>().Any());
            var preview = window.OwnedWindows.OfType<PDFStudio.UI.Merge.CombineFilePreview>().Single();
            try
            {
                await Until(() => preview.Position.Text.StartsWith("Página 3", StringComparison.Ordinal));
                Assert.False(preview.Previous.IsEnabled);
                preview.Next.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await Until(() => preview.Position.Text.StartsWith("Página 1", StringComparison.Ordinal));
                preview.Magnify.IsChecked = true;
                preview.Magnify.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await Until(() => double.IsFinite(preview.PageImage.Width));
                var frame = Assert.IsAssignableFrom<BitmapSource>(preview.PageImage.Source);
                Assert.True(frame.PixelWidth > preview.Viewport.ActualWidth);
                using var pageOne = PdfiumDocumentService.RenderThumbnail(paths[0], _ => 0, 2400, false, default, double.PositiveInfinity);
                var bytes = new byte[frame.PixelWidth * frame.PixelHeight * 4];
                frame.CopyPixels(bytes, frame.PixelWidth * 4, 0);
                Assert.True(pageOne.GetPixelSpan().SequenceEqual(bytes));
            }
            finally { preview.Close(); }
            await open;
            await merge.CreateCommand.ExecuteAsync(null);
            Assert.Contains("6 página", merge.StatusText);
            using var saved = PdfDocument.Open(picker.Output);
            Assert.Equal(new[] { "B1", "D1", "A3", "A1", "A2", "C1" }, saved.GetPages().Select(page => page.Text.Trim()));
            Assert.Equal(original, File.ReadAllBytes(paths[0]));
            merge.ClearCommand.Execute(null);
            merge.AddFiles([paths[0]]);
            merge.Items[0].PageSelection = "3, 1";
            picker.Output = Path.Combine(f.Folder, "duas-paginas.pdf");
            await merge.CreateCommand.ExecuteAsync(null);
            Assert.True(File.Exists(picker.Output), merge.StatusText);
            using var extracted = PdfDocument.Open(picker.Output);
            Assert.Equal(new[] { "A3", "A1" }, extracted.GetPages().Select(page => page.Text.Trim()));
            window.MergePanel.CardHeight = 180;
            window.MergePanel.GridView = false;
        }
        finally { window.Close(); }
        var reopened = new CreatePdfWindow(new PDFStudio.UI.Merge.CreatePdfViewModel(new MergePipeline(new QpdfTool()), picker), viewFile);
        try
        {
            Assert.False(reopened.MergePanel.GridView);
            Assert.Equal(180, reopened.MergePanel.CardHeight);
        }
        finally { reopened.Close(); }
    }, TimeSpan.FromMinutes(2));

    [Fact]
    public Task CombiningOpenTabsUsesTheDisplayedOrderPendingTypingAndValidatedOutputOptions() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "mixed-form-move.pdf");
        var original = File.ReadAllBytes(f.Source);
        var other = File.ReadAllBytes(f.Other);
        await f.Open();
        var editingTab = f.Vm.ActiveTab!;
        Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
        await f.WaitForAnalysis();
        f.Vm.SelectTabCommand.Execute(editingTab);
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var block = page.TextObjects.First(t => t.OriginalText == "AB");
        var quad = PDFStudio.Analysis.TextObjectHitTester.DeviceCorners(PDFStudio.Analysis.TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), block.Quad);
        viewer.BeginInlineEdit(0, quad.Average(p => p.X), quad.Average(p => p.Y));
        Assert.IsType<PDFStudio.UI.Viewing.InlineTextEdit>(viewer.TextDraft).Text = "BA";
        var picker = new MergeDestination { Output = f.Source };
        var merge = new PDFStudio.UI.Merge.CreatePdfViewModel(new MergePipeline(new QpdfTool(), null, true), picker);
        var owner = new Window { DataContext = f.Vm, Left = -16000, ShowInTaskbar = false };
        owner.Show();
        var window = new CreatePdfWindow(merge) { Owner = owner, Left = -16000, ShowInTaskbar = false };
        window.Show();
        string[] snapshots = [];
        try
        {
            var panel = window.MergePanel;
            var add = Assert.IsType<System.Windows.Controls.Button>(panel.FindName("AddOpenDocuments"));
            add.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var until = DateTime.UtcNow.AddSeconds(30);
            while (!panel.IsEnabled && DateTime.UtcNow < until) await Task.Delay(20);
            Assert.Equal(new[] { f.Source, f.Other }, merge.Items.Select(i => i.OriginalPath));
            snapshots = merge.Items.Select(i => i.Path).ToArray();
            Assert.Same(editingTab, f.Vm.ActiveTab);
            Assert.True(f.Vm.HasUnsavedEdits);
            var list = (System.Windows.Controls.ListBox)panel.FindName("FileList");
            var thumb = (System.Windows.Controls.CheckBox)panel.FindName("ShowGrid");
            Assert.True(thumb.IsChecked);
            list.SelectedIndex = 1;
            static IEnumerable<System.Windows.Controls.Image> Images(DependencyObject parent)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);
                    if (child is System.Windows.Controls.Image image) yield return image;
                    foreach (var nested in Images(child)) yield return nested;
                }
            }
            until = DateTime.UtcNow.AddSeconds(20);
            while (Images(list).Count(i => i.Source != null) < 2 && DateTime.UtcNow < until) await Task.Delay(30);
            Assert.Equal(2, Images(list).Count(i => i.Source != null));
            foreach (var card in Images(list))
            {
                var item = Assert.IsType<PDFStudio.UI.Merge.CreatePdfItemViewModel>(card.DataContext);
                using var expected = PdfiumDocumentService.RenderThumbnail(item.Path, 0, 220, false, default);
                var shown = Assert.IsAssignableFrom<BitmapSource>(card.Source);
                Assert.Equal(expected.Width, shown.PixelWidth);
                Assert.Equal(expected.Height, shown.PixelHeight);
                var actualPixels = new byte[shown.PixelWidth * shown.PixelHeight * 4];
                shown.CopyPixels(actualPixels, shown.PixelWidth * 4, 0);
                Assert.Equal(expected.GetPixelSpan().ToArray(), actualPixels);
            }
            thumb.IsChecked = false;
            Assert.Same(merge.Items[1], list.SelectedItem);
            merge.MoveUpCommand.Execute(list.SelectedItem);
            var undo = (System.Windows.Controls.Button)panel.FindName("UndoList");
            Assert.True(undo.Command.CanExecute(null));
            undo.Command.Execute(null);
            Assert.Equal(new[] { f.Source, f.Other }, merge.Items.Select(i => i.OriginalPath));
            merge.MoveUpCommand.Execute(merge.Items[1]);
            await merge.CreateCommand.ExecuteAsync(null);
            Assert.Contains("destino diferente", merge.StatusText);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            var standard = picker.Output = Path.Combine(f.Folder, "padrao.pdf");
            await merge.CreateCommand.ExecuteAsync(null);
            ((System.Windows.Controls.CheckBox)panel.FindName("CompactOutput")).IsChecked = true;
            Assert.True(merge.Compact);
            var compact = picker.Output = Path.Combine(f.Folder, "compacto.pdf");
            await merge.CreateCommand.ExecuteAsync(null);
            Assert.True(new FileInfo(compact).Length <= new FileInfo(standard).Length);
            ((System.Windows.Controls.CheckBox)panel.FindName("ArchivalOutput")).IsChecked = true;
            Assert.True(merge.Archival);
            var archival = picker.Output = Path.Combine(f.Folder, "arquivo.pdf");
            await merge.CreateCommand.ExecuteAsync(null);
            Assert.True(File.Exists(archival), merge.Report);
            Assert.True(PDFStudio.Core.Compliance.PdfAEngine.Validate(archival, "PDF/A-2b").IsCompliant);
            using var first = PdfDocument.Open(f.Other);
            foreach (var path in new[] { standard, compact, archival })
            {
                using var combined = PdfDocument.Open(path);
                Assert.Equal(2, combined.NumberOfPages);
                Assert.Equal(first.GetPage(1).Text.Trim(), combined.GetPage(1).Text.Trim());
                Assert.Contains("BA", combined.GetPage(2).Text);
            }
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            Assert.Equal(other, File.ReadAllBytes(f.Other));
        }
        finally { window.Close(); owner.Close(); }
        Assert.All(snapshots, path => Assert.False(File.Exists(path)));
    }, TimeSpan.FromMinutes(3));

    [Fact]
    public Task APageSnapshotCopiesOnlyTheSelectedPixelsFromTheRotatedUnsavedRedaction() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Courier);
        var page = builder.AddPage(200, 100);
        page.AddText("SEGREDO", 14, new(35, 65), font);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        f.Vm.SelectedRedactionPreset = PDFStudio.Core.Redaction.RedactionPreset.Custom;
        f.Vm.RedactionSearchText = "SEGREDO";
        f.Vm.RedactSensitiveDataCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        f.Vm.Viewer!.ViewRotation = 90;
        BitmapSource? copied = null;
        await f.Vm.CopyPageSnapshotAsync(frame =>
        {
            Assert.Equal(200, frame.PixelWidth);
            Assert.Equal(400, frame.PixelHeight);
            var selector = new ScreenRegionWindow(frame, copyFromPage: true);
            try
            {
                selector.SelectArea(new Point(144, 115), new Point(135, 85));
                return selector.SelectedPixels();
            }
            finally { selector.Close(); }
        }, pixels => copied = pixels);
        Assert.NotNull(copied);
        Assert.Equal(9, copied.PixelWidth);
        Assert.Equal(30, copied.PixelHeight);
        var rgb = new FormatConvertedBitmap(copied, PixelFormats.Bgr24, null, 0);
        var data = new byte[9 * 30 * 3];
        rgb.CopyPixels(data, 9 * 3, 0);
        Assert.All(data, channel => Assert.Equal((byte)0, channel));
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData("Portable Document Format", false)]
    [InlineData("application/pdf", true)]
    public Task PastedPdfPagesKeepTheirOriginalBytesAndTakePrecedenceOverPlainText(string format, bool buffer) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] original = await File.ReadAllBytesAsync(f.Source);
        using var stream = new MemoryStream(original);
        stream.Position = stream.Length;
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, "Alternativa em texto");
        data.SetData(format, buffer ? original : stream, false);
        string saved = Assert.Single(CreatePdfWindow.CaptureClipboard(data, new DirectoryInfo(f.Folder)));
        Assert.Equal(original, await File.ReadAllBytesAsync(saved));
        Assert.Equal(stream.Length, stream.Position);
        using var pdf = PdfDocument.Open(saved);
        Assert.Equal(3, pdf.NumberOfPages);
        Assert.Contains("Pagina 3 de 3", pdf.GetPage(3).Text);
    });

    [Fact]
    public Task CroppingAScreenCaptureEmbedsOnlyTheSelectedPixelsInTheNewPdf() => Sta(async () =>
    {
        using var f = new Fixture();
        var pixels = new byte[24 * 12 * 3];
        for (int i = 0; i < 24 * 12; i++)
            pixels[i * 3 + (i % 24 < 10 ? 2 : 1)] = 255;
        var capture = BitmapSource.Create(24, 12, 144, 144, PixelFormats.Bgr24, null, pixels, 24 * 3);
        var selector = new ScreenRegionWindow(capture);
        try
        {
            selector.SelectArea(new Point(31, 16), new Point(10, 2));
            var png = selector.SaveCapture(new DirectoryInfo(f.Folder));
            using (var decoded = SkiaSharp.SKBitmap.Decode(png))
            {
                Assert.Equal(14, decoded.Width);
                Assert.Equal(10, decoded.Height);
                Assert.All(decoded.Pixels, pixel => Assert.Equal(new SkiaSharp.SKColor(0, 255, 0), pixel));
            }
            var result = await new MergePipeline(new QpdfTool()).RunAsync(
                [new MergeItem { Path = png, Kind = MergeItemKind.Image }], f.Other + ".captura.pdf", MergeOptions.A4);
            Assert.False(result.HasFailures);
            using var document = new PdfiumDocumentService().Open(result.OutputPath!);
            using var image = document.RenderPage(0, 1);
            Assert.Equal(new SkiaSharp.SKColor(0, 255, 0), image.GetPixel(image.Width / 2, image.Height / 2));
        }
        finally { selector.Close(); }
    });

    [Fact]
    public Task CreateFromPastedTextImageExplorerFilesAndBlankPageKeepsOrderAndLayout() => Sta(async () =>
    {
        using var f = new Fixture();
        var folder = new DirectoryInfo(f.Folder);
        var text = new DataObject(DataFormats.UnicodeText, "Reunião\r\nPróximo");
        var image = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null,
            new byte[] { 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 255 }, 6);
        var bitmap = new DataObject(DataFormats.Bitmap, image);
        var files = new DataObject(DataFormats.FileDrop, new[] { f.Other });
        var inputs = CreatePdfWindow.CaptureClipboard(text, folder)
            .Concat(CreatePdfWindow.CaptureClipboard(bitmap, folder))
            .Append(CreatePdfWindow.CreateBlankPage(folder))
            .Concat(CreatePdfWindow.CaptureClipboard(files, folder))
            .Select(path => new MergeItem { Path = path, Kind = MergeItem.Classify(path) }).ToList();
        Assert.Throws<InvalidDataException>(() => CreatePdfWindow.CaptureClipboard(new DataObject(), folder));
        var output = Path.Combine(f.Folder, "criado.pdf");
        var report = await new MergePipeline(new QpdfTool(), null, preserveStructure: true).RunAsync(inputs, output, MergeOptions.A4);
        Assert.True(report.PageCount == 4, report.ToDisplayText());
        using var pdf = PdfDocument.Open(output);
        var first = pdf.GetPage(1);
        Assert.Contains("Reunião", first.Text);
        Assert.Contains("Próximo", first.Text);
        var baselines = first.Letters.Select(letter => Math.Round(letter.StartBaseLine.Y)).Distinct().Order().ToArray();
        Assert.Equal(2, baselines.Length);
        Assert.InRange(baselines[1] - baselines[0], 14, 17);
        Assert.Empty(pdf.GetPage(3).Text);
        Assert.InRange(pdf.GetPage(3).Width, 595, 596);
        Assert.Contains("Pagina 1 de 1", pdf.GetPage(4).Text);
        using var rendering = new PdfiumDocumentService().Open(output);
        using var second = rendering.RenderPage(1, 1);
        var red = second.GetPixel(second.Width / 2, second.Height / 2);
        Assert.True(red.Red > 245 && red.Green < 10 && red.Blue < 10);
        foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, Encoding.UTF8 })
            Assert.Equal("Reunião", TextToPdfNormalizer.ReadText([..encoding.GetPreamble(), ..encoding.GetBytes("Reunião")]));
        Assert.Equal("“PDF” €", TextToPdfNormalizer.ReadText([0x93,80,68,70,0x94,32,0x80]));
    });
}
