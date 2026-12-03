using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task RulerPreferencesControlSavedDragAndNumericTextPositions() => Sta(async () =>
    {
        await using var scope = new Fixture();
        string path = Path.Combine(scope.Folder, "preferences.json");
        File.WriteAllText(path, """{"GridIntervalPt":"antigo","GuideInk":{},"RulerUnits":"desconhecida"}""");
        var history = new DocumentHistory(path);
        await using var f = new Fixture(history);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        Assert.Equal(new PageGridSettings(), viewer.GridSettings);
        var dialog = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        Exception? error = null;
        dialog.Loaded += (_, _) =>
        {
            try
            {
                dialog.Categories.SelectedItem = dialog.GridTab;
                dialog.UnitChoice.SelectedValue = "Millimeters";
                Assert.Equal(6.35, double.Parse(dialog.GridInterval.Text), 8);
                dialog.GridInterval.Text = "0";
                dialog.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Visible, dialog.ValidationMessage.Visibility);
                Assert.Equal(new PageGridSettings(), history.Read().GridSettings);
                dialog.GridInterval.Text = "12,7";
                dialog.UnitChoice.SelectedValue = "Inches";
                Assert.Equal(.5, double.Parse(dialog.GridInterval.Text), 8);
                dialog.UnitChoice.SelectedValue = "Millimeters";
                new DocumentHistory(path).SetDocumentPreferences(null, null, guideColor: GuideColor.Magenta);
                dialog.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { error = ex; dialog.Close(); }
        };
        dialog.ShowDialog();
        if (error != null) throw error;
        var settings = viewer.GridSettings;
        Assert.Equal(RulerUnit.Millimeters, settings.Unit);
        Assert.Equal(GuideColor.Magenta, settings.Color);
        Assert.Equal(36, settings.SpacingPt, 8);
        Assert.Equal(settings, new DocumentHistory(path).Read().GridSettings);

        var inspector = new ObjectInspectorPanel { DataContext = viewer, Width = 255 };
        var panel = new PdfViewerControl { DataContext = viewer };
        var layout = new DockPanel();
        DockPanel.SetDock(inspector, Dock.Right);
        layout.Children.Add(inspector);
        layout.Children.Add(panel);
        var window = new Window { Content = layout, Width = 960, Height = 660, Left = -16000, ShowInTaskbar = false };
        try
        {
            window.Show();
            viewer.DisplayMode = PdfPageDisplay.Single;
            viewer.SetZoom(1, true);
            viewer.IsEditMode = true;
            viewer.SelectAdjacentObject(1);
            var text = viewer.SelectedObject!;
            var start = text.BoundingBox;
            double height = viewer.GetPageModel(text.PageIndex)!.HeightPt;
            var left = (TextBox)inspector.FindName("TextLeft");
            var top = (TextBox)inspector.FindName("TextTop");
            viewer.ShowRulers = viewer.ShowPointerCoordinates = viewer.SnapToGrid = true;
            viewer.SetGuides([new PageGuide(true, 83)]);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var layer = Assert.Single(Descendants<PageMeasurementLayer>(panel));
            Assert.Equal(settings, layer.GridSettings);
            var bitmap = new RenderTargetBitmap(110, 80, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(layer);
            var pixels = new byte[110 * 80 * 4];
            bitmap.CopyPixels(pixels, 440, 0);
            Assert.Contains(new[] { 82, 83 }, x => {
                int i = (50 * 110 + x) * 4;
                return pixels[i] > 0 && pixels[i] == pixels[i+2] && pixels[i+1] == 0;
            });
            viewer.SetGuides([]);
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            using var renderTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (image.Source is null || !image.IsArrangeValid ||
                   panel.PageAt(image.TranslatePoint(new Point(72, 36), panel)) is null)
                await Task.Delay(25, renderTimeout.Token);
            panel.UpdatePointerCoordinates(image.TranslatePoint(new Point(72, 36), panel));
            Assert.Contains($"X {25.4:0.0} mm", ((TextBlock)panel.FindName("CoordinateText")).Text);
            viewer.PreviewTextMove(42, 30, pointerDrag: true);
            Assert.True(viewer.FinishTextMove(true));
            var drag = text.BoundingBox;
            Assert.Equal(Math.Round((start.Left + 42) / 36) * 36, drag.Left, 3);
            Assert.Equal(Math.Round((height - start.Top + 30) / 36) * 36, height - drag.Top, 3);
            Assert.Equal(drag.Left * 25.4 / 72, double.Parse(left.Text), 4);
            Assert.Equal("Esquerda (mm)", ((TextBlock)inspector.FindName("LeftLabel")).Text);
            left.Text = "25,4";
            top.Text = "38,1";
            await viewer.PositionSelectedTextCommand.ExecuteAsync(null);
            Assert.Equal(72, text.BoundingBox.Left, 3);
            Assert.Equal(108, height - text.BoundingBox.Top, 3);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(drag.Left, text.BoundingBox.Left, 3);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            var saved = new PdfAnalyzer().Analyze(f.Source).Pages[text.PageIndex].TextObjects.Single(t => t.OriginalText == text.CurrentText);
            Assert.Equal(drag.Left, saved.BoundingBox.Left, 2);
            Assert.Equal(drag.Top, saved.BoundingBox.Top, 2);
            Assert.Equal(text.Font?.BaseFont, saved.Font?.BaseFont);
            await f.WaitForAnalysis();
            var reopened = f.Vm.Viewer!;
            Assert.Equal(settings, reopened.GridSettings);
            reopened.IsEditMode = true;
            reopened.SetZoom(1, true);
            reopened.SelectObjectAt(saved.PageIndex, saved.BoundingBox.CenterX * reopened.Zoom, (height - saved.BoundingBox.CenterY) * reopened.Zoom);
            Assert.Equal(text.CurrentText, reopened.SelectedObject?.CurrentText);
            inspector.DataContext = reopened;
            left.Text = "25,4";
            top.Text = "38,1";
            await reopened.PositionSelectedTextCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            var exact = new PdfAnalyzer().Analyze(f.Source).Pages[saved.PageIndex].TextObjects.Single(t => t.OriginalText == text.CurrentText);
            Assert.Equal(72, exact.BoundingBox.Left, 2);
            Assert.Equal(108, height - exact.BoundingBox.Top, 2);
            Assert.Equal(saved.Font?.BaseFont, exact.Font?.BaseFont);
            Assert.Equal(saved.FontSize, exact.FontSize, 4);
        }
        finally { window.Close(); }
    });
}
