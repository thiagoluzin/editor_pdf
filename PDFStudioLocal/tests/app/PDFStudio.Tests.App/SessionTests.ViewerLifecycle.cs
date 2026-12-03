using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using PDFStudio.Rendering;
using SkiaSharp;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task FacingContinuousScrollsVirtualizedPairsWithCoverAndHitsBothPagesAtTheirOwnCoordinates() => Sta(async () =>
    {
        using var f = new Fixture();
        var doc = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        for (int i = 0; i < 80; i++) doc.AddPage(i % 3 == 0 ? 230 : 200, i == 1 ? 350 : 260);
        File.WriteAllBytes(f.Source, doc.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Width = 660, Height = 425, Content = panel, Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        async Task Settle()
        {
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            host.UpdateLayout();
        }
        Image Paper(int page) => Descendants<Image>(panel).Single(i => i.Name == "PageImage" && ((PdfPageViewModel)i.DataContext).PageIndex == page);
        try
        {
            host.Show();
            await Settle();
            viewer.ShowCoverPage = true;
            viewer.DisplayMode = PdfPageDisplay.FacingContinuous;
            viewer.SetZoom(1);
            viewer.GoToFirstPage();
            var zoomLimit = DateTime.UtcNow.AddSeconds(5);
            while (viewer.Layout?.Zoom != 1 && DateTime.UtcNow < zoomLimit) await Task.Delay(20);
            await Settle();
            Assert.Equal(41, viewer.DisplayedSpreads.Count);
            Assert.InRange(Paper(0).TranslatePoint(default, panel).X, panel.ActualWidth / 2 - 12, panel.ActualWidth / 2 + 12);
            Assert.Equal(viewer.Layout!.GetPageTop(1), viewer.Layout.GetPageTop(2));
            Assert.Equal(358, viewer.Layout.GetPageTop(3) - viewer.Layout.GetPageTop(2));
            viewer.ScrollToPage(2);
            await Settle();
            var left = Paper(1);
            var right = Paper(2);
            Assert.True(left.TranslatePoint(default, panel).X + left.ActualWidth <= right.TranslatePoint(default, panel).X);
            foreach (var img in new[] { left, right })
            {
                var point = new Point(22, 32);
                var hit = panel.PageAt(img.TranslatePoint(point, panel));
                Assert.NotNull(hit);
                Assert.Same(img.DataContext, hit.Value.Page);
                Assert.Equal(point.X, hit.Value.Local.X, 3);
                Assert.Equal(point.Y, hit.Value.Local.Y, 3);
            }
            var scroll = Descendants<ScrollViewer>(panel).First();
            scroll.ScrollToVerticalOffset(viewer.Layout.GetPageTop(49));
            await Settle();
            Assert.InRange(viewer.CurrentPage, 49, 52);
            Assert.InRange(Descendants<Image>(panel).Count(i => i.Name == "PageImage"), 2, 20);
            viewer.ScrollToPage(79);
            await Settle();
            Assert.True(Paper(79).TranslatePoint(default, panel).X < panel.ActualWidth / 2);
            viewer.ShowCoverPage = false;
            viewer.GoToFirstPage();
            await Settle();
            Assert.Equal(40, viewer.DisplayedSpreads.Count);
            Assert.Equal(Paper(0).TranslatePoint(default, panel).Y, Paper(1).TranslatePoint(default, panel).Y, 3);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task AutomaticScrollingCrossesPagesReversesStopsAndReleasesThePreviousTab() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Width = 410, Height = 300, Content = panel, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            viewer.SetZoom(2);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var scroll = Descendants<ScrollViewer>(panel.PageList).First();
            while (scroll.ScrollableHeight < 400) await Task.Delay(30, timeout.Token);
            panel.ToggleAutomaticScroll();
            Assert.True(panel.IsAutoScrolling);
            Assert.True(panel.ChangeAutomaticScroll(System.Windows.Input.Key.D9));
            while (viewer.CurrentPage == 1) await Task.Delay(30, timeout.Token);
            double peak = scroll.VerticalOffset;
            Assert.True(panel.ChangeAutomaticScroll(System.Windows.Input.Key.OemMinus));
            while (scroll.VerticalOffset > peak - 40) await Task.Delay(30, timeout.Token);
            Assert.True(panel.ChangeAutomaticScroll(System.Windows.Input.Key.Escape));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            double stopped = scroll.VerticalOffset;
            await Task.Delay(150);
            Assert.False(panel.IsAutoScrolling);
            Assert.Equal(stopped, scroll.VerticalOffset);
            panel.ToggleAutomaticScroll();
            scroll.ScrollToBottom();
            while (panel.IsAutoScrolling) await Task.Delay(30, timeout.Token);
            Assert.Equal(scroll.ScrollableHeight, scroll.VerticalOffset);
            panel.ToggleAutomaticScroll();
            while (scroll.VerticalOffset >= scroll.ScrollableHeight - 5) await Task.Delay(30, timeout.Token);
            Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
            panel.DataContext = f.Vm.Viewer;
            Assert.False(panel.IsAutoScrolling);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task HandToolDragsInBothAxesAndReleasesTheOldDocumentOnTabChange() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Width = 430, Height = 320, Content = panel, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            viewer.SetZoom(2);
            await Task.Delay(250);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var scroller = Descendants<ScrollViewer>(panel.PageList).First();
            scroller.ScrollToHorizontalOffset(150);
            scroller.ScrollToVerticalOffset(270);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var start = new Point(100, 100);
            Assert.False(panel.BeginHandPan(start));
            viewer.UseHandTool = true;
            Assert.True(panel.BeginHandPan(start));
            panel.UpdateHandPan(new Point(140, 155));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(110, scroller.HorizontalOffset, 1);
            Assert.Equal(215, scroller.VerticalOffset, 1);
            panel.UpdateHandPan(new Point(75, 60));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(175, scroller.HorizontalOffset, 1);
            Assert.Equal(310, scroller.VerticalOffset, 1);
            panel.EndHandPan();
            panel.UpdateHandPan(start);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(310, scroller.VerticalOffset, 1);
            Assert.True(panel.BeginHandPan(start));
            panel.DataContext = null;
            Assert.NotSame(panel.PageList, System.Windows.Input.Mouse.Captured);
            panel.DataContext = viewer;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var afterSwitch = new Point(scroller.HorizontalOffset, scroller.VerticalOffset);
            panel.UpdateHandPan(new Point(50, 50));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(afterSwitch, new Point(scroller.HorizontalOffset, scroller.VerticalOffset));
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { host.Close(); }
    });

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public Task OverviewPansToTheMarkedRegionAndZoomsAroundItsCenter(int rotation) => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        builder.AddPage(900, 1200);
        builder.AddPage(700, 1100);
        File.WriteAllBytes(f.Source, builder.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Width = 620, Height = 440, Content = panel, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            viewer.ViewRotation = rotation;
            viewer.SetZoom(2);
            await Task.Delay(300);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            panel.ShowOverview();
            var overview = Assert.Single(host.OwnedWindows.Cast<Window>().OfType<PageOverviewWindow>());
            panel.ShowOverview();
            Assert.Single(host.OwnedWindows.Cast<Window>());
            var target = new Point(.65, .62);
            panel.PanOverview(target);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Rect At() => panel.OverviewState()!.Value.Visible;
            void CheckCenter(Rect box)
            {
                Assert.InRange(box.Left + box.Width / 2, target.X - .006, target.X + .006);
                Assert.InRange(box.Top + box.Height / 2, target.Y - .006, target.Y + .006);
            }
            var previous = At();
            CheckCenter(previous);
            Assert.InRange(overview.Viewport.Width / overview.Map.Width, previous.Width - .004, previous.Width + .004);
            Assert.NotNull(((VisualBrush)overview.Paper.Fill).Visual);
            panel.ZoomOverview(1.25);
            await Task.Delay(300);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(2.5, viewer.Zoom, 3);
            CheckCenter(At());
            Assert.True(At().Width < previous.Width * .85);
            viewer.GoToPage(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal("Página 2", overview.PageLabel.Text);
            panel.DataContext = null;
            Assert.Empty(host.OwnedWindows.Cast<Window>());
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task GuidesDraggedFromBothRulersAlignOnlyTheMovedTextAndSurviveSaving() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Width = 800, Height = 620, Content = panel, Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            viewer.DisplayMode = PdfPageDisplay.Single;
            viewer.FitPage();
            viewer.ShowRulers = viewer.IsEditMode = true;
            viewer.SelectAdjacentObject(1);
            var selected = viewer.SelectedObject!;
            var name = selected.CurrentText;
            double height = viewer.GetPageModel(0)!.HeightPt;
            double x = selected.BoundingBox.Left + 25, y = height - selected.BoundingBox.Top + 31;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var graphic = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            var z = viewer.Zoom;
            Assert.True(panel.BeginGuideDrag(graphic, new Point(3, 40), false));
            panel.FinishGuideDrag(new Point(x * z, 40));
            Assert.True(panel.BeginGuideDrag(graphic, new Point(40, 3), false));
            panel.FinishGuideDrag(new Point(40, y * z));
            Assert.Equal(2, Assert.Single(Descendants<PageMeasurementLayer>(panel)).Guides.Count);
            Assert.True(panel.BeginGuideDrag(graphic, new Point(x * z, 80), true));
            panel.PositionGuide(new Point(2 * x * z, 80));
            panel.CancelGuideDrag();
            Assert.False(f.Vm.HasUnsavedEdits);
            viewer.PreviewTextMove(27 * z, 30 * z, pointerDrag: true);
            viewer.FinishTextMove(true);
            Assert.Equal(x, selected.BoundingBox.Left, 3);
            Assert.Equal(y, height - selected.BoundingBox.Top, 3);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            var saved = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects.Single(t => t.OriginalText == name);
            Assert.Equal(x, saved.BoundingBox.Left, 2);
            Assert.Equal(y, height - saved.BoundingBox.Top, 2);
            Assert.Equal(2, f.Vm.Viewer!.Guides.Count);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task LayerVisibilityCanBeToggledIndependentlyAndResetWithoutChangingThePdf() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        const string paint = "0 1 0 rg 60 60 15 15 re f /OC /A BDC 1 0 0 rg 10 10 30 30 re f EMC /OC /B BDC 0 0 1 rg 80 10 30 30 re f EMC";
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R] /D << /ON [5 0 R] /OFF [6 0 R] /Order [5 0 R 6 0 R] >> >> >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 120 100] /Resources << /Properties << /A 5 0 R /B 6 0 R >> >> /Contents 4 0 R >>")),
            (4,B($"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream")),
            (5,B("<< /Type /OCG /Name (Desenho) >>")), (6,B("<< /Type /OCG /Name (Desenho) >>"))]);
        File.WriteAllBytes(f.Source, source);
        var dialog = new PDFStudio.App.LayerPreviewWindow(f.Source, 1) { Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task Check(Color left, Color right)
        {
            while (!dialog.IsEnabled) await Task.Delay(20, timeout.Token);
            Assert.NotNull(dialog.Preview.Source);
            var bitmap = new FormatConvertedBitmap((BitmapSource)dialog.Preview.Source, PixelFormats.Bgra32, null, 0);
            Color Pixel(int x, int y)
            {
                var data = new byte[4];
                bitmap.CopyPixels(new Int32Rect(x * bitmap.PixelWidth / 120, y * bitmap.PixelHeight / 100, 1, 1), data, 4, 0);
                return Color.FromRgb(data[2], data[1], data[0]);
            }
            Assert.Equal(left, Pixel(25, 75));
            Assert.Equal(right, Pixel(95, 75));
            Assert.Equal(Colors.Lime, Pixel(66, 33));
        }
        try
        {
            dialog.Show();
            await Check(Colors.Red, Colors.White);
            var boxes = dialog.LayerList.Children.OfType<CheckBox>().ToArray();
            Assert.Equal(2, boxes.Length);
            boxes[1].IsChecked = true;
            boxes[1].RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Check(Colors.Red, Colors.Blue);
            boxes[0].IsChecked = false;
            boxes[0].RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Check(Colors.White, Colors.Blue);
            dialog.Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Check(Colors.Red, Colors.White);
            Assert.Equal(source, File.ReadAllBytes(f.Source));
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public Task DragZoomKeepsThePressedPointFixedAndCreatesOnePreviousViewForTheGesture() => Sta(async () =>
    {
        using var f = new Fixture();
        var document = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        document.AddPage(800, 900);
        File.WriteAllBytes(f.Source, document.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Width = 610, Height = 470, Content = panel, Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            viewer.SetZoom(1);
            await Task.Delay(300);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            Point At() => new(image.ActualWidth * .35, image.ActualHeight * .3);
            var origin = image.TranslatePoint(At(), panel);
            panel.ArmAreaZoom(true);
            panel.BeginAreaZoom(image, At());
            panel.UpdateDragZoom(origin - new Vector(0, 60));
            Assert.Equal(Math.Sqrt(2), viewer.Zoom, 3);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            panel.FinishDragZoom(origin - new Vector(0, 120));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(2, viewer.Zoom, 3);
            Assert.InRange((image.TranslatePoint(At(), panel) - origin).Length, 0, 3);
            viewer.PreviousViewCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(1, viewer.Zoom, 3);
            panel.ArmAreaZoom(true);
            panel.BeginAreaZoom(image, At());
            panel.UpdateDragZoom(origin + new Vector(0, 120));
            Assert.Equal(.5, viewer.Zoom, 3);
            panel.CancelAreaZoom();
            Assert.Equal(1, viewer.Zoom, 3);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task DraggingAZoomRectangleOnARotatedPageFitsTheChosenAreaAndRestoresThePreviousView() => Sta(async () =>
    {
        using var f = new Fixture();
        var document = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        document.AddPage(600, 800);
        File.WriteAllBytes(f.Source, document.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Width = 630, Height = 460, Content = panel, Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            viewer.ViewRotation = 90;
            viewer.FitPage();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            double initial = viewer.Zoom;
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            Point At(double x, double y) => new(image.ActualWidth * x, image.ActualHeight * y);
            panel.ArmAreaZoom();
            panel.BeginAreaZoom(image, At(.75, .65));
            panel.DrawAreaZoom(At(.55, .35));
            Assert.True(panel.AreaZoomOutline.IsVisible);
            Assert.Equal(.30 * image.ActualHeight, panel.AreaZoomOutline.Width, 3);
            panel.CancelAreaZoom();
            Assert.Equal(initial, viewer.Zoom);
            panel.ArmAreaZoom();
            panel.BeginAreaZoom(image, At(.75, .65));
            panel.FinishAreaZoom(At(.55, .35));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(panel.AreaZoomOutline.IsVisible);
            Assert.True(viewer.Zoom > initial * 2);
            var middle = image.TranslatePoint(At(.65, .50), panel);
            Assert.InRange(middle.X, panel.ActualWidth * .15, panel.ActualWidth * .85);
            Assert.InRange(middle.Y, panel.ActualHeight * .15, panel.ActualHeight * .85);
            viewer.PreviousViewCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(initial, viewer.Zoom, 3);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task LoupeRendersTheChosenInkAtThreeTimesPageScaleAndHidesWhenTurnedOff() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(280, 240);
        page.SetTextAndFillColor(0, 0, 0);
        page.DrawRectangle(new(138, 114), 4, 12, 0, true);
        File.WriteAllBytes(f.Source, builder.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Width = 650, Height = 520, Content = panel, Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            viewer.SetZoom(1);
            viewer.ShowLoupe = true;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (viewer.Pages[0].Image is null) await Task.Delay(20, timeout.Token);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var graphic = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            while (Math.Abs(graphic.ActualWidth - 280) > .01 || Math.Abs(graphic.ActualHeight - 240) > .01)
                await Task.Delay(20, timeout.Token);
            var center = graphic.TranslatePoint(new Point(graphic.ActualWidth / 2, graphic.ActualHeight / 2), panel);
            panel.QueueLoupe(center);
            viewer.IsSmartDarkMode = true;
            viewer.IsSmartDarkMode = false;
            while (!panel.LoupeFrame.IsVisible) await Task.Delay(20, timeout.Token);
            var image = (BitmapSource)panel.LoupeImage.Source;
            byte[] row = new byte[image.PixelWidth * 4];
            image.CopyPixels(new Int32Rect(0, image.PixelHeight / 2, image.PixelWidth, 1), row, row.Length, 0);
            int count = Enumerable.Range(0, image.PixelWidth).Count(i => row[i * 4] < 128);
            Assert.InRange(count, (int)(11 * viewer.DpiScale), (int)Math.Ceiling(13 * viewer.DpiScale));
            viewer.ShowLoupe = false;
            Assert.False(panel.LoupeFrame.IsVisible);
            Assert.Null(panel.LoupeImage.Source);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { host.Close(); }
    });

    private sealed class DelayedOverview(IPageRenderService renderer, bool finishNativeCall = false) : IPageRenderService
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<int> Started = new();
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<SKBitmap> RenderAsync(int pageIndex, double scale, CancellationToken token)
        {
            Started.Enqueue(pageIndex);
            await Resume.Task.WaitAsync(finishNativeCall ? CancellationToken.None : token);
            return await renderer.RenderAsync(pageIndex, scale, token);
        }
    }

    [Fact]
    public Task ClosingViewerWaitsForTheLastRenderToReleaseItsTemporaryPdf() => Sta(async () =>
    {
        using var f = new Fixture();
        var original = File.ReadAllBytes(f.Source);
        var document = new PdfiumDocumentService().OpenSnapshot(f.Source);
        var path = document.SourcePath;
        var renderer = new DelayedOverview(new PageRenderService(document), finishNativeCall: true);
        await using var viewer = new PdfViewerViewModel(document, renderer);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await viewer.OpenAsync(timeout.Token);
            viewer.UpdateViewport(0, 220, 320);
            Assert.NotEmpty(renderer.Started);
            var closing = viewer.DisposeAsync().AsTask();
            Assert.False(closing.IsCompleted);
            Assert.True(File.Exists(path));
            renderer.Resume.SetResult();
            await closing.WaitAsync(timeout.Token);
            Assert.False(File.Exists(path));
            Assert.Equal(original, File.ReadAllBytes(f.Source));
        }
        finally { renderer.Resume.TrySetResult(); }
    });

    [Fact]
    public Task RapidScrollingThroughFiveHundredPagesPrioritizesTheVisiblePageAndReleasesDistantImages() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        for (int i = 0; i < 510; i++) builder.AddPage(240, 300);
        File.WriteAllBytes(f.Source, builder.Build());
        var doc = new PdfiumDocumentService().Open(f.Source);
        var renderer = new DelayedOverview(new PageRenderService(doc));
        using var viewer = new PdfViewerViewModel(doc, renderer);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await viewer.OpenAsync(timeout.Token);
        viewer.SetZoom(1);
        Assert.Equal(300, viewer.Layout!.GetPageHeight(27));
        void Scroll(int page) => viewer.UpdateViewport(viewer.Layout!.GetPageTop(page) + 5, 150, 240);
        async Task Ready(int page)
        {
            while (viewer.Pages[page].Image is null) await Task.Delay(10, timeout.Token);
        }
        for (int page = 4; page <= 503; page++) Scroll(page);
        Assert.Equal(504, viewer.CurrentPage);
        renderer.Resume.SetResult();
        await Ready(503);
        var selected = viewer.Pages[503].Image;
        Assert.Equal(503, renderer.Started.First(i => i > 3));
        Assert.DoesNotContain(renderer.Started, i => i is >= 4 and <= 500);
        for (int n = 0; n < 8; n++) Scroll(503);
        await Ready(501);
        Assert.Single(renderer.Started, i => i == 501);
        Scroll(27);
        await Ready(27);
        Assert.Null(viewer.Pages[503].Image);
        Assert.All(viewer.Pages.Where(p => p.Image is not null), p => Assert.InRange(p.PageIndex, 25, 29));
        Scroll(503);
        await Ready(503);
        Assert.Same(selected, viewer.Pages[503].Image);
        Assert.Single(renderer.Started, i => i == 503);
    });

    [Fact]
    public Task NavigationAndThumbnailsUseThePrintedLabelsAndAcceptAnExplicitPhysicalPage() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        var objects = new List<(int, byte[])>
        {
            (1, B("<< /Type /Catalog /Pages 2 0 R /PageLabels << /Nums [0 << /S /r >> 2 << /S /D /St 1 >> 3 << /S /A /P (Anexo-) >>] >> >>")),
            (2, B("<< /Type /Pages /Count 4 /Kids [3 0 R 4 0 R 5 0 R 6 0 R] >>"))
        };
        for (int id = 3; id <= 6; id++) objects.Add((id, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 180 240] /Resources << >> >>")));
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write(objects);
        File.WriteAllBytes(f.Source, bytes);
        await f.Open();
        Assert.Equal("i", f.Vm.PageAddress);
        Assert.Equal(new[] { "i (1)", "ii (2)", "1 (3)", "Anexo-A (4)" }, f.Vm.Thumbnails!.Items.Select(i => i.Caption));
        foreach (var (entry, page, label) in new[] { ("1", 3, "1"), ("anexo-a", 4, "Anexo-A"), ("#1", 1, "i"), ("ii", 2, "ii") })
        {
            f.Vm.PageAddress = entry;
            f.Vm.GoToPageCommand.Execute(null);
            Assert.Equal(page, f.Vm.Viewer!.CurrentPage);
            Assert.Equal(label, f.Vm.PageAddress);
        }
        f.Vm.PageAddress = "Anexo-Z";
        f.Vm.GoToPageCommand.Execute(null);
        Assert.Equal(2, f.Vm.Viewer!.CurrentPage);
        Assert.Equal(bytes, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task KnockoutTransparencyShowsTheBackdropThroughTheOverlappingObject() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        static byte[] Stream(string value, string entries = "") => B($"<< {entries} /Length {value.Length} >>\nstream\n{value}\nendstream");
        const string paint = "1 0 0 rg 10 20 90 60 re f /Half gs 0 0 1 rg 60 30 70 40 re f";
        string Form(bool knockout) => "/Type /XObject /Subtype /Form /BBox [0 0 150 100] /Group << /S /Transparency /I true /CS /DeviceRGB /K " +
            (knockout ? "true" : "false") + " >> /Resources << /ExtGState << /Half << /ca 0.5 >> >> >>";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 3 /Kids [3 0 R 4 0 R 8 0 R] /MediaBox [0 0 150 100] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Group 6 0 R >> >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Group 7 0 R >> >> /Contents 5 0 R >>")),
            (5,Stream("/Group Do")), (6,Stream(paint,Form(true))), (7,Stream(paint,Form(false))),
            (8,B("<< /Type /Page /Parent 2 0 R /Rotate 90 /CropBox [12 10 142 90] /Resources << /XObject << /Group 6 0 R >> >> /Contents 5 0 R >>")) ]));
        await f.Open();
        using var renderer = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        foreach (int page in new[] { 0, 1 })
        {
            using var bitmap = renderer.RenderPage(page,1);
            Assert.Equal(SkiaSharp.SKColors.Red, bitmap.GetPixel(25,50));
            var blue = bitmap.GetPixel(115,50);
            Assert.InRange((int)blue.Red, 125, 130);
            Assert.InRange((int)blue.Green, 125, 130);
            var overlap = bitmap.GetPixel(80,50);
            Assert.InRange((int)overlap.Red, 125, 130);
            Assert.InRange((int)overlap.Green, page == 0 ? 125 : 0, page == 0 ? 130 : 1);
            Assert.InRange((int)overlap.Blue, page == 0 ? 254 : 125, page == 0 ? 255 : 130);
        }
        using var printed = renderer.RenderForPrint(0,2);
        Assert.InRange((int)printed.GetPixel(160,100).Green,125,130);
        using var full = renderer.RenderPage(2,2);
        var area = new SkiaSharp.SKRectI(25,45,145,233);
        using var tile = renderer.RenderRegion(2,2,area,default);
        var colors = new HashSet<SkiaSharp.SKColor>();
        for (int y=0; y<tile.Height; y+=5)
        for (int x=0; x<tile.Width; x+=5)
        {
            var pixel = tile.GetPixel(x,y);
            Assert.Equal(full.GetPixel(x+area.Left,y+area.Top),pixel);
            colors.Add(pixel);
        }
        Assert.True(colors.Count >= 3);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HidingCommentsPreservesLinksFieldsAndPageContentInOverviewAndTiles(bool knockout) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string text, string entries = "") =>
            B($"<< {entries} /Length {text.Length} >>\nstream\n{text}\nendstream");
        static byte[] Appearance(string color) => Stream(color + " rg 0 0 20 20 re f",
            "/Type /XObject /Subtype /Form /BBox [0 0 20 20] /Resources <<>>");
        string group = knockout ? "/Group << /S /Transparency /CS /DeviceRGB /K true >>" : "";
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] >> >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 120 60] /Resources << /XObject << /Art 12 0 R >> >> /Contents 4 0 R /Annots [5 0 R 6 0 R 7 0 R 11 0 R] >>")),
            (4,Stream("/Art Do")),
            (5,B("<< /Type /Annot /Subtype /Square /Rect [5 10 25 30] /F 4 /Contents (Revisar) /AP << /N 8 0 R >> >>")),
            (6,B("<< /Type /Annot /Subtype /Link /Rect [35 10 55 30] /Border [0 0 0] /F 4 /Dest [3 0 R /Fit] /AP << /N 9 0 R >> >>")),
            (7,B("<< /Type /Annot /Subtype /Widget /FT /Btn /Ff 65536 /T (Botao) /Rect [65 10 85 30] /F 4 /P 3 0 R /AP << /N 10 0 R >> >>")),
            (8,Appearance("1 0 0")), (9,Appearance("0 1 0")), (10,Appearance("0 0 1")),
            (11,B("<< /Type /Annot /Subtype /Square /Rect [5 35 25 55] /F 6 /AP << /N 8 0 R >> >>")),
            (12,Stream("0 0 0 rg 95 10 15 20 re f", $"/Type /XObject /Subtype /Form /BBox [0 0 120 60] {group} /Resources <<>>"))
        ]);
        File.WriteAllBytes(f.Source, original);
        Assert.Equal(knockout, PDFStudio.Core.Pdf.KnockoutGroups.OnPage(f.Source, 0, default));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1);
        viewer.UpdateViewport(0, 60, 120);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        foreach (bool show in new[] { true, false, true })
        {
            f.Vm.ShowComments = show;
            var thumbnail = f.Vm.Thumbnails!.Items[0];
            while (viewer.Pages[0].Image is null || thumbnail.Image is null) await Task.Delay(15, timeout.Token);
            var tile = await viewer.RenderDetailAsync(0, new(10, 5, 115, 55), timeout.Token);
            foreach (var (image, dx, dy, scale) in new[] { (viewer.Pages[0].Image!, 0, 0, 1d), (tile!, 10, 5, 1d),
                (thumbnail.Image!, 0, 0, thumbnail.Image!.PixelWidth / 120d) })
            {
                var bitmap = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                SKColor Sample(int x, int y)
                {
                    var pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect((int)(x * scale) - dx, (int)(y * scale) - dy, 1, 1), pixel, 4, 0);
                    return new SKColor(pixel[2], pixel[1], pixel[0], pixel[3]);
                }
                Assert.Equal(show ? SKColors.Red : SKColors.White, Sample(15, 40));
                Assert.Equal(SKColors.Lime, Sample(45, 40));
                Assert.Equal(SKColors.Blue, Sample(75, 40));
                Assert.Equal(SKColors.Black, Sample(100, 40));
                Assert.Equal(SKColors.White, Sample(15, 15));
            }
            using var document = f.Service.Open(viewer.SourcePath);
            using var printed = document.RenderForPrint(0, 1);
            Assert.Equal(SKColors.Red, printed.GetPixel(15,40));
        }
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task TogglingLineWeightsMatchesOverviewAndTilesAndPreservesPrintedStrokes() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        static byte[] Stream(string value, string entries = "") => B($"<< {entries} /Length {value.Length} >>\nstream\n{value}\nendstream");
        byte[] original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 160 120] /Contents 4 0 R /Resources << /XObject << /A 5 0 R >> >> >>")),
            (4,Stream("q /A Do Q 12 w 10 28 m 120 28 l S 1 0 0 rg 125 25 20 65 re f")),
            (5,Stream("8 w 10 90 m 120 90 l S","/Type /XObject /Subtype /Form /BBox [0 0 160 120] /Resources <<>>"))
        ]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1);
        viewer.UpdateViewport(0,120,160);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool weights in new[] { true, false, true })
        {
            viewer.ShowLineWeights = weights;
            while (viewer.Pages[0].Image is null) await Task.Delay(15, timeout.Token);
            var tile = await viewer.RenderDetailAsync(0, new(0,0,155,116), timeout.Token);
            foreach (var image in new[] { viewer.Pages[0].Image!, tile! })
            {
                var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                byte[] Pixel(int x, int y)
                {
                    var value = new byte[4];
                    pixels.CopyPixels(new Int32Rect(x,y,1,1), value, 4, 0);
                    return value;
                }
                foreach (var (y, width) in new[] { (30,8), (92,12) })
                {
                    var coverage = Enumerable.Range(y-10,20).Sum(row => 1-Pixel(70,row)[0]/255d);
                    Assert.InRange(coverage, weights ? width-.2 : .6, weights ? width+.2 : 1.5);
                }
                Assert.Equal(new byte[] {0,0,255,255}, Pixel(135,60));
            }
            using var document = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
            using var printed = document.RenderForPrint(0, 1);
            Assert.True(printed.GetPixel(70,95).Red < 5);
        }
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task ReadingColorsMatchInPageOverviewAndTilesAndLeaveOriginalColorsInThePdf() => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = builder.AddPage(180, 160);
        page.SetTextAndFillColor(0, 0, 0);
        page.DrawRectangle(new(10, 110), 50, 40, 0, true);
        File.WriteAllBytes(f.Source, builder.Build());
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1);
        viewer.UpdateViewport(0, 160, 180);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach (var colors in new[] {PageReadingColors.YellowOnBlack, PageReadingColors.WhiteOnBlack, PageReadingColors.BlackOnWhite, PageReadingColors.Original})
        {
            f.Vm.ReadingColors = colors;
            while (viewer.Pages[0].Image?.PixelWidth != 180) await Task.Delay(20, timeout.Token);
            var detail = await viewer.RenderDetailAsync(0, new(10, 10, 160, 90), timeout.Token);
            Assert.NotNull(detail);
            var ink = colors switch { PageReadingColors.YellowOnBlack => Colors.Yellow, PageReadingColors.WhiteOnBlack => Colors.White, _ => Colors.Black };
            var paper = colors is PageReadingColors.YellowOnBlack or PageReadingColors.WhiteOnBlack ? Colors.Black : Colors.White;
            Check(viewer.Pages[0].Image!, 25, 25, ink);
            Check(detail, 15, 15, ink);
            Check(viewer.Pages[0].Image!, 120, 40, paper);
            Check(detail, 110, 30, paper);
        }
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        static void Check(BitmapSource image, int x, int y, Color expected)
        {
            byte[] pixel = new byte[4];
            image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            Assert.Equal(expected, Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]));
        }
    });

    private sealed class UnavailablePage(IPageRenderService renderer) : IPageRenderService
    {
        public volatile bool Unavailable = true;
        public Task<SKBitmap> RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken) =>
            Unavailable && pageIndex == 0
                ? Task.FromException<SKBitmap>(new System.IO.IOException("Falha temporária na primeira página"))
                : renderer.RenderAsync(pageIndex, scale, cancellationToken);
    }

    [Fact]
    public Task AFailedPageCanBeRetriedWhileTheNextPageRemainsReadable() => Sta(async () =>
    {
        using var f = new Fixture();
        var doc = new PdfiumDocumentService().Open(f.Source);
        var renderer = new UnavailablePage(new PageRenderService(doc));
        using var viewer = new PdfViewerViewModel(doc, renderer);
        await viewer.OpenAsync();
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Width = 780, Height = 640, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            for (var n = 0; n < 300 && (!viewer.Pages[0].RenderFailed || viewer.Pages[1].Image is null); n++) await Task.Delay(20);
            Assert.Null(viewer.Pages[0].Image);
            Assert.NotNull(viewer.Pages[1].Image);
            var button = Assert.Single(Descendants<Button>(panel), b => b.IsVisible && Equals(b.Content, "Tentar novamente"));
            renderer.Unavailable = false;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var n = 0; n < 300 && viewer.Pages[0].Image is null; n++) await Task.Delay(20);
            Assert.NotNull(viewer.Pages[0].Image);
            Assert.False(viewer.Pages[0].RenderFailed);
            Assert.False(button.IsVisible);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(90)]
    [InlineData(270)]
    public Task RotatingOnlyTheViewKeepsPageHitTestingFitAndOriginalPdfOrientation(int rotation) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var original = File.ReadAllBytes(f.Source);
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Width = 880, Height = 520, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            viewer.DisplayMode = PdfPageDisplay.Single;
            viewer.GoToPage(2);
            viewer.FitPage();
            viewer.ViewRotation = rotation;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var graphic = Assert.Single(Descendants<Image>(panel), i => i.Name == "PageImage");
            var bounds = graphic.TransformToAncestor(panel).TransformBounds(new Rect(graphic.RenderSize));
            Assert.Equal(graphic.ActualHeight, bounds.Width, 2);
            Assert.Equal(graphic.ActualWidth, bounds.Height, 2);
            Assert.InRange(bounds.Width, 1, panel.ActualWidth + 1);
            Assert.InRange(bounds.Height, 1, panel.ActualHeight + 1);
            var local = new Point(graphic.ActualWidth * .4, graphic.ActualHeight * .6);
            var hit = panel.PageAt(graphic.TranslatePoint(local, panel));
            Assert.Equal(1, hit!.Value.Page.PageIndex);
            Assert.Equal(local.X, hit.Value.Local.X, 3);
            Assert.Equal(local.Y, hit.Value.Local.Y, 3);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            viewer.PreviousViewCommand.Execute(null);
            Assert.Equal(0, viewer.ViewRotation);
            viewer.NextViewCommand.Execute(null);
            Assert.Equal(rotation, viewer.ViewRotation);
            f.Vm.NewBookmarkTitle = "Observação";
            f.Vm.AddBookmarkCommand.Execute(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.Equal(rotation, f.Vm.Viewer!.ViewRotation);
            Assert.Equal(0, new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages[1].Rotation);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task RulersAndPointerMeasureDisplayedPageAndDraggingSnapsOnlyTheMovedText() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Width = 800, Height = 620, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            viewer.DisplayMode = PdfPageDisplay.Single;
            viewer.FitPage();
            viewer.IsEditMode = true;
            viewer.SelectAdjacentObject(1);
            var text = viewer.SelectedObject!;
            var original = text.BoundingBox;
            string value = text.CurrentText;
            double height = viewer.GetPageModel(0)!.HeightPt;
            viewer.ShowRulers = viewer.ShowPointerCoordinates = viewer.SnapToGrid = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            var layer = Assert.Single(Descendants<PageMeasurementLayer>(panel));
            Assert.True(layer.GridVisible && layer.RulersVisible);
            var bmp = new RenderTargetBitmap(60, 50, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(layer);
            var pixels = new byte[60 * 50 * 4];
            bmp.CopyPixels(pixels, 60 * 4, 0);
            Assert.Equal(255, pixels[(2 * 60 + 2) * 4 + 3]);
            Assert.Contains(pixels.Where((_, i) => i % 4 == 3), alpha => alpha is > 0 and < 255);
            var point = image.TranslatePoint(new Point(45 * viewer.Zoom, 60 * viewer.Zoom), panel);
            panel.UpdatePointerCoordinates(point);
            var badge = (TextBlock)panel.FindName("CoordinateText");
            Assert.Contains($"X {45:0.0} pt", badge.Text);
            Assert.Contains($"Y {60:0.0} pt", badge.Text);
            viewer.PreviewTextMove(37 * viewer.Zoom, 24 * viewer.Zoom, pointerDrag: true);
            viewer.FinishTextMove(true);
            var placed = text.BoundingBox;
            Assert.Equal(Math.Round((original.Left + 37) / 18) * 18, placed.Left, 3);
            Assert.Equal(Math.Round((height - original.Top + 24) / 18) * 18, height - placed.Top, 3);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(original, text.BoundingBox);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            var saved = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects.Single(t => t.OriginalText == value);
            Assert.Equal(placed.Left, saved.BoundingBox.Left, 2);
            Assert.Equal(placed.Top, saved.BoundingBox.Top, 2);
            Assert.True(f.Vm.Viewer!.SnapToGrid && f.Vm.Viewer.ShowPointerCoordinates);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(PdfPageDisplay.Facing, 6)]
    [InlineData(PdfPageDisplay.Continuous, 8)]
    public Task TogglingPageGapsChangesMeasuredSpaceAndSurvivesSave(PdfPageDisplay mode, int expected) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = panel, Left = -16000, Top = -16000, Width = 850, Height = 580,
            ShowActivated = false, ShowInTaskbar = false };
        async Task<double> MeasuredGap()
        {
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var pair = Descendants<Image>(panel).Where(i => i.Name == "PageImage")
                .OrderBy(i => ((PdfPageViewModel)i.DataContext).PageIndex).Take(2).ToArray();
            var a = pair[0].TranslatePoint(default, panel);
            var b = pair[1].TranslatePoint(default, panel);
            return mode == PdfPageDisplay.Facing ? b.X - a.X - pair[0].ActualWidth : b.Y - a.Y - pair[0].ActualHeight;
        }
        try
        {
            window.Show();
            viewer.DisplayMode = mode;
            viewer.SetZoom(.35);
            await Task.Delay(300);
            Assert.InRange(await MeasuredGap(), expected - 1.0, expected + 1.0);
            viewer.ShowPageGaps = false;
            Assert.InRange(Math.Abs(await MeasuredGap()), 0, 1);
            f.Vm.NewBookmarkTitle = "Conferido";
            f.Vm.AddBookmarkCommand.Execute(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.Viewer!.ShowPageGaps);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task RightHandCoverAndLastLeftHandPageFitAndKeepTheirPairingAfterSave() => Sta(async () =>
    {
        using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        for (int i = 0; i < 4; i++) pdf.AddPage(200, 300);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Width = 850, Height = 570, Content = panel, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        async Task<Image[]> Visible()
        {
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            return Descendants<Image>(panel).Where(i => i.Name == "PageImage").ToArray();
        }
        try
        {
            window.Show();
            await Visible();
            viewer.DisplayMode = PdfPageDisplay.Facing;
            viewer.ShowCoverPage = true;
            viewer.FitPage();
            var cover = Assert.Single(await Visible());
            Assert.Equal(1, ((PdfPageViewModel)cover.DataContext).PageNumber);
            Assert.InRange(cover.TranslatePoint(new Point(), panel).X, panel.ActualWidth * .48, panel.ActualWidth * .55);
            viewer.GoToNextPage();
            Assert.Equal(new[] { 2, 3 }, (await Visible()).Select(i => ((PdfPageViewModel)i.DataContext).PageNumber));
            viewer.GoToNextPage();
            var back = Assert.Single(await Visible());
            Assert.Equal(4, ((PdfPageViewModel)back.DataContext).PageNumber);
            Assert.True(back.TranslatePoint(new Point(), panel).X + back.ActualWidth < panel.ActualWidth * .53);
            viewer.GoToPreviousPage();
            Assert.Equal(new[] { 2, 3 }, (await Visible()).Select(i => ((PdfPageViewModel)i.DataContext).PageNumber));
            Assert.False(f.Vm.HasUnsavedEdits);
            f.Vm.NewBookmarkTitle = "Dupla";
            f.Vm.AddBookmarkCommand.Execute(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.True(f.Vm.Viewer!.ShowCoverPage);
            Assert.Equal(new[] { 2, 3 }, f.Vm.Viewer.DisplayedPages.Select(p => p.PageNumber));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task SingleAndFacingViewsFitNavigateRenderAndKeepTheSelectedSpreadAfterSave() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Width = 890, Height = 580, Content = panel, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        async Task<Image[]> VisiblePages()
        {
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            return Descendants<Image>(panel).Where(image => image.Name == "PageImage").ToArray();
        }
        try
        {
            window.Show();
            await VisiblePages();
            viewer.DisplayMode = PdfPageDisplay.Facing;
            viewer.GoToFirstPage();
            viewer.FitPage();
            var pair = (await VisiblePages()).OrderBy(image => ((PdfPageViewModel)image.DataContext).PageIndex).ToList();
            Assert.Equal(2, pair.Count);
            var left = pair[0].TranslatePoint(new Point(0, 0), panel);
            var right = pair[1].TranslatePoint(new Point(0, 0), panel);
            Assert.InRange(left.X, 0, 100);
            Assert.InRange(right.X, left.X + pair[0].ActualWidth - 1, panel.ActualWidth - pair[1].ActualWidth + 1);
            Assert.InRange(Math.Abs(left.Y - right.Y), 0, 1);
            viewer.GoToNextPage();
            Assert.Equal(2, ((PdfPageViewModel)Assert.Single(await VisiblePages()).DataContext).PageIndex);
            Assert.Equal(3, viewer.CurrentPage);
            viewer.GoToPreviousPage();
            Assert.Equal(2, (await VisiblePages()).Length);
            viewer.DisplayMode = PdfPageDisplay.Single;
            viewer.GoToPage(2);
            Assert.Equal(1, ((PdfPageViewModel)Assert.Single(await VisiblePages()).DataContext).PageIndex);
            viewer.DisplayMode = PdfPageDisplay.Facing;
            f.Vm.NewBookmarkTitle = "Página direita";
            f.Vm.AddBookmarkCommand.Execute(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Equal(PdfPageDisplay.Facing, f.Vm.Viewer!.DisplayMode);
            Assert.Equal(2, f.Vm.Viewer.CurrentPage);
            f.Vm.Viewer.DisplayMode = PdfPageDisplay.Continuous;
            Assert.Equal(3, f.Vm.Viewer.DisplayedPages.Count());
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task FittedPortraitPageStaysFullyVisibleBesideAWideDrawing() => Sta(async () =>
    {
        using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        pdf.AddPage(400, 600);
        pdf.AddPage(1600, 600);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Width = 720, Height = 510, Content = panel, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            var scroll = Assert.IsType<ScrollViewer>(FindScrollViewer(panel));
            viewer.FitHeight();
            viewer.GoToPage(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            scroll.ScrollToRightEnd();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            viewer.GoToPage(1);
            viewer.FitPage();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var page = Assert.Single(Descendants<Image>(panel), img => img.Name == "PageImage" &&
                img.DataContext is PdfPageViewModel { PageIndex: 0 });
            var surface = Descendants<ScrollContentPresenter>(scroll).First();
            var origin = page.TranslatePoint(new Point(), surface);
            Assert.InRange(origin.X, -1, surface.ActualWidth - page.ActualWidth + 1);
            Assert.InRange(origin.Y, -1, surface.ActualHeight - page.ActualHeight + 1);
            Assert.Equal(1, viewer.CurrentPage);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ViewerPaintsGradientsMasksType3AndFourImageCodecsAtTwoZoomLevels() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "graphics-rendering.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.UpdateViewport(0, 600, 850);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        foreach (var zoom in new[] { 1, 2 })
        {
            viewer.SetZoom(zoom);
            while (viewer.Pages[0].Image?.PixelWidth != 400 * zoom)
                await Task.Delay(30, timeout.Token);
            var bitmap = new FormatConvertedBitmap(viewer.Pages[0].Image, PixelFormats.Bgra32, null, 0);
            // Interior samples in the reference were independently rendered with Poppler at 72 dpi.
            Check(5, 36, 239, 0, 16);
            Check(73, 36, 22, 0, 233);
            Check(90, 36, 71, 0, 184);
            Check(120, 36, 231, 0, 24);
            Check(162, 34, 255, 255, 0);
            Check(165, 34, 0, 178, 0);
            Check(260, 36, 191, 191, 255);
            Check(300, 36, 64, 64, 255);
            Check(360, 36, 255, 127, 0);
            Check(356, 118, 76, 0, 153);
            Check(20, 118, 229, 20, 41);
            Check(62, 118, 24, 50, 225);
            Check(98, 118, 230, 20, 40);
            Check(144, 118, 25, 50, 225);
            foreach (int y in new[] { 118, 150 })
            foreach (int x in new[] { 182, 220, 262, 300 })
            {
                var color = (x is 182 or 300) == (y == 118) ? 255 : 0;
                Check(x, y, color, color, color);
            }

            void Check(int x, int y, int r, int g, int b)
            {
                var pixel = new byte[4];
                bitmap.CopyPixels(new Int32Rect(x * zoom, y * zoom, 1, 1), pixel, 4, 0);
                Assert.True(Math.Abs(pixel[2] - r) <= 10 && Math.Abs(pixel[1] - g) <= 10 && Math.Abs(pixel[0] - b) <= 10,
                    $"At {x},{y} (zoom {zoom}) expected RGB({r},{g},{b}), got ({pixel[2]},{pixel[1]},{pixel[0]}).");
            }
        }
    });

    [Fact]
    public Task ZoomAtPointerPreservesPageCoordinatesInBothDirections() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Content = panel, Width = 640, Height = 460, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            viewer.SetZoom(2);
            var scroll = Assert.IsType<ScrollViewer>(FindScrollViewer(panel));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (viewer.Pages[0].Width < viewer.PageSizes[0].Width * 1.98) await Task.Delay(20, limit.Token);
            scroll.ScrollToHorizontalOffset(250);
            scroll.ScrollToVerticalOffset(350);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var point = new Point(180, 140);
            Point Read()
            {
                var image = Assert.IsType<Image>(panel.InputHitTest(point));
                var local = panel.TranslatePoint(point, image);
                return new Point(local.X / image.ActualWidth, local.Y / image.ActualHeight);
            }
            var original = Read();
            foreach (var zoom in new[] { 3d, 1.75d })
            {
                panel.ZoomAt(point, zoom);
                while (Math.Abs(viewer.Pages[0].Width - viewer.PageSizes[0].Width * zoom) > 1)
                    await Task.Delay(20, limit.Token);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var actual = Read();
                Assert.InRange(Math.Abs(actual.X - original.X) * viewer.Pages[0].Width, 0, 2);
                Assert.InRange(Math.Abs(actual.Y - original.Y) * viewer.Pages[0].Height, 0, 2);
            }
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task DeepZoomRendersOnlyVisibleTilesAndKeepsTextSharpWhenPanning() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        using (var pdf = new PdfiumDocumentService().Open(f.Source))
        using (var full = pdf.RenderPage(0, 2))
        {
            var bounds = new SKRectI(110, 110, 720, 620);
            using var region = pdf.RenderRegion(0, 2, bounds, default);
            var expected = full.Bytes;
            var actual = region.Bytes;
            for (int row = 0; row < region.Height; row++)
                Assert.True(expected.AsSpan((bounds.Top + row) * full.RowBytes + bounds.Left * 4, region.Width * 4)
                    .SequenceEqual(actual.AsSpan(row * region.RowBytes, region.Width * 4)));
            Assert.Contains(actual, value => value < 128);
        }
        var panel = new PdfViewerControl { DataContext = f.Vm.Viewer };
        var host = new Window { Content = panel, Width = 640, Height = 460, Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var viewer = f.Vm.Viewer!;
            viewer.SetZoom(32);
            var scroll = Assert.IsType<ScrollViewer>(FindScrollViewer(panel));
            scroll.ScrollToTop();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            async Task<ImageDrawing[]> VisibleTiles(double minX)
            {
                while (true)
                {
                    await Task.Delay(40, timeout.Token);
                    host.UpdateLayout();
                    var frame = new RenderTargetBitmap(640, 460, 96, 96, PixelFormats.Pbgra32);
                    frame.Render(panel);
                    var drawings = Descendants<PdfDetailLayer>(panel).SelectMany(layer =>
                        VisualTreeHelper.GetDrawing(layer)?.Children.OfType<ImageDrawing>() ?? []).ToArray();
                    if (drawings.Any(tile => tile.Rect.Left >= minX)) return drawings;
                }
            }
            var before = await VisibleTiles(0);
            Assert.All(before, tile => Assert.InRange(((BitmapSource)tile.ImageSource).PixelWidth, 1, 768));
            scroll.ScrollToHorizontalOffset(3400);
            var after = await VisibleTiles(2500);
            Assert.All(after, tile => Assert.True(tile.Rect.Left > 1000));
            Assert.True(viewer.Pages[0].Image!.PixelWidth <= 2560);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task ViewerLoadedBeforeOpeningFollowsNavigationAndDetachesOldDocument() => Sta(async () =>
    {
        using var first = new Fixture();
        using var second = new Fixture();
        var panel = new PdfViewerControl();
        var host = new Window
        {
            Content = panel, Width = 650, Height = 450,
            Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false
        };
        try
        {
            host.Show();
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await first.Open();
            panel.DataContext = first.Vm.Viewer;
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var list = Assert.IsType<ListBox>(panel.FindName("PageList"));
            var scroll = FindScrollViewer(list);
            Assert.NotNull(scroll);
            Assert.True(scroll.ScrollableHeight > scroll.ViewportHeight);
            Assert.Equal(0, scroll.VerticalOffset);

            first.Vm.Viewer!.ScrollToPage(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(scroll.VerticalOffset > scroll.ViewportHeight,
                "Opening after Loaded must connect model navigation to the actual ScrollViewer.");

            await second.Open();
            panel.DataContext = second.Vm.Viewer;
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, scroll.VerticalOffset);
            second.Vm.Viewer!.ScrollToPage(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var offset = scroll.VerticalOffset;
            Assert.True(offset > scroll.ViewportHeight);
            first.Vm.Viewer.ScrollToPage(0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(offset, scroll.VerticalOffset);
            second.Vm.Viewer.ScrollToPage(0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, scroll.VerticalOffset);
        }
        finally { host.Close(); }
    });

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }
}
