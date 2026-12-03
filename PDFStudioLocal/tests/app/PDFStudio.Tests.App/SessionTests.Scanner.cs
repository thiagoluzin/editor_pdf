using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.UI.Merge;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Merge;
using PDFStudio.Core.Split;
using PDFStudio.UI.Split;
using PDFStudio.Rendering;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    public sealed class ScannerDialogDouble(Func<object?> image)
    {
        public (int Device, int Intent, int Bias, string Format, bool Choose, bool ShowUi, bool CancelError)? Request { get; private set; }
        public object? ShowAcquireImage(int device, int intent, int bias, string format, bool choose, bool showUi, bool cancelError)
        {
            Request = (device, intent, bias, format, choose, showUi, cancelError);
            return image();
        }
    }

    [Fact]
    public Task ScannerPresetsReachWiaFromTheFileMenuAndOrganizerAndSurviveRestart() => Sta(async () =>
    {
        using var storage = new Fixture();
        var settings = Path.Combine(storage.Folder, "preferencias.json");
        var history = new DocumentHistory(settings);
        history.SetScanPreset("antigo");
        using var f = new Fixture(history);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -10000, ShowActivated = false, ShowInTaskbar = false };
        main.Show();
        try
        {
            var menu = Assert.IsType<MenuItem>(main.FindName("ScanPresetMenu"));
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, menu));
            Assert.Equal(5, menu.Items.Count);
            Assert.Equal("Automático", menu.Items.Cast<MenuItem>().Single(item => item.IsChecked).Header);
            var create = new CreatePdfWindow(new CreatePdfViewModel(new MergePipeline(new QpdfTool()), new FileDialogService()))
            { Owner = main, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Width = 520, Height = 420,
                ShowActivated = false, ShowInTaskbar = false };
            create.Show();
            try
            {
                await create.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var picker = Assert.IsType<ComboBox>(((CreatePdfPanel)create.Content).FindName("ScanPresetPicker"));
                var panel = (CreatePdfPanel)create.Content;
                var scanButton = Descendants<Button>(panel).Single(b => Equals(b.Content, "Digitalizar…"));
                foreach (FrameworkElement control in new FrameworkElement[] { picker, scanButton })
                {
                    var bounds = control.TransformToAncestor(panel).TransformBounds(new Rect(control.RenderSize));
                    Assert.True(bounds.Width > 60 && bounds.Height > 10 && new Rect(panel.RenderSize).Contains(bounds), bounds.ToString());
                }
                var options = new[] { ("Automático", 0, 131072), ("Texto preto e branco", 4, 131072),
                    ("Escala de cinza", 2, 131072), ("Cores em alta qualidade", 1, 131072), ("Documento compacto", 2, 65536) };
                Assert.Equal(options.Length, picker.Items.Count);
                foreach (var (label, intent, bias) in options)
                {
                    var item = menu.Items.Cast<MenuItem>().Single(item => Equals(item.Header, label));
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                    Assert.Equal(label, Assert.IsType<ScannerPreset>(picker.SelectedItem).Label);
                    foreach (var owner in new Window[] { main, create })
                    {
                        var dialog = new ScannerDialogDouble(() => null);
                        Assert.Null(CreatePdfWindow.AcquireScannerImage(owner, new DirectoryInfo(f.Folder), () => dialog));
                        Assert.Equal((1, intent, bias, "{B96B3CB1-0728-11D3-9D7B-0000F81EF32E}", false, true, false), dialog.Request!.Value);
                    }
                }
                picker.SelectedIndex = 1;
                menu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, menu));
                Assert.Equal("Texto preto e branco", menu.Items.Cast<MenuItem>().Single(item => item.IsChecked).Header);
                using var reopened = new Fixture(new DocumentHistory(settings));
                Assert.Equal("Texto preto e branco", reopened.Vm.ScanPreset.Label);
                Assert.Empty(Directory.GetFiles(f.Folder, "Digitalização*"));
            }
            finally { create.Close(); }
        }
        finally { main.Close(); }
    });

    private static string WriteThreePageScan(DirectoryInfo folder, bool highResolution = false)
    {
        var encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw };
        foreach (var color in new[] { Colors.Red, Colors.Green, Colors.Blue })
        {
            int width = highResolution ? 1800 : 10, height = highResolution ? 120 : 10;
            var rgb = new byte[width * height * 3];
            for (int i = 0; i < rgb.Length; i += 3)
            {
                rgb[i] = color.R;
                rgb[i + 1] = color.G;
                rgb[i + 2] = color.B;
            }
            if (highResolution) for (int x = 0; x < width; x += 2) rgb[x * 3] ^= 255;
            int dpiX = highResolution ? 600 - 150 * encoder.Frames.Count : 96;
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, dpiX, highResolution ? 300 : 96,
                PixelFormats.Rgb24, null, rgb, width * 3)));
        }
        var image = Path.Combine(folder.FullName, "entrada.tif");
        using (var stream = File.Create(image)) encoder.Save(stream);
        return image;
    }

    [Fact]
    public Task ArchivalScanValidatesEachOutputAndKeepsTheOpenPdfWhenCancelledOrRejected() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        var output = Path.Combine(f.Folder, "Arquivo digitalizado.pdf");
        await MainWindow.WithScannedPdfAsync(_ => null, _ => throw new InvalidOperationException("Captura cancelada."), archival: true);
        string? staging = null;
        string Capture(DirectoryInfo folder)
        {
            staging = folder.FullName;
            return WriteThreePageScan(folder, highResolution: true);
        }
        await MainWindow.WithScannedPdfAsync(Capture, f.Vm.ExportArchivedScanAsync, archival: true);
        Assert.False(Directory.Exists(staging));
        Assert.False(File.Exists(output));
        f.Dialogs.Destination = f.Source;
        await Assert.ThrowsAsync<IOException>(() => MainWindow.WithScannedPdfAsync(Capture, f.Vm.ExportArchivedScanAsync, archival: true));
        Assert.False(Directory.Exists(staging));
        f.Dialogs.Destination = output;
        await MainWindow.WithScannedPdfAsync(Capture, f.Vm.ExportArchivedScanAsync, archival: true);
        Assert.False(Directory.Exists(staging));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Contains("PDF/A-2b validada", f.Vm.StatusText);
        var report = PdfAEngine.Validate(output, "PDF/A-2b");
        Assert.True(report.IsCompliant, string.Join(", ", report.Issues.Select(i => i.Message)));
        using var archived = f.Service.Open(output);
        using var parsed = UglyToad.PdfPig.PdfDocument.Open(output);
        Assert.Equal(3, archived.PageCount);
        for (int i = 0; i < 3; i++)
        {
            var stored = Assert.Single(parsed.GetPage(i + 1).GetImages());
            Assert.Equal((1800, 120), (stored.WidthInSamples, stored.HeightInSamples));
            var size = archived.GetPageSize(i);
            Assert.InRange(Math.Abs(size.Width - 1800d * 72 / (600 - 150 * i)), 0, .1);
            Assert.InRange(Math.Abs(size.Height - 120d * 72 / 300), 0, .1);
            using var page = archived.RenderPage(i, .5, default);
            var pixel = page.GetPixel(page.Width / 2, page.Height / 2);
            Assert.True(i switch { 0 => pixel.Red > 230 && pixel.Blue < 20, 1 => pixel.Green > 105 && pixel.Red < 20,
                _ => pixel.Blue > 230 && pixel.Red < 20 }, pixel.ToString());
        }
    });

    [Fact]
    public Task ScannerReturningPngUsesItsOwnPrintDimensionsForArchiving() => Sta(async () =>
    {
        string? staging = null;
        await MainWindow.WithScannedPdfAsync(folder =>
        {
            staging = folder.FullName;
            var pixels = Enumerable.Range(0, 320 * 72).Select(i => (byte)(i % 256)).ToArray();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(320, 72, 160, 144, PixelFormats.Gray8, null, pixels, 320)));
            var path = Path.Combine(folder.FullName, "Digitalização.png");
            using var file = File.Create(path);
            encoder.Save(file);
            return path;
        }, source =>
        {
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(source);
            var page = pdf.GetPage(1);
            Assert.InRange(Math.Abs((double)page.Width - 144), 0, .15);
            Assert.InRange(Math.Abs((double)page.Height - 36), 0, .15);
            var stored = Assert.Single(page.GetImages());
            Assert.Equal((320, 72), (stored.WidthInSamples, stored.HeightInSamples));
            return Task.CompletedTask;
        }, archival: true);
        Assert.False(Directory.Exists(staging));
    });

    [Fact]
    public Task ScannerImageFromWiaPreservesTheOrderAndColorsOfTiffPages() => Sta(async () =>
    {
        using var f = new Fixture();
        var image = WriteThreePageScan(new DirectoryInfo(f.Folder));
        string Acquire(DirectoryInfo folder)
        {
            var wia = Activator.CreateInstance(Type.GetTypeFromProgID("WIA.ImageFile", true)!)!;
            try
            {
                ((dynamic)wia).LoadFile(image);
            }
            catch { Marshal.FinalReleaseComObject(wia); throw; }
            var dialog = new ScannerDialogDouble(() => wia);
            var owner = new Window { DataContext = f.Vm };
            try { return CreatePdfWindow.AcquireScannerImage(owner, folder, () => dialog)!; }
            finally { owner.Close(); }
        }
        var captured = Acquire(new DirectoryInfo(f.Folder));
        var report = ImageToPdfNormalizer.Normalize(captured, f.Other, MergeOptions.A4);
        Assert.False(report.Failed, report.FailureReason);
        using var pdf = new PdfiumDocumentService().Open(f.Other);
        Assert.Equal(3, pdf.PageCount);
        void VerifyColors(IPdfDocument document, int start, int firstColor = 0, int count = 3)
        {
            for (var i = 0; i < count; i++)
            {
                using var page = document.RenderPage(start + i, 0.5, default);
                var pixel = page.GetPixel(page.Width / 2, page.Height / 2);
                Assert.True((firstColor + i) switch { 0 => pixel.Red > 235 && pixel.Blue < 15, 1 => pixel.Green > 110 && pixel.Red < 15,
                    _ => pixel.Blue > 235 && pixel.Red < 15 }, $"Página {start + i + 1}: {pixel}");
            }
        }
        VerifyColors(pdf, 0);
        var qpdf = new QpdfTool();
        using var services = new ServiceCollection().AddSingleton<IMergePipeline>(new MergePipeline(qpdf))
            .AddTransient(_ => new SplitViewModel(new SplitPipeline(qpdf), qpdf, new PDFStudio.App.Services.FileDialogService()))
            .BuildServiceProvider();
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        f.Vm.Viewer!.GoToPage(2);
        var main = new MainWindow(f.Vm, services);
        try
        {
            string parts = Directory.CreateDirectory(Path.Combine(f.Folder, "lote")).FullName;
            await main.SplitScanAsync(_ => null, _ => throw new InvalidOperationException("Captura cancelada."));
            string? staging = null;
            await main.SplitScanAsync(Acquire, async model =>
            {
                Assert.Equal(SplitMode.OnePerPage, model.SelectedMode);
                staging = model.SourcePath;
                Assert.NotEqual(Path.GetDirectoryName(staging), model.OutputDirectory);
                model.OutputDirectory = parts;
                model.NamePattern = "Folha-{n}.pdf";
                Assert.True(model.SplitCommand.CanExecute(null));
                await model.SplitCommand.ExecuteAsync(null);
            });
            Assert.NotNull(staging);
            Assert.False(File.Exists(staging));
            var files = Directory.GetFiles(parts, "*.pdf").Order().ToArray();
            Assert.Equal(3, files.Length);
            for (int i = 0; i < files.Length; i++)
            {
                using var separate = f.Service.Open(files[i]);
                Assert.Equal(1, separate.PageCount);
                VerifyColors(separate, 0, i, 1);
            }
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await main.InsertScanAsync(_ => null);
            Assert.False(f.Vm.HasUnsavedEdits);
            await main.InsertScanAsync(Acquire, append: true);
            Assert.Equal(6, f.Vm.Viewer!.PageCount);
            bool appendedInOrder = false;
            await f.Vm.WithCurrentRevisionAsync("Conferir digitalização", (path, _) =>
            {
                using var appended = f.Service.Open(path);
                VerifyColors(appended, 3);
                appendedInOrder = true;
                return Task.CompletedTask;
            });
            Assert.True(appendedInOrder, f.Dialogs.LastMessage);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            f.Vm.Viewer!.GoToPage(2);
            await main.InsertScanAsync(Acquire);
            Assert.True(f.Vm.Viewer!.PageCount == 6, f.Dialogs.LastMessage + " · " + f.Vm.StatusText);
            Assert.Contains("resolução baixa", f.Vm.StatusText);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(3, f.Vm.Viewer!.PageCount);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            using var inserted = new PdfiumDocumentService().Open(f.Source);
            Assert.Equal(6, inserted.PageCount);
            VerifyColors(inserted, 2);
            using var text = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            Assert.Contains("Pagina 2 de 3", text.GetPage(2).Text);
            Assert.Contains("Pagina 3 de 3", text.GetPage(6).Text);
        }
        finally { main.Close(); }
    });
}
