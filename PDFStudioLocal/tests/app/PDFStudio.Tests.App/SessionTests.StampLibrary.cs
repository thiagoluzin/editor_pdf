using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PDFStudio.App;
using PDFStudio.Core.Annotations;
using PDFStudio.Rendering;
using PDFStudio.Storage;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task StampLibraryImportsAndMovesArtworkAndKeepsTheStampAfterRemovingItsCategory() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string Paint(string color) => $"{color} rg 0 0 50 50 re f";
        byte[] Stream(string paint) => B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream");
        File.WriteAllBytes(f.Other, SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /Resources << >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /Resources << >> /Annots [6 0 R] >>")),
            (5,Stream(Paint("1 0 0"))),
            (6,B("<< /Type /Annot /Subtype /Stamp /Rect [0 0 50 50] /F 4 /AP << /N 7 0 R >> >>")),
            (7,B($"<< /Type /XObject /Subtype /Form /BBox [0 0 50 50] /Resources << >> /Length {Paint("0 1 0").Length} >>\nstream\n{Paint("0 1 0")}\nendstream"))]));
        var original = SyntheticPdf.Write([(1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [10 20 210 320] /Rotate 90 /Resources << >> >>"))]);
        File.WriteAllBytes(f.Source, original);
        var db = Path.Combine(f.Folder, "carimbos.sqlite");
        long destination, id;
        using (var library = new StampLibrary(db))
        {
            var initial = Assert.Single(library.Entries()).Id;
            var window = new StampLibraryWindow(library, true);
            try
            {
                window.CategoryName.Text = "Revisão";
                window.AddCategoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                destination = Assert.IsType<long>(window.Category.SelectedValue);
                window.Category.SelectedValue = initial;
                window.ImportPage.Text = "3";
                await window.ImportAsync(f.Other);
                Assert.Empty(library.Entries(initial));
                window.ImportPage.Text = "2";
                await window.ImportAsync(f.Other);
                Assert.True(window.Preview.Source != null, $"Categoria {window.Category.SelectedValue}; {library.Entries(initial).Count} carimbos. {window.Status.Text}");
                id = Assert.Single(library.Entries(initial)).Id;
                window.StampName.Text = "Conferido";
                window.Destination.SelectedValue = destination;
                window.SaveStamp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(library.Entries(initial));
                Assert.Equal("Conferido", Assert.Single(library.Entries(destination)).Name);
                window.DeleteCategoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("vazia",window.Status.Text);
                var image = Path.Combine(f.Folder, "arte.png");
                using (var pixels = new SKBitmap(24, 12))
                {
                    pixels.Erase(SKColors.Transparent);
                    pixels.SetPixel(0, 0, SKColors.Blue);
                    using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
                    File.WriteAllBytes(image, encoded.ToArray());
                }
                await window.ImportAsync(image);
                var png = library.Entries(destination).Single(s => s.Name == "arte");
                Assert.Equal(File.ReadAllBytes(image), library.Read(png.Id).Content);
                await window.ImportAsync(image);
                Assert.Contains("nome",window.Status.Text);
                library.DeleteStamp(png.Id);
                window.CategoryName.Text = "Selos finais";
                window.RenameCategoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains(library.Entries(), item => item.Id == destination && item.Name == "Selos finais");
                File.Delete(f.Other);
                File.Delete(image);
            }
            finally { window.Close(); }
        }
        CustomStamp stamp;
        BitmapSource preview;
        using (var reopened = new StampLibrary(db))
        {
            var window = new StampLibraryWindow(reopened, true) { ShowInTaskbar=false, Left=-18000 };
            window.Loaded += (_,_) => window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                window.Category.SelectedValue = destination;
                window.Stamps.SelectedValue = id;
                window.Place.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Assert.True(window.ShowDialog());
            stamp = Assert.IsType<CustomStamp>(window.Chosen);
            preview = (BitmapSource)window.Preview.Source;
            Assert.Equal("Conferido", stamp.Name);
            Assert.Equal(2, stamp.AspectRatio);
            reopened.DeleteStamp(id);
            reopened.DeleteEmptyCategory(destination);
        }
        await f.Open();
        f.Vm.Viewer!.ViewRotation = 90;
        await f.Vm.PlaceLibraryStampAsync(stamp, _ => null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.PlaceLibraryStampAsync(stamp, frame =>
        {
            var dialog = new ScreenRegionWindow(frame);
            try
            {
                dialog.ConfigureStamp(preview, stamp.Name, 90);
                Assert.False(dialog.AcceptButton.IsEnabled);
                Point P(double x, double y) => new(x*frame.PixelWidth,y*frame.PixelHeight);
                dialog.StartDrag(P(.125,.1));
                dialog.DragSelection(P(.625,.5));
                Assert.True(dialog.AcceptButton.IsEnabled);
                Assert.Equal(Visibility.Visible, dialog.StampOverlay.Visibility);
                var turn = (BitmapSource)dialog.StampOverlay.Source;
                Assert.Equal(preview.PixelWidth,turn.PixelHeight);
                dialog.StartDrag(P(.25,.2));
                dialog.DragSelection(P(.375,.3));
                Assert.Equal(new Rect(.25,.2,.5,.4),dialog.SelectedFraction);
                return dialog.SelectedFraction;
            }
            finally { dialog.Close(); }
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var objects = await ReadQpdfAsync("--json", "--json-key=qpdf", f.Source);
        Assert.Contains("/Stamp", objects);
        using var doc = new PdfiumDocumentService().Open(f.Source);
        using var bitmap = doc.RenderPage(0, 1);
        var ink = bitmap.GetPixel(80,90);
        Assert.True(ink.Green > 200 && ink.Red < 30 && ink.Blue < 30, ink.ToString());
        foreach (var (x, y) in new[] { (50,90), (80,60), (140,90), (80,140) })
            Assert.Equal(SKColors.White, bitmap.GetPixel(x,y));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task StampLibraryKeepsImportedImageColoursAndPngTransparency(bool png) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string fill = "0 1 1 rg 0 0 100 100 re f";
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([(1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> /Contents 4 0 R >>")),
            (4,B($"<< /Length {fill.Length} >>\nstream\n{fill}\nendstream"))]));
        var path = Path.Combine(f.Folder, png ? "selo.png" : "selo.jpeg");
        using (var image = new SKBitmap(80,40))
        {
            image.Erase(png ? SKColors.Transparent : SKColors.White);
            image.Erase(SKColors.Magenta, new SKRectI(0,0,40,40));
            using var encoded = image.Encode(png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 95);
            File.WriteAllBytes(path, encoded.ToArray());
        }
        using var library = new StampLibrary(Path.Combine(f.Folder,"selos.db"));
        var window = new StampLibraryWindow(library, true);
        CustomStamp stamp;
        try
        {
            await window.ImportAsync(path);
            Assert.True(window.Place.IsEnabled, window.Status.Text);
            stamp = library.Read((long)window.Stamps.SelectedValue);
            File.Delete(path);
        }
        finally { window.Close(); }
        await f.Open();
        await f.Vm.PlaceLibraryStampAsync(stamp, _ => new Rect(.1,.1,.8,.8));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var saved = new PdfiumDocumentService().Open(f.Source);
        using var bitmap = saved.RenderPage(0,1);
        var ink = bitmap.GetPixel(25,50);
        Assert.True(ink.Red > 225 && ink.Green < 30 && ink.Blue > 225, ink.ToString());
        var background = bitmap.GetPixel(75,50);
        Assert.True(background.Green > 225 && background.Blue > 225 && (png ? background.Red < 30 : background.Red > 225),background.ToString());
        Assert.Equal(SKColors.Cyan, bitmap.GetPixel(25,20));
    });
}
