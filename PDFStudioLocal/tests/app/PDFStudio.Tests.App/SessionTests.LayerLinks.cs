using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task LayerLinkPickerKeepsChoicesWhenScrollingThousandsOfLayers() => Sta(async () =>
    {
        var frame = BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);
        var picker = new ScreenRegionWindow(frame) { Width = 470, Height = 380, Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            var layers = Enumerable.Range(1, 2000).Select(n => new PdfLayerChoice($"{n} 0 R", $"Planta {n}")).ToArray();
            picker.ConfigureLayerLink(layers);
            picker.Show();
            picker.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ComboBox Choice(string label) => Descendants<ComboBox>(picker.LayerChoices)
                .Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == label);
            Choice("1. Planta 1").SelectedIndex = 1;
            picker.LayerChoices.ScrollIntoView(picker.LayerChoices.Items[^1]);
            picker.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.InRange(Descendants<ComboBox>(picker.LayerChoices).Count(), 1, 40);
            Choice("2000. Planta 2000").SelectedIndex = 2;
            Assert.Equal(new[] { new LayerChange("1 0 R", LayerOperation.ON), new LayerChange("2000 0 R", LayerOperation.OFF) },
                picker.LayerAction.Changes);
        }
        finally { picker.Close(); }
    });

    [Fact]
    public Task CreatingALayerLinkOnAnOrdinaryPageKeepsTheFileAndHistory() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        await f.Vm.AddLayerLinkAsync((_, _) => throw new InvalidOperationException("O seletor não deveria abrir."));
        Assert.Contains("não contém camadas", f.Vm.StatusText);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task LayerLinkChangesBothPagesInTheReaderAndKeepsTheSavedDefaults(bool preserveRadio) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string paint = "/OC /A BDC 1 0 0 rg 0 0 100 100 re f EMC /OC /B BDC 0 0 1 rg 100 0 100 100 re f EMC";
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Properties << /A 5 0 R /B 6 0 R >> >> /Contents 8 0 R";
        string configurations = preserveRadio
            ? "/D << /BaseState /ON >> /Configs [9 0 R]"
            : "/D << /ON [5 0 R] /OFF [6 0 R] /RBGroups [[5 0 R 6 0 R]] >>";
        var original = SyntheticPdf.Write([
            (1,B($"<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R] {configurations} >> >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")), (3,B(page + " >>")), (4,B(page + " /Annots [7 0 R] >>")),
            (5,B("<< /Type /OCG /Name (Plano) >>")), (6,B("<< /Type /OCG /Name (Plano) >>")),
            (7,B("<< /Type /Annot /Subtype /Link /Rect [10 10 80 80] /A << /S /SetOCGState /State [/OFF 6 0 R /ON 5 0 R] >> >>")),
            (8,B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream")),
            (9,B("<< /Intent [/View] /ON [5 0 R 6 0 R] /RBGroups [[5 0 R 6 0 R]] /AS [<< /Event /View /OCGs [6 0 R] /View << /ViewState /OFF >> >>] >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        await f.Vm.AddLayerLinkAsync((frame, layers) =>
        {
            Assert.Equal(new[] { "Plano", "Plano" }, layers.Select(l => l.Name));
            var picker = new ScreenRegionWindow(frame) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                picker.ConfigureLayerLink(layers);
                picker.Show();
                picker.UpdateLayout();
                picker.SelectArea(new(.1 * frame.PixelWidth, .1 * frame.PixelHeight), new(.4 * frame.PixelWidth, .4 * frame.PixelHeight));
                Assert.False(picker.AcceptButton.IsEnabled);
                var choice = Descendants<ComboBox>(picker.LayerChoices).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "2. Plano");
                choice.SelectedIndex = 3;
                picker.PreserveLayerGroups.IsChecked = preserveRadio;
                Assert.True(picker.AcceptButton.IsEnabled);
                return (picker.SelectedFraction, picker.LayerAction);
            }
            finally { picker.Close(); }
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Null(await f.Vm.Viewer!.ReadLinkAsync(0, .25, .25));
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = File.ReadAllBytes(f.Source);
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1, rebuildNow: true);
        viewer.UpdateViewport(0, 200, 220);
        var revision = viewer.SourcePath;
        static int ColorAt(BitmapSource bmp, double x, double y)
        {
            var bytes = new byte[4];
            bmp.CopyPixels(new((int)(bmp.PixelWidth * x), (int)(bmp.PixelHeight * y), 1, 1), bytes, 4, 0);
            return bytes[2] << 16 | bytes[1] << 8 | bytes[0];
        }
        async Task Check(int pageIndex, bool left, bool right)
        {
            int width = (int)Math.Round(viewer.Pages[pageIndex].Width * viewer.DpiScale);
            int height = (int)Math.Round(viewer.Pages[pageIndex].Height * viewer.DpiScale);
            var bmp = await viewer.RenderDetailAsync(pageIndex, new(0, 0, width, height), default);
            Assert.NotNull(bmp);
            Assert.Equal(left ? 0xff0000 : 0xffffff, ColorAt(bmp, .25, .5));
            Assert.Equal(right ? 0x0000ff : 0xffffff, ColorAt(bmp, .75, .5));
        }
        await Check(0, true, false);
        var action = Assert.IsType<PdfLayerAction>((await viewer.ReadLinkAsync(0, .25, .25))?.Layers);
        Assert.Equal(preserveRadio, action.PreserveRadioGroups);
        var reader = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = reader, Width = 620, Height = 420, Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var image = Descendants<Image>(reader).Single(i => i.Name == "PageImage" && i.DataContext is PdfPageViewModel { PageIndex: 0 });
            var hit = image.TranslatePoint(new(image.ActualWidth * .25, image.ActualHeight * .25), reader);
            await reader.FollowClickedLinkAsync((viewer, 0, hit, new(.25, .25)), hit);
            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until && (viewer.Pages[0].Image is not BitmapSource frame || ColorAt(frame, .75, .5) != 0x0000ff))
                await Task.Delay(20);
            var visible = Assert.IsAssignableFrom<BitmapSource>(viewer.Pages[0].Image);
            Assert.Equal(0x0000ff, ColorAt(visible, .75, .5));
        }
        finally { window.Close(); }
        await Check(0, !preserveRadio, true);
        await Check(1, !preserveRadio, true);
        await viewer.ApplyLayerLinkAsync(action);
        await Check(0, !preserveRadio, false);
        var restore = Assert.IsType<PdfLayerAction>((await viewer.ReadLinkAsync(1, .25, .5))?.Layers);
        Assert.Equal(new[] { LayerOperation.OFF, LayerOperation.ON }, restore.Changes.Select(c => c.Operation));
        await viewer.ApplyLayerLinkAsync(restore);
        await Check(1, true, false);
        await Task.WhenAll(viewer.ApplyLayerLinkAsync(action), viewer.ApplyLayerLinkAsync(action));
        await Check(0, !preserveRadio, false);
        Assert.Equal(revision, viewer.SourcePath);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(saved, File.ReadAllBytes(f.Source));
        using (var reopened = new PdfiumDocumentService().Open(f.Source))
            Assert.Equal(action.Changes, reopened.LinkAt(0, .25, .25)!.Layers!.Changes);
        string password = preserveRadio ? "visita com acento á" : "duas\nlinhas";
        string protectedFile = Path.Combine(f.Folder, "camadas-protegidas.pdf");
        await ReadQpdfAsync("--encrypt", password, "proprietario", "256", "--", f.Source, protectedFile);
        using var protectedReader = new PdfiumDocumentService().Open(protectedFile, password);
        var protectedLink = Assert.IsType<PdfLayerAction>(protectedReader.LinkAt(0, .25, .25)?.Layers);
        using var protectedView = protectedReader.OpenLayerView(protectedLink, new Dictionary<string, bool>(), default).View;
        Assert.True(protectedView.IsEncrypted);
        using var pixels = protectedView.RenderPage(1, 1);
        Assert.Equal(SkiaSharp.SKColors.Blue, pixels.GetPixel(150, 50));
        Assert.Equal(preserveRadio ? SkiaSharp.SKColors.White : SkiaSharp.SKColors.Red, pixels.GetPixel(50, 50));
        viewer.GoToPage(1);
        f.Vm.Thumbnails!.SelectedIndex = 0;
        Assert.Equal(1, viewer.CurrentPage);
        await viewer.ApplyLayerLinkAsync(action);
        await f.Vm.AddNavigationLinkAsync(preview =>
        {
            Assert.Equal(0x0000ff, ColorAt(preview, .75, .5));
            return (new Rect(.70, .1, .2, .3), NamedPageAction.NextPage);
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(saved, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        using var edited = new PdfiumDocumentService().Open(f.Source);
        Assert.Equal(NamedPageAction.NextPage, edited.LinkAt(0, .8, .2)?.Action);
        Assert.NotNull(edited.LinkAt(0, .25, .25)?.Layers);
        using var defaultPage = edited.RenderPage(0, 1);
        Assert.Equal(SkiaSharp.SKColors.Red, defaultPage.GetPixel(50, 50));
        Assert.Equal(SkiaSharp.SKColors.White, defaultPage.GetPixel(150, 50));
    });
}
