using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ResizingPaperKeepsTheChosenCornerAndTheEditablePageContents() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "padded-rotated-link.pdf");
        await f.Open();
        var oldBytes = File.ReadAllBytes(f.Source);
        var expectedPaper = new PDFStudio.DocumentModel.ModelBounds(10, 20, 360, 252);
        string direct = Path.Combine(f.Folder, "papel.pdf");
        PDFStudio.Analysis.PdfPageResizing.Apply(f.Source, direct, new(88.9, 127, 0, 0, [1]), default);
        Assert.Equal(expectedPaper, new PDFStudio.Analysis.PdfAnalyzer().Analyze(direct).Pages[0].CropBox);
        await f.Vm.ChangePagePaperAsync((size, number, count) =>
        {
            Assert.Equal(200, size.Width, 3); Assert.Equal(300, size.Height, 3);
            var window = new PDFStudio.App.PagePaperWindow(size, number, count) { Left = -16000, Top = -16000, ShowInTaskbar = false };
            window.Loaded += (_, _) =>
            {
                window.Format.SelectedIndex = 1;
                Assert.Equal("210", window.WidthMm.Text);
                window.WidthMm.Text = "88,9"; // 252 pt
                window.HeightMm.Text = "127"; // 360 pt
                window.Anchor.SelectedIndex = 1;
                window.Pages.Text = "1";
                Descendants<Button>(window).Single(b => Equals(b.Content, "Aplicar")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            Assert.True(window.ShowDialog());
            return window.Paper;
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(oldBytes, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        var pages = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages;
        Assert.Equal(expectedPaper, pages[0].CropBox);
        Assert.Equal(pages[0].CropBox, pages[0].MediaBox);
        Assert.Equal(400, pages[1].WidthPt, 2);
        using var pdf = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        Assert.Equal(252, pdf.GetPageSize(0).Width, 3);
        var link = Assert.Single(pdf.GetAnnotationBounds(0));
        Assert.Equal(201, link.Left);
        Assert.Equal(168, link.Top);
    });

    [Fact]
    public Task ShowingPrintBoxesDrawsTheRotatedArtTrimAndBleedBoundsWithoutEditing() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")), (2, B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /Rotate 90 /MediaBox [0 0 400 300] /CropBox [10 20 310 220] /TrimBox [40 50 280 200] /BleedBox [25 30 305 210] /ArtBox [55 60 250 185] /Resources << >> >>"))]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var control = new PdfViewerControl { DataContext = viewer };
        var host = new Window { Content = control, Width = 640, Height = 440, Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            viewer.ShowPrintBoxes = true;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            PrintBoxOverlay? overlay;
            while ((overlay = Descendants<PrintBoxOverlay>(control).FirstOrDefault(x => x.Boxes.Count == 3)) is null)
                await Task.Delay(20, timeout.Token);
            var trim = Assert.Single(overlay.Boxes, b => b.Kind == PDFStudio.Rendering.PrintBoxKind.Trim).Fraction;
            Assert.Equal(.15, trim.X, 4); Assert.Equal(.10, trim.Y, 4);
            Assert.Equal(.75, trim.Width, 4); Assert.Equal(.80, trim.Height, 4);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var drawings = System.Windows.Media.VisualTreeHelper.GetDrawing(overlay)!.Children.OfType<System.Windows.Media.GeometryDrawing>().ToArray();
            Assert.Equal(3, drawings.Length);
            var rect = Assert.Single(drawings, d => d.Pen.Brush == System.Windows.Media.Brushes.ForestGreen).Geometry.Bounds;
            Assert.Equal(trim.X * overlay.ActualWidth, rect.X, 3);
            viewer.ShowPrintBoxes = false;
            Assert.False(overlay.IsVisible);
            Assert.Empty(overlay.Boxes);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { host.Close(); }
    });

    [Theory]
    [InlineData(0, 70, 40, 250, 160)]
    [InlineData(90, 100, 60, 280, 180)]
    public Task DraggingACropOnAnAlreadyCroppedRotatedPageKeepsTheVisibleRectangle(int viewRotation, int left, int bottom, int right, int top) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "padded-rotated-link.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.ViewRotation = viewRotation;
        await f.Vm.CropPageBySelectionAsync(_ => null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.CropPageBySelectionAsync(frame =>
        {
            var picker = new PDFStudio.App.ScreenRegionWindow(frame);
            try
            {
                picker.SelectArea(new Point(frame.PixelWidth * .7, frame.PixelHeight * .8),
                    new Point(frame.PixelWidth * .1, frame.PixelHeight * .2));
                return picker.SelectedFraction;
            }
            finally { picker.Close(); }
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        f.Vm.UndoCommand.Execute(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var pages = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages;
        var box = pages[0].CropBox;
        Assert.Equal(left, box.Left, 2);
        Assert.Equal(bottom, box.Bottom, 2);
        Assert.Equal(right, box.Right, 2);
        Assert.Equal(top, box.Top, 2);
        Assert.Equal(400, pages[1].WidthPt, 2);
    });

    [Fact]
    public Task TrimWhiteMarginsOnMovedRotatedPageKeepsFaintInkAndInvisibleLink() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "padded-rotated-link.pdf");
        await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        thumbs.SelectedIndex = 1;
        await f.Vm.RemoveWhiteMarginsCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        thumbs.SelectedIndex = 0;
        thumbs.Items[0].IsSelected = true;
        thumbs.Items[1].IsSelected = false;
        thumbs.MoveSelectionTo(1);
        thumbs.SelectedIndex = 1;
        await f.Vm.RemoveWhiteMarginsCommand.ExecuteAsync(null);
        Assert.Contains("removidas", f.Vm.StatusText);
        f.Vm.UndoCommand.Execute(null);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var pages = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages;
        Assert.Equal(400, pages[0].WidthPt, 2);
        var box = pages[1].CropBox;
        Assert.InRange(box.Left, 59.9, 60.1);
        Assert.InRange(box.Bottom, 46.9, 47.1);
        Assert.InRange(box.Right, 240.9, 241.1);
        Assert.InRange(box.Top, 168.9, 169.1);
        using var saved = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        var link = Assert.Single(saved.GetAnnotationBounds(1));
        Assert.Equal(201, link.Left);
        Assert.Equal(168, link.Top);
    });

    [Fact]
    public Task DraggingNonAdjacentThumbnailsKeepsTheirOrderAndMultiDuplicateSurvivesReopen() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var thumbnails = f.Vm.Thumbnails!;
        var before = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages
            .Select(page => string.Join(" ", page.TextObjects.Select(item => item.OriginalText))).ToArray();
        thumbnails.Items[0].IsSelected = true;
        thumbnails.Items[1].IsSelected = false;
        thumbnails.Items[2].IsSelected = true;
        thumbnails.MoveSelectionTo(1);
        Assert.Equal(new[] { 1, 0, 2 }, thumbnails.Items.Select(item => item.PageIndex));
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(new[] { 0, 1, 2 }, thumbnails.Items.Select(item => item.PageIndex));
        thumbnails.Items[0].IsSelected = true;
        thumbnails.Items[1].IsSelected = false;
        thumbnails.Items[2].IsSelected = true;
        thumbnails.DuplicateCommand.Execute(null);
        f.Vm.UndoCommand.Execute(null);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = new PDFStudio.Analysis.PdfAnalyzer().Analyze(f.Source).Pages
            .Select(page => string.Join(" ", page.TextObjects.Select(item => item.OriginalText))).ToArray();
        Assert.Equal(new[] { before[0], before[1], before[2], before[0], before[2] }, saved);
    });

    [Fact]
    public Task DuplicatePageWithAFormKeepsTheFieldAndBothWidgetAppearancesAfterEditing() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "form-private-font.pdf");
        await f.Open();
        f.Vm.Thumbnails!.Items[0].IsSelected = true;
        f.Vm.Thumbnails.DuplicateCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal(2, f.Vm.Viewer!.PageCount);
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((f.Vm.IsClassifying || f.Vm.IsIndexing) && DateTime.UtcNow < until) await Task.Delay(20);
        var fields = f.Vm.FormFields.OrderBy(item => item.PageIndex).ToArray();
        Assert.Equal(2, fields.Length);
        Assert.NotEqual(fields[0].WidgetObjectNumber, fields[1].WidgetObjectNumber);
        Assert.True(fields[0].ParentFieldObjectNumber > 0);
        Assert.Equal(fields[0].ParentFieldObjectNumber, fields[1].ParentFieldObjectNumber);
        f.Vm.SelectedFormField = fields[1];
        f.Vm.FormFieldEditValue = "ΩÁ";
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.All(PDFStudio.Core.Forms.AcroFormEngine.ReadFields(f.Source), field => Assert.Equal("ΩÁ", field.Value));
        using var pdf = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        using var first = pdf.RenderPage(0, 2);
        using var second = pdf.RenderPage(1, 2);
        Assert.True(first.GetPixelSpan().SequenceEqual(second.GetPixelSpan()));
    });

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public Task PageMoveMenuUsesOneUndoableCommand(int direction) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var panel = new ThumbnailsPanel { DataContext = f.Vm.Thumbnails };
        var host = new Window { Content = panel, Width = 170, Height = 650,
            Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            var list = Assert.IsAssignableFrom<ListBox>(panel.FindName("ThumbList"));
            list.SelectedIndex = direction < 0 ? 2 : 0;
            var container = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex));
            var menu = container.ContextMenu!;
            menu.PlacementTarget = container;
            menu.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var header = direction < 0 ? "Mover página para cima" : "Mover página para baixo";
            var action = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));
            Assert.NotNull(action.Command);
            Assert.True(action.Command.CanExecute(null));
            action.Command.Execute(null);
            menu.IsOpen = false;
            Assert.Equal(direction < 0 ? new[] { 0, 2, 1 } : new[] { 1, 0, 2 },
                f.Vm.Thumbnails!.Items.Select(item => item.PageIndex));
            Assert.Equal(1, f.Vm.Viewer!.Stack!.UndoCount);
            Assert.True(f.Vm.SaveCommand.CanExecute(null));
            f.Vm.UndoCommand.Execute(null);
            Assert.Equal(new[] { 0, 1, 2 }, f.Vm.Thumbnails.Items.Select(item => item.PageIndex));
        }
        finally { host.Close(); }
    });
}
