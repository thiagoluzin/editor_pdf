using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;
using SkiaSharp;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(-1, 1, 0)]
    [InlineData(1, -1, 90)]
    public Task DraggingTextAtZoomScrollsUnderAStationaryPointerAndSavesThePreviewedPosition(int horizontal, int vertical, int rotation) => Sta(async () =>
    {
        using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.TimesBoldItalic);
        var sheet = builder.AddPage(720, 540);
        sheet.AddText("Mover", 16, new(350, 280), font);
        sheet.AddText("Fixo", 12, new(40, 40), font);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Width = 540, Height = 360, Content = panel, Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            viewer.ViewRotation = rotation;
            viewer.SetZoom(2);
            viewer.IsEditMode = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            var scroll = Descendants<ScrollViewer>((ListBox)panel.FindName("PageList")).First();
            var page = viewer.GetPageModel(0)!;
            var text = page.TextObjects.Single(t => t.OriginalText == "Mover");
            var fixedBox = page.TextObjects.Single(t => t.OriginalText == "Fixo").BoundingBox;
            var box = text.BoundingBox;
            var grab = new Point(box.CenterX * viewer.Zoom, (page.HeightPt - box.CenterY) * viewer.Zoom);
            using var layout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (scroll.ScrollableWidth < 500 || scroll.ScrollableHeight < 400 || Math.Abs(image.ActualWidth - 1440) > 1)
                await Task.Delay(20, layout.Token);
            var at = image.TranslatePoint(grab, scroll);
            double startLeft = Math.Clamp(scroll.HorizontalOffset + at.X - scroll.ViewportWidth / 2, 0, scroll.ScrollableWidth);
            double startTop = Math.Clamp(scroll.VerticalOffset + at.Y - scroll.ViewportHeight / 2, 0, scroll.ScrollableHeight);
            scroll.ScrollToHorizontalOffset(startLeft);
            scroll.ScrollToVerticalOffset(startTop);
            while (Math.Abs(scroll.HorizontalOffset - startLeft) > 1 || Math.Abs(scroll.VerticalOffset - startTop) > 1)
                await Task.Delay(20, layout.Token);
            panel.BeginTextDrag(image, 0, grab, false);
            var smallMove = image.TranslatePoint(new Point(grab.X + 30, grab.Y), panel);
            panel.UpdateTextDrag(smallMove);
            var preview = viewer.Pages[0].ObjectOverlays.Single(o => o.ObjectId == text.Id);
            Assert.InRange(Math.Abs(preview.Points.Min(p => p.X) - (box.Left * viewer.Zoom + 30)), 0, 1);
            ((ListBox)panel.FindName("PageList")).RaiseEvent(new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            Assert.InRange(Math.Abs(preview.Points.Min(p => p.X) - box.Left * viewer.Zoom), 0, 1);
            Assert.False(f.Vm.HasUnsavedEdits);
            panel.BeginTextDrag(image, 0, grab, false);
            panel.UpdateTextDrag(smallMove);
            viewer.IsEditMode = false;
            await panel.EndTextDragAtAsync(smallMove);
            Assert.Equal(box, text.BoundingBox);
            Assert.False(f.Vm.HasUnsavedEdits);
            viewer.IsEditMode = true;
            var left = scroll.HorizontalOffset;
            var top = scroll.VerticalOffset;
            var viewport = Descendants<ScrollContentPresenter>(scroll).First();
            var pointer = viewport.TranslatePoint(new Point(horizontal > 0 ? viewport.ActualWidth - 12 : 12,
                vertical == 0 ? viewport.ActualHeight / 2 : vertical > 0 ? viewport.ActualHeight - 12 : 12), panel);
            panel.BeginTextDrag(image, 0, grab, false);
            panel.UpdateTextDrag(pointer);
            var until = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < until && ((scroll.HorizontalOffset - left) * horizontal < 50 ||
                   vertical != 0 && (scroll.VerticalOffset - top) * vertical < 50)) await Task.Delay(15);
            Assert.True((scroll.HorizontalOffset - left) * horizontal >= 50 && (vertical == 0 || (scroll.VerticalOffset - top) * vertical >= 50),
                $"Scroll {left},{top} → {scroll.HorizontalOffset},{scroll.VerticalOffset} / {scroll.ScrollableWidth},{scroll.ScrollableHeight}; " +
                $"viewport {scroll.ViewportWidth}×{scroll.ViewportHeight}, cursor {pointer}, captura {System.Windows.Input.Mouse.Captured}, seleção {viewer.SelectedObjectId}.");
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Equal(box, text.BoundingBox);
            var hit = panel.PageAt(pointer);
            var local = panel.TranslatePoint(pointer, image);
            Assert.True(hit.HasValue, $"Ponteiro {pointer}, folha {local} em {image.RenderSize}, alvo {panel.InputHitTest(pointer)}, rolagem {scroll.HorizontalOffset},{scroll.VerticalOffset}.");
            var delta = hit.Value.Local - grab;
            var overlay = viewer.Pages[0].ObjectOverlays.Single(o => o.ObjectId == text.Id);
            Assert.InRange(Math.Abs(overlay.Points.Min(p => p.X) - (box.Left * viewer.Zoom + delta.X)), 0, 1);
            Assert.InRange(Math.Abs(overlay.Points.Min(p => p.Y) - ((page.HeightPt - box.Top) * viewer.Zoom + delta.Y)), 0, 1);
            var expected = box.Offset(delta.X / viewer.Zoom, -delta.Y / viewer.Zoom);
            await panel.EndTextDragAtAsync(pointer);
            Assert.Equal(expected.Left, text.BoundingBox.Left, 3);
            Assert.Equal(expected.Bottom, text.BoundingBox.Bottom, 3);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(box, text.BoundingBox);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
            var moved = saved.Single(t => t.OriginalText == "Mover");
            Assert.Equal(expected.Left, moved.BoundingBox.Left, 2);
            Assert.Equal(expected.Bottom, moved.BoundingBox.Bottom, 2);
            Assert.Equal(text.Font!.BaseFont, moved.Font!.BaseFont);
            Assert.Equal(fixedBox, saved.Single(t => t.OriginalText == "Fixo").BoundingBox);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task EditingImmediatelyAfterADropKeepsTheMovedWordVisibleAndLeavesItsNamesakeAlone() => Sta(async () =>
    {
        await using var f = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.TimesBoldItalic);
        builder.AddPage(760, 660).AddText("Total", 16, new(75, 570), font);
        builder.AddPage(760, 660).AddText("Total", 16, new(80, 590), font);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl();
        panel.SetBinding(FrameworkElement.DataContextProperty, new System.Windows.Data.Binding("Viewer") { Source = f.Vm });
        var window = new Window { Width = 525, Height = 375, Content = panel, Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            viewer.DisplayMode = PdfPageDisplay.Single;
            viewer.SetZoom(2);
            viewer.IsEditMode = true;
            var source = viewer.GetPageModel(0)!;
            var selected = Assert.Single(source.TextObjects);
            var old = Assert.Single(viewer.GetPageModel(1)!.TextObjects).BoundingBox;
            var scroll = Descendants<ScrollViewer>((ListBox)panel.FindName("PageList")).First();
            Image? Page(int index) => Descendants<Image>(panel).FirstOrDefault(image => image.Name == "PageImage" &&
                image.DataContext is PdfPageViewModel m && m.PageIndex == index && image.Source != null);
            await WaitFor(() => Page(0) is { ActualWidth: > 1400 });
            var grab = new Point(selected.BoundingBox.CenterX * 2, (660 - selected.BoundingBox.CenterY) * 2);
            panel.BeginTextDrag(Page(0)!, 0, grab, false);
            Assert.Same(selected, viewer.SelectedObject);
            viewer.GoToPage(2);
            await WaitFor(() => Page(1) is { ActualWidth: > 1400 });
            scroll.ScrollToHorizontalOffset(800);
            scroll.ScrollToVerticalOffset(820);
            await WaitFor(() => scroll.VerticalOffset > 800 && scroll.HorizontalOffset >= 790);
            var pointer = scroll.TranslatePoint(new Point(scroll.ViewportWidth / 2, scroll.ViewportHeight / 2), panel);
            panel.UpdateTextDrag(pointer);
            Assert.NotNull(viewer.Pages[1].TransferPreview);
            await panel.EndTextDragAtAsync(pointer);
            var reopened = f.Vm.Viewer!;
            var moved = Assert.IsType<TextObject>(reopened.SelectedObject);
            var box = moved.BoundingBox;
            Assert.True(box.CenterX > 400 && box.CenterY < 300);
            static UglyToad.PdfPig.Core.PdfPoint FirstMovedGlyph(string path)
            {
                using var document = UglyToad.PdfPig.PdfDocument.Open(path);
                return Assert.Single(document.GetPage(2).Letters, l => l.Value == "T" && l.StartBaseLine.X > 400).StartBaseLine;
            }
            var beforeNudge = FirstMovedGlyph(reopened.SourcePath);
            await WaitFor(() => Page(1) is { ActualWidth: > 1400 });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var visible = Page(1)!.TranslatePoint(new(box.CenterX * reopened.Zoom, (660 - box.CenterY) * reopened.Zoom), scroll);
            Assert.InRange(Math.Abs(visible.X - scroll.ViewportWidth / 2), 0, 2);
            Assert.InRange(Math.Abs(visible.Y - scroll.ViewportHeight / 2), 0, 2);
            Assert.True(reopened.NudgeSelectedObject(10, 0));
            reopened.EditSelectedTextCommand.Execute(null);
            var draft = Assert.IsType<InlineTextEdit>(reopened.TextDraft);
            draft.Text = "Taxas";
            Assert.True(reopened.CommitInlineEdit(), reopened.EditMessage);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
            var pages = new PdfAnalyzer().Analyze(f.Source).Pages;
            Assert.Empty(pages[0].TextObjects);
            var changed = Assert.Single(pages[1].TextObjects, t => t.CurrentText == "Taxas");
            Assert.Equal(selected.Font?.BaseFont, changed.Font?.BaseFont);
            Assert.Equal(selected.FontSize, changed.FontSize, 2);
            var afterNudge = FirstMovedGlyph(f.Source);
            Assert.Equal(beforeNudge.X + 10, afterNudge.X, 2);
            Assert.Equal(beforeNudge.Y, afterNudge.Y, 2);
            Assert.Equal(box.Left + 10, moved.BoundingBox.Left, 2);
            Assert.Equal(old, Assert.Single(pages[1].TextObjects, t => t.CurrentText == "Total").BoundingBox);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task CopyAndPasteObjectPreviewsUseTheReorderedPagesAndTheirUnsavedRotation() => Sta(async () =>
    {
        using var f = new Fixture();
        var doc = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = doc.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.TimesBoldItalic);
        foreach (var (name, red, blue) in new[] { ("Primeiro", (byte)255, (byte)0), ("Segundo", (byte)0, (byte)255) })
        {
            var sheet = doc.AddPage(240, 320);
            sheet.SetTextAndFillColor(red, 0, blue);
            sheet.DrawRectangle(new(0, 0), 240, 320, 0, true);
            sheet.SetTextAndFillColor((byte)0, (byte)0, (byte)0);
            sheet.AddText(name, 16, new(30, 200), font);
        }
        var original = doc.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        thumbs.SelectedIndex = 0;
        thumbs.RotateClockwiseCommand.Execute(null);
        thumbs.SelectedIndex = 1;
        thumbs.MoveSelectionTo(0);
        f.Vm.Viewer!.GoToPage(1);
        static byte[] Colour(System.Windows.Media.Imaging.BitmapSource image)
        {
            var pixels = new byte[4];
            image.CopyPixels(new Int32Rect(12, 12, 1, 1), pixels, 4, 0);
            return pixels;
        }
        await f.Vm.CopyPageObjectsAsync((preview, items) =>
        {
            Assert.Equal(1, preview.Geometry.PageIndex);
            Assert.Equal(90, preview.Geometry.Rotation);
            Assert.True(preview.Background.PixelWidth > preview.Background.PixelHeight);
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, Colour(preview.Background));
            return new([Assert.Single(items, row => row.Label == "Primeiro")], false);
        });
        Assert.True(f.Vm.HasCopiedPageObjects, f.Dialogs.LastMessage);
        f.Vm.Viewer!.GoToPage(1);
        await f.Vm.PastePageObjectsAsync((preview, _, _) =>
        {
            Assert.Equal(0, preview.Geometry.PageIndex);
            Assert.Equal(new byte[] { 255, 0, 0, 255 }, Colour(preview.Background));
            return new(new(140,180), false);
        });
        Assert.True(f.Vm.NextUndoDescription == "Colar objetos", f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var result = new PdfAnalyzer().Analyze(f.Source).Pages;
        Assert.Equal(new[] { "Primeiro", "Segundo" }, result[0].TextObjects.Select(t => t.OriginalText).Order().ToArray());
        Assert.Equal("Primeiro", Assert.Single(result[1].TextObjects).OriginalText);
        Assert.Equal(90, result[1].Rotation);
    });

    [Theory]
    [InlineData(0,90,false)] [InlineData(90,270,false)] [InlineData(0,90,true)]
    [InlineData(0,0,false,true)] [InlineData(90,270,false,true,true)]
    [InlineData(0,0,false,false,false,true)] [InlineData(90,270,false,false,false,true)]
    [InlineData(0,90,true,false,false,false,true)]
    public Task DroppingTextOnAnotherPageKeepsItsTypefaceAndGrabPointAndUndoesInOneStep(int rotation, int destinationRotation, bool changeView,
        bool reorder = false, bool rotateTarget = false, bool nearEdge = false, bool paragraph = false) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        byte[] Stream(string value) => B($"<< /Length {value.Length} >>\nstream\n{value}\nendstream");
        var bytes = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 320 310] /CropBox [10 10 310 290] /Resources << /Font << /F1 5 0 R >> >> >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /Rotate {rotation} /Contents 6 0 R >>")),
            (4,B($"<< /Type /Page /Parent 2 0 R /Rotate {destinationRotation} /Contents 7 0 R >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Times-BoldItalic >>")),
            (6,Stream("BT 1 0 0 rg /F1 16 Tf 60 213 Td (Bloco) Tj " +
                (paragraph ? "0 -18 Td (Linha dois) Tj " : "") + "0 g 0 -72 Td (Vizinho) Tj ET")),
            (7,Stream("BT /F1 12 Tf 25 248 Td (Destino) Tj ET"))]);
        await File.WriteAllBytesAsync(f.Source,bytes);
        static double RedInk(string path, int page)
        {
            using var pdf = new PdfiumDocumentService().Open(path);
            using var bitmap = pdf.RenderPage(page, 4);
            return bitmap.Pixels.Sum(pixel => Math.Max(0, pixel.Red - Math.Max(pixel.Blue, pixel.Green)) / 255d);
        }
        var originalInk = RedInk(f.Source, 0);
        Assert.True(originalInk > 100);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Width = 1080, Height = 560, Content = panel, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            viewer.DisplayMode = PdfPageDisplay.Facing;
            viewer.FitPage();
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var source = viewer.GetPageModel(0)!;
            var destination = viewer.GetPageModel(1)!;
            if (reorder)
            {
                var thumbs = f.Vm.Thumbnails!;
                thumbs.SelectedIndex = 1;
                if (rotateTarget) thumbs.RotateClockwiseCommand.Execute(null);
                thumbs.MoveSelectionTo(0);
                Assert.Equal(new[] { 1, 0 }, thumbs.Items.Select(item => item.PageIndex));
            }
            var original = source.TextObjects.Single(t => t.CurrentText == "Bloco");
            viewer.MoveParagraphTogether = paragraph;
            var neighbour = source.TextObjects.Single(t => t.CurrentText == "Vizinho").BoundingBox;
            var anchor = original.BoundingBox;
            double x = anchor.CenterX + 1, y = anchor.CenterY - 1;
            var start = new Point(x * viewer.Zoom, (source.HeightPt - y) * viewer.Zoom);
            double grabZoom = viewer.Zoom;
            var sourceImage = Descendants<Image>(panel).Single(image => image.Name == "PageImage" &&
                image.DataContext is PdfPageViewModel { PageIndex: 0 });
            using var renderTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (sourceImage.Source == null) await Task.Delay(20, renderTimeout.Token);
            panel.BeginTextDrag(sourceImage, 0, start, false);
            await panel.EndTextDragAtAsync(new Point(-4, -4));
            Assert.Equal(reorder, f.Vm.HasUnsavedEdits);
            panel.BeginTextDrag(sourceImage, 0, start, false);
            Assert.Same(original, viewer.SelectedObject);
            if (changeView)
            {
                viewer.DisplayMode = PdfPageDisplay.Single;
                viewer.GoToPage(2);
                viewer.SetZoom(grabZoom * 0.75);
                window.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            var end = nearEdge ? new Point(2 * viewer.Zoom, 2 * viewer.Zoom) :
                new Point(180 * viewer.Zoom, (destination.HeightPt - 125) * viewer.Zoom);
            var targetImage = Descendants<Image>(panel).Single(image => image.Name == "PageImage" &&
                image.DataContext is PdfPageViewModel { PageIndex: 1 });
            var drop = targetImage.TranslatePoint(end, panel);
            panel.UpdateTextDrag(drop);
            var transfer = Assert.IsType<TextTransferPreview>(viewer.Pages[1].TransferPreview);
            var drawn = Assert.IsType<System.Windows.Media.DrawingGroup>(transfer.Artwork.Drawing);
            Assert.Equal(paragraph ? 2 : 1, drawn.Children.Count);
            foreach (var child in drawn.Children)
                Assert.IsType<System.Windows.Media.ImageBrush>(Assert.IsType<System.Windows.Media.GeometryDrawing>(child).Brush);
            var previewImage = Descendants<Image>(panel).Single(i => i.Name == "TextTransferImage" && i.Source == transfer.Artwork);
            Assert.False(previewImage.IsHitTestVisible);
            var previewPoint = transfer.Placement.Transform(new Point(transfer.Artwork.Width / 2, transfer.Artwork.Height / 2));
            var shownX = previewPoint.X / viewer.Zoom;
            var shownY = destination.HeightPt - previewPoint.Y / viewer.Zoom;
            panel.UpdateTextDrag(new Point(-4, -4));
            Assert.Null(viewer.Pages[1].TransferPreview);
            Assert.Equal(reorder, f.Vm.HasUnsavedEdits);
            panel.UpdateTextDrag(drop);
            await panel.EndTextDragAtAsync(drop);
            Assert.Null(viewer.Pages[1].TransferPreview);
            Assert.True(f.Vm.NextUndoDescription == "Mover texto entre páginas",f.Dialogs.LastMessage ?? f.Vm.StatusText);
            var editing = f.Vm.Viewer!;
            Assert.True(editing.IsEditMode);
            Assert.Equal(paragraph, editing.MoveParagraphTogether);
            var selected = Assert.IsType<TextObject>(editing.SelectedObject);
            Assert.Equal("Bloco", selected.CurrentText);
            Assert.Equal(reorder ? 0 : 1, selected.PageIndex);
            Assert.Equal(original.Font?.BaseFont, selected.Font?.BaseFont);
            editing.EditSelectedTextCommand.Execute(null);
            Assert.Contains("Bloco", Assert.IsType<InlineTextEdit>(editing.TextDraft).Text);
            editing.CancelInlineEdit();
            Assert.Equal(bytes,await File.ReadAllBytesAsync(f.Source));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(reorder, f.Vm.HasUnsavedEdits);
            Assert.Contains(f.Vm.Viewer!.GetPageModel(0)!.TextObjects,t => t.CurrentText == "Bloco");
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
            var pages = new PdfAnalyzer().Analyze(f.Source).Pages;
            var remaining = Assert.Single(pages[reorder ? 1 : 0].TextObjects);
            Assert.Equal("Vizinho",remaining.OriginalText);
            Assert.Equal(neighbour.CenterX,remaining.BoundingBox.CenterX,1);
            Assert.Equal(neighbour.CenterY,remaining.BoundingBox.CenterY,1);
            var target = pages[reorder ? 0 : 1];
            var moved = Assert.Single(target.TextObjects,t => t.OriginalText == "Bloco");
            Assert.InRange(RedInk(f.Source, target.PageIndex) / originalInk, .97, 1.03);
            Assert.Equal(original.Font?.BaseFont,moved.Font?.BaseFont);
            Assert.Equal(original.FontSize,moved.FontSize,2);
            Assert.True(target.DisplayToPage.TryInvert(out var toTargetDisplay));
            var dropPoint = destination.DisplayToPage.Multiply(toTargetDisplay).Transform(180,125);
            var previewInSavedPage = destination.DisplayToPage.Multiply(toTargetDisplay).Transform(shownX, shownY);
            var savedBox = moved.BoundingBox;
            if (paragraph)
            {
                var secondLine = Assert.Single(target.TextObjects, t => t.OriginalText == "Linha dois");
                var secondBefore = source.TextObjects.Single(t => t.OriginalText == "Linha dois").BoundingBox;
                Assert.Equal(secondBefore.Bottom - anchor.Bottom, secondLine.BoundingBox.Bottom - moved.BoundingBox.Bottom, 1);
                savedBox = savedBox.Union(secondLine.BoundingBox);
            }
            Assert.Equal(previewInSavedPage.X, savedBox.CenterX, 1);
            Assert.Equal(previewInSavedPage.Y, savedBox.CenterY, 1);
            if (nearEdge)
            {
                Assert.InRange(moved.BoundingBox.Left, -.05, .05);
                Assert.InRange(target.HeightPt - moved.BoundingBox.Top, -.05, .05);
            }
            else
            {
                Assert.InRange(Math.Abs(moved.BoundingBox.CenterX - (dropPoint.X - 1)),0,.25);
                Assert.InRange(Math.Abs(moved.BoundingBox.CenterY - (dropPoint.Y + 1)),0,.25);
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(0,90)] [InlineData(90,0)] [InlineData(180,270)] [InlineData(270,180)]
    public Task MixedSelectionFitsAnotherPageAndBothDocumentsKeepTheirOwnUndo(int sourceRotation, int targetRotation) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string v) => Encoding.ASCII.GetBytes(v);
        byte[] Document(bool source)
        {
            var box = source ? "[5 6 225 196]" : "[20 10 100 80]";
            var content = source ? "BT /F1 18 Tf 40 134 Td (TITULO) Tj ET q 100 0 0 35 38 65 cm /Pic Do Q" :
                "0.4 g 22 12 5 5 re f";
            return PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
                (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
                (2,B($"<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [0 0 250 210] /CropBox {box} >>")),
                (3,B($"<< /Type /Page /Parent 2 0 R /Rotate {(source ? sourceRotation : targetRotation)} /Resources << /Font << /F1 4 0 R >> /XObject << /Pic 6 0 R >> >> /Contents 5 0 R >>")),
                (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>")),
                (5,B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
                (6,[.. B("<< /Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length 6 >>\nstream\n"),
                    255,0,0,0,0,255,.. B("\nendstream")])]);
        }
        var sourceBytes = Document(true);
        var targetBytes = Document(false);
        await File.WriteAllBytesAsync(f.Source,sourceBytes);
        await File.WriteAllBytesAsync(f.Other,targetBytes);
        await f.Open();
        var sourceTab = f.Vm.ActiveTab!;
        using var sourceDoc = new PdfiumDocumentService().Open(f.Source);
        using var original = sourceDoc.RenderPage(0,1);
        await f.Vm.CopyPageObjectsAsync((page, items) =>
        {
            Assert.Equal(2,items.Count);
            var dialog = new ClipboardObjectsWindow(page,items,null) { Left = -20000, ShowActivated = false };
            _ = dialog.Dispatcher.BeginInvoke(() => { dialog.Objects.SelectAll(); dialog.CutButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); });
            Assert.True(dialog.ShowDialog());
            return dialog.Selection;
        });
        Assert.True(f.Vm.HasCopiedPageObjects, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal("Recortar objetos", f.Vm.NextUndoDescription);
        Assert.Empty(f.Vm.Viewer!.GetPageModel(0)!.TextObjects);
        Assert.True(f.Vm.HasUnsavedEdits);
        f.Vm.UndoCommand.Execute(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Contains(f.Vm.Viewer!.GetPageModel(0)!.TextObjects,t => t.OriginalText == "TITULO");
        Assert.Equal(sourceBytes,await File.ReadAllBytesAsync(f.Source));
        Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
        PDFStudio.DocumentModel.ModelBounds sourceBounds = default;
        double scale = 0, centerX = 0, centerY = 0;
        await f.Vm.PastePageObjectsAsync((page, bounds, thumbnail) =>
        {
            sourceBounds = bounds;
            var dialog = new ClipboardObjectsWindow(page,[],bounds,thumbnail) { Left = -20000, ShowActivated = false };
            var pixels = new byte[thumbnail.PixelWidth * thumbnail.PixelHeight * 4];
            thumbnail.CopyPixels(pixels, thumbnail.PixelWidth * 4, 0);
            Assert.Contains(Enumerable.Range(0, pixels.Length / 4), i => pixels[4*i+3] == 0);
            Assert.Contains(Enumerable.Range(0, pixels.Length / 4), i => pixels[4*i] == 255 && pixels[4*i+2] == 0 && pixels[4*i+3] == 255);
            Assert.Same(thumbnail, Assert.Single(dialog.Surface.Children.OfType<Image>()).Source);
            _ = dialog.Dispatcher.BeginInvoke(() =>
            {
                dialog.Shrink.IsChecked = false;
                Assert.False(dialog.Accept.IsEnabled);
                dialog.Shrink.IsChecked = true;
                dialog.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Assert.True(dialog.ShowDialog(),dialog.Status.Text);
            centerX = page.Geometry.WidthPt / 2;
            centerY = page.Geometry.HeightPt / 2;
            scale = Math.Min(page.Geometry.WidthPt / bounds.Width, page.Geometry.HeightPt / bounds.Height);
            return dialog.Placement;
        });
        Assert.Equal("Colar objetos", f.Vm.NextUndoDescription);
        Assert.Equal(targetBytes,await File.ReadAllBytesAsync(f.Other));
        f.Vm.UndoCommand.Execute(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Empty(f.Vm.Viewer!.GetPageModel(0)!.TextObjects);
        f.Vm.RedoCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
        using var outputDoc = new PdfiumDocumentService().Open(f.Other);
        using var output = outputDoc.RenderPage(0,1);
        foreach (var color in new[] { SKColors.Red, SKColors.Blue })
        {
            var pixels = (from y in Enumerable.Range(0, original.Height) from x in Enumerable.Range(0, original.Width)
                where original.GetPixel(x,y) == color select (x,y)).ToArray();
            Assert.NotEmpty(pixels);
            int targetX = (int)(centerX + (pixels.Average(p => p.x) - sourceBounds.CenterX) * scale);
            int targetY = (int)(output.Height - centerY + (pixels.Average(p => p.y) - (original.Height - sourceBounds.CenterY)) * scale);
            Assert.Equal(color,output.GetPixel(targetX,targetY));
        }
        var saved = new PdfAnalyzer().Analyze(f.Other).Pages[0];
        var title = Assert.Single(saved.TextObjects,t => t.OriginalText == "TITULO");
        Assert.Contains("Helvetica-Bold", title.Font!.BaseFont);
        Assert.Single(saved.ImageObjects);
        Assert.Single(saved.VectorPaths, v => v.IsFilled);
        f.Vm.UndoCommand.Execute(null);
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Empty(f.Vm.Viewer!.GetPageModel(0)!.TextObjects);
        f.Vm.RedoCommand.Execute(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.PrepareTextSearchAsync();
        Assert.Contains(f.Vm.Viewer!.GetPageModel(0)!.TextObjects, t => t.OriginalText == "TITULO");
        f.Vm.SelectTabCommand.Execute(sourceTab);
        Assert.Equal("Recortar objetos", f.Vm.NextRedoDescription);
        Assert.False(f.Vm.HasUnsavedEdits);
    });
}
