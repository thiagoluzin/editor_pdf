using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Tests.Unit.Support;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task PageShadowsChangeOnlyOutsideThePageInTheViewerAndOrganizer() => Sta(async () =>
    {
        var directory = Directory.CreateTempSubdirectory("pdfstudio-sombras-");
        try
        {
            var settings = Path.Combine(directory.FullName, "preferences.json");
            var history = new DocumentHistory(settings);
            await using var f = new Fixture(history);
            await f.Open();
            using var services = new ServiceCollection().BuildServiceProvider();
            var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false, Width = 920, Height = 700 };
            var organizer = new OrganizePagesWindow(f.Vm) { Left = -16000, ShowInTaskbar = false };
            try
            {
                main.Show();
                f.Vm.Viewer!.SetZoom(.4, rebuildNow: true);
                organizer.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var view = main.PrimaryViewerControl;
                var grid = organizer.Organizer;
                static (Point Position, int[] Inside, int[] Edge) Capture(FrameworkElement root)
                {
                    var edge = Descendants<PageEdgeShadow>(root).First(item => item.IsVisible && item.ActualWidth > 0);
                    var pos = edge.TranslatePoint(new Point(edge.ActualWidth / 2, edge.ActualHeight - 3), root);
                    var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                        96, 96, PixelFormats.Pbgra32);
                    var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
                    var painted = new DrawingVisual();
                    using (var dc = painted.RenderOpen())
                        dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.Fill }, null, area);
                    bmp.Render(painted);
                    var inside = new int[64];
                    var outside = new int[32];
                    bmp.CopyPixels(new Int32Rect((int)pos.X, (int)pos.Y - 10, 8, 8), inside, 32, 0);
                    bmp.CopyPixels(new Int32Rect((int)pos.X, (int)pos.Y, 8, 4), outside, 32, 0);
                    return (pos, inside, outside);
                }
                var pagesWith = Capture(view);
                var thumbsWith = Capture(grid);
                Assert.True(history.SetDocumentPreferences(null, null, shadows: false));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.False(PageEdgeShadow.GetShowShadows(Descendants<PageEdgeShadow>(grid).First()));
                var pagesWithout = Capture(view);
                var thumbsWithout = Capture(grid);
                Assert.Equal(pagesWith.Position, pagesWithout.Position);
                Assert.Equal(thumbsWith.Position, thumbsWithout.Position);
                Assert.Equal(pagesWith.Inside, pagesWithout.Inside);
                Assert.Equal(thumbsWith.Inside, thumbsWithout.Inside);
                Assert.NotEqual(pagesWith.Edge, pagesWithout.Edge);
                Assert.NotEqual(thumbsWith.Edge, thumbsWithout.Edge);
                Assert.False(new DocumentHistory(settings).Read().ShowPageShadows);
                Assert.False(f.Vm.HasUnsavedEdits);
            }
            finally { organizer.Close(); main.Close(); }
        }
        finally { directory.Delete(true); }
    });

    private static byte[] OpeningViewPdf(string catalog, string action = "null") => SyntheticPdf.Write([
        (1, Encoding.ASCII.GetBytes($"<< /Type /Catalog /Pages 2 0 R {catalog} >>")),
        (2, "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /MediaBox [0 0 600 800] /Resources << >> >>"u8.ToArray()),
        (3, "<< /Type /Page /Parent 2 0 R >>"u8.ToArray()),
        (4, "<< /Type /Page /Parent 2 0 R >>"u8.ToArray()),
        (5, "<< /Type /Page /Parent 2 0 R /Rotate 90 >>"u8.ToArray()),
        (6, Encoding.ASCII.GetBytes(action))]);

    [Theory]
    [InlineData("/PageLayout /TwoColumnRight /OpenAction [5 0 R /XYZ 30 100 1.5]", "null", PdfPageDisplay.FacingContinuous, true, PdfZoomMode.Free, 3)]
    [InlineData("/PageLayout /TwoPageLeft /OpenAction 6 0 R", "[4 0 R /FitH null]", PdfPageDisplay.Facing, false, PdfZoomMode.FitWidth, 2)]
    [InlineData("/PageLayout /SinglePage /OpenAction 6 0 R /Dests << /Inicio [5 0 R /Fit] >>", "<< /S /GoTo /D /Inicio >>", PdfPageDisplay.Single, false, PdfZoomMode.FitPage, 3)]
    [InlineData("/PageLayout /TwoPageRight /OpenAction 6 0 R", "<< /S /URI /URI (https://example.invalid/) >>", PdfPageDisplay.Facing, true, PdfZoomMode.FitHeight, 1)]
    [InlineData("/PageLayout /Unknown /OpenAction [99 0 R /Fit]", "null", PdfPageDisplay.Single, false, PdfZoomMode.FitHeight, 1)]
    public Task OpeningViewHonorsThePdfLayoutAndLocalDestination(string catalog, string action,
        PdfPageDisplay display, bool cover, PdfZoomMode zoom, int page) => Sta(async () =>
    {
        var directory = Directory.CreateTempSubdirectory("pdfstudio-opening-");
        try
        {
            var history = new DocumentHistory(Path.Combine(directory.FullName, "preferencias.json"));
            Assert.True(history.SetDocumentPreferences(null, null, OpeningLayout.SinglePage, new(PdfZoomMode.FitHeight)));
            await using var f = new Fixture(history);
            var bytes = OpeningViewPdf(catalog, action);
            File.WriteAllBytes(f.Source, bytes);
            await f.Open();
            var v = f.Vm.Viewer!;
            Assert.Equal(page, v.CurrentPage);
            Assert.Equal(display, v.DisplayMode);
            Assert.Equal(cover, v.ShowCoverPage);
            Assert.Equal(zoom, v.ZoomMode);
            if (zoom == PdfZoomMode.Free) Assert.Equal(150, v.ExactZoomPercent, 4);
            Assert.False(v.PreviousViewCommand.CanExecute(null));
            Assert.Equal(bytes, File.ReadAllBytes(f.Source));
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task OverridingOpeningZoomKeepsThePdfPageAndCoordinatesWhenTheViewportArrives() => Sta(async () =>
    {
        var directory = Directory.CreateTempSubdirectory("pdfstudio-destino-inicial-");
        try
        {
            var history = new DocumentHistory(Path.Combine(directory.FullName, "preferences.json"));
            Assert.True(history.SetDocumentPreferences(null, null, OpeningLayout.SinglePage, new(PdfZoomMode.Free, 125), true));
            await using var f = new Fixture(history);
            File.WriteAllBytes(f.Source, OpeningViewPdf("/OpenAction [4 0 R /XYZ 72 625 3]"));
            await f.Open();
            var viewer = f.Vm.Viewer!;
            viewer.UpdateViewport(0, 120, 140);
            Assert.Equal(2, viewer.CurrentPage);
            Assert.Equal(125, viewer.ExactZoomPercent, 5);
            var position = PDFStudio.DocumentModel.PdfDestinationView.Parse(viewer.CaptureBookmarkView())!;
            Assert.Equal(72, position.Coordinates[0]!.Value, 4);
            Assert.Equal(625, position.Coordinates[1]!.Value, 4);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task OpeningPreferencesPreserveTheSavedViewAndApplyToNewTabsAfterRestart() => Sta(async () =>
    {
        var directory = Directory.CreateTempSubdirectory("pdfstudio-opening-preferences-");
        try
        {
            var settings = Path.Combine(directory.FullName, "preferencias.json");
            var history = new DocumentHistory(settings);
            File.WriteAllText(settings, """{"PageLayout":"8","PageZoom":-99,"OverridePageDisplay":"true","SingleKeyTools":true}""");
            var defaults = PageDisplayPreferences.Read(history.Read());
            Assert.Equal(OpeningLayout.OneColumn, defaults.Layout);
            Assert.Equal(PdfZoomMode.FitPage, defaults.Zoom.Mode);
            Assert.False(defaults.OverrideDocument);
            await using var f = new Fixture(history);
            await f.Open();
            var visible = f.Vm.Viewer!;
            visible.DisplayMode = PdfPageDisplay.Single;
            visible.GoToPage(2);
            visible.FitWidth();
            var dialog = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
            dialog.Loaded += (_, _) =>
            {
                dialog.LayoutChoice.SelectedValue = "TwoColumnRight";
                dialog.ZoomChoice.Text = "137.5%";
                dialog.OverrideDisplay.IsChecked = true;
                dialog.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (dialog.IsVisible) dialog.Close();
            };
            Assert.True(dialog.ShowDialog());
            Assert.Equal(PdfPageDisplay.Single, visible.DisplayMode);
            Assert.True(history.Read().SingleKeyTools);
            var original = OpeningViewPdf("/PageLayout /SinglePage /OpenAction [5 0 R /Fit]");
            File.WriteAllBytes(f.Other, original);
            Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
            Assert.Equal(3, f.Vm.Viewer!.CurrentPage);
            Assert.Equal(PdfPageDisplay.FacingContinuous, f.Vm.Viewer.DisplayMode);
            Assert.True(f.Vm.Viewer.ShowCoverPage);
            Assert.Equal(137.5, f.Vm.Viewer.ExactZoomPercent, 4);
            Assert.Equal(original, File.ReadAllBytes(f.Other));
            await using var restarted = new Fixture(new DocumentHistory(settings));
            await restarted.Vm.OpenFileAsync(f.Source);
            Assert.Equal(2, restarted.Vm.Viewer!.CurrentPage);
            Assert.Equal(PdfZoomMode.FitWidth, restarted.Vm.Viewer.ZoomMode);
            Assert.Equal(PdfPageDisplay.Single, restarted.Vm.Viewer.DisplayMode);
            await restarted.Vm.OpenInNewTabAsync(restarted.Other);
            var v = restarted.Vm.Viewer!;
            using var services = new ServiceCollection().BuildServiceProvider();
            var main = new MainWindow(restarted.Vm, services) { Left = -16000, ShowInTaskbar = false, Width = 720, Height = 540 };
            try
            {
                main.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(137.5, v.ExactZoomPercent, 4);
                Assert.True(v.ShowCoverPage);
                Assert.Equal(PdfPageDisplay.FacingContinuous, v.DisplayMode);
            }
            finally { main.Close(); }
        }
        finally { directory.Delete(true); }
    });
}
