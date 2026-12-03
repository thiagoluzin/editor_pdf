using System.IO;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Rendering;
using SkiaSharp;
using System.Windows;
using System.Windows.Controls;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ArrowMovementKeepsTheSelectedImagesOrientationAndFollowsViewRotation() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f,"skewed-image-instances.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SetZoom(2);
        var image = viewer.GetPageModel(0)!.ImageObjects[0];
        var original = image.CurrentBounds;
        Assert.Same(image,viewer.SelectImageAt(0, original.CenterX*2,(viewer.GetPageModel(0)!.HeightPt-original.CenterY)*2));
        viewer.ViewRotation = 90;
        Assert.True(viewer.NudgeSelectedObject(10,0));
        Assert.Equal(original.Offset(0,10),image.CurrentBounds);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(original,image.CurrentBounds);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        Assert.True(viewer.NudgeSelectedObject(0,1));
        Assert.Equal(original.Offset(1,10),image.CurrentBounds);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var result = new PdfAnalyzer().Analyze(f.Source).Pages;
        Assert.Equal(original.Left+1,result[0].ImageObjects[0].CurrentBounds.Left,2);
        Assert.Equal(original.Bottom+10,result[0].ImageObjects[0].CurrentBounds.Bottom,2);
        Assert.Equal(original.Width,result[0].ImageObjects[0].CurrentBounds.Width,2);
        Assert.Equal(original.Height,result[0].ImageObjects[0].CurrentBounds.Height,2);
        var saved = result[0].ImageObjects[0].Ctm;
        Assert.Equal((image.Ctm.A, image.Ctm.B, image.Ctm.C, image.Ctm.D), (saved.A, saved.B, saved.C, saved.D));
    });

    [Fact]
    public Task ExternalImageEditCanCancelOrApplyAnotherFileAndUndoItWithoutMovingThePicture() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "arrange-text-image.pdf");
        var before = File.ReadAllBytes(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var original = Assert.Single(page.ImageObjects);
        var box = original.BoundingBox;
        Assert.Same(original, viewer.SelectImageAt(0, box.CenterX, page.HeightPt - box.CenterY));
        await f.Vm.EditImageInApplicationAsync(_ => null);
        await f.Vm.EditImageInApplicationAsync(path => path);
        Assert.False(f.Vm.HasUnsavedEdits);
        string? temporary = null;
        await f.Vm.EditImageInApplicationAsync(path =>
        {
            temporary = path;
            using var source = SKBitmap.Decode(path);
            Assert.Equal((original.WidthInSamples, original.HeightInSamples), (source.Width, source.Height));
            var edited = Path.Combine(Path.GetDirectoryName(path)!, "resultado externo.png");
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "native/geospatial/gdal_translate.exe"))) root = root.Parent;
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(root!.FullName, "native/geospatial/gdal_translate.exe"))
                { UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in new[] { "-q", "-of", "PNG", "-outsize", "13", "6", path, edited }) start.ArgumentList.Add(arg);
            using var external = System.Diagnostics.Process.Start(start)!;
            Assert.True(external.WaitForExit(30000));
            Assert.Equal(0, external.ExitCode);
            return edited;
        });
        Assert.NotNull(temporary);
        Assert.False(File.Exists(temporary));
        Assert.True(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.NotNull(original.Replacement);
        f.Vm.UndoCommand.Execute(null);
        Assert.Null(original.Replacement);
        f.Vm.RedoCommand.Execute(null);
        Assert.Equal(before, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = Assert.Single(PdfAnalyzer.ReadPageImages(f.Source, 0));
        Assert.Equal((13, 6), (saved.WidthInSamples, saved.HeightInSamples));
        Assert.Equal(box, saved.BoundingBox);
    });

    [Fact]
    public Task CopyingSelectedPictureKeepsNativePixelsAndTransparencyFromTheUnsavedReplacement() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "arrange-text-image.pdf");
        var before = File.ReadAllBytes(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var original = Assert.Single(page.ImageObjects);
        var box = original.BoundingBox;
        Assert.Same(original, viewer.SelectImageAt(0, box.CenterX, page.HeightPt - box.CenterY));
        string file = Path.Combine(f.Folder, "seleção.png");
        using var picture = new SKBitmap(23, 11, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        for (int y = 0; y < picture.Height; y++)
        for (int x = 0; x < picture.Width; x++)
            picture.SetPixel(x, y, x < 6 ? SKColors.Transparent : y < 5 ? new SKColor(255, 0, 0, 128) : SKColors.Lime);
        using (var encoded = picture.Encode(SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(file, encoded.ToArray());
        f.Dialogs.ImageToOpen = file;
        viewer.PreserveImageAspectRatio = false;
        Assert.True(viewer.ReplaceSelectedImage(), viewer.ImageMessage);
        Assert.Equal("23 x 11 px (8 bpc)", viewer.ImageSamplesText);
        Assert.Equal("FlateDecode", viewer.ImageFiltersText);
        Assert.Equal(Math.Min(23 * 72 / box.Width, 11 * 72 / box.Height), original.EffectiveDpi, 3);
        File.Delete(file);
        System.Windows.Media.Imaging.BitmapSource? frame = null;
        await f.Vm.CopySelectedImageAsync(b => frame = b);
        Assert.NotNull(frame);
        Assert.Equal((23, 11), (frame.PixelWidth, frame.PixelHeight));
        byte[] data = new byte[23 * 11 * 4];
        frame.CopyPixels(data, 23 * 4, 0);
        for (int i = 0; i < picture.Pixels.Length; i++)
        {
            var expected = picture.GetPixel(i % 23, i / 23);
            Assert.Equal(expected.Alpha, data[4 * i + 3]);
            if (expected.Alpha > 0)
                Assert.Equal(new[] { expected.Blue, expected.Green, expected.Red }, data[(i * 4)..(i * 4 + 3)]);
        }
        await f.Vm.ExportDocumentPagesAsync(new("images", "1"), f.Folder);
        var folder = Assert.Single(Directory.GetDirectories(f.Folder, "* - Imagens incorporadas"));
        using var extracted = SKBitmap.Decode(Assert.Single(Directory.GetFiles(folder)));
        Assert.Equal((23, 11), (extracted.Width, extracted.Height));
        foreach (var (sourcePixel, exportedPixel) in picture.Pixels.Zip(extracted.Pixels))
        {
            Assert.Equal(sourcePixel.Alpha, exportedPixel.Alpha);
            if (sourcePixel.Alpha > 0) Assert.Equal(sourcePixel, exportedPixel);
        }
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(before, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData("bring_to_front", true)]
    [InlineData("bring_forward", false)]
    public Task MovingPictureInPaintOrderChangesOnlyTheExpectedOverlap(string action, bool front) => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        string drawing = "q 120 0 0 70 20 30 cm /Im Do Q q 0 0 1 rg 50 40 25 40 re f Q q 0 1 0 rg 95 40 25 40 re f Q";
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 180 130] /Resources << /XObject << /Im 4 0 R >> >> /Contents 5 0 R >>")),
            (4,[.. B("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length 3 >>\nstream\n"),255,0,0,.. B("\nendstream")]),
            (5,B($"<< /Length {drawing.Length} >>\nstream\n{drawing}\nendstream"))]);
        await File.WriteAllBytesAsync(f.Source, original);
        await f.Open();
        async Task ChangeOrder(string order)
        {
            await f.WaitForAnalysis();
            var viewer = f.Vm.Viewer!;
            viewer.IsEditMode = true;
            Assert.NotNull(viewer.SelectImageAt(0, 35 * viewer.Zoom, 70 * viewer.Zoom));
            await f.Vm.ImagePaintOrderCommand.ExecuteAsync(order);
            Assert.True(f.Vm.NextUndoDescription == "Ordenar imagem", f.Dialogs.LastMessage ?? f.Vm.StatusText);
        }
        void CheckColors(SKColor first, SKColor second)
        {
            using var pdf = new PdfiumDocumentService().Open(f.Source);
            using var image = pdf.RenderPage(0, 1);
            Assert.Equal(first, image.GetPixel(60, 70));
            Assert.Equal(second, image.GetPixel(105, 70));
        }
        await ChangeOrder(action);
        Assert.Equal(original, await File.ReadAllBytesAsync(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        CheckColors(SKColors.Red, front ? SKColors.Red : SKColors.Lime);
        await ChangeOrder(front ? "send_to_back" : "send_backward");
        await f.Vm.SaveCommand.ExecuteAsync(null);
        CheckColors(SKColors.Blue, SKColors.Lime);
    });

    [Fact]
    public Task InsertAndReplaceKeepTheChosenPixelsAfterThePictureFileChangesOrDisappears() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "arrange-text-image.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var page = viewer.GetPageModel(0)!;
        var oldImage = Assert.Single(page.ImageObjects);
        var box = oldImage.BoundingBox;
        SKBitmap RenderNeighbour()
        {
            using var original = new PdfiumDocumentService().Open(f.Source);
            return original.RenderPage(1,1);
        }
        using var neighbour = RenderNeighbour();
        var selectedPath = Path.Combine(f.Folder, "selecionada.png");
        void Picture(SKColor color)
        {
            using var image = new SKBitmap(23, 11);
            image.Erase(color);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(selectedPath, encoded.ToArray());
        }
        viewer.IsEditMode = true;
        viewer.SetZoom(1);
        Assert.Same(oldImage, viewer.SelectImageAt(0, box.CenterX, page.HeightPt - box.CenterY));
        f.Dialogs.ImageToOpen = selectedPath;
        viewer.PreserveImageAspectRatio = false;
        Picture(SKColors.Gold);
        Assert.True(viewer.ReplaceSelectedImage(), viewer.ImageMessage);
        Assert.True(viewer.BeginImageDrag(0, box.CenterX, page.HeightPt - box.CenterY), viewer.ImageMessage);
        viewer.UpdateImageDrag(0, box.CenterX + 8, page.HeightPt - box.CenterY - 12);
        Assert.NotNull(viewer.EndImageDrag());
        Picture(SKColors.Purple);
        viewer.IsImageInsertMode = true;
        Assert.True(viewer.BeginImageInsertDrag(0, 65, 55));
        Assert.True(viewer.EndImageInsertDrag(0, 125, 90), viewer.ImageMessage);
        File.Delete(selectedPath);
        f.Vm.UndoCommand.Execute(null);
        f.Vm.UndoCommand.Execute(null);
        f.Vm.RedoCommand.Execute(null);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0];
        Assert.Equal(2, saved.ImageObjects.Count);
        Assert.Contains(saved.ImageObjects, image => Math.Abs(image.BoundingBox.Left - box.Left - 8) < .02 &&
            Math.Abs(image.BoundingBox.Bottom - box.Bottom - 12) < .02 && image.BoundingBox.Width == box.Width &&
            image.BoundingBox.Height == box.Height);
        Assert.Equal(page.TextObjects.Select(t => t.BoundingBox), saved.TextObjects.Select(t => t.BoundingBox));
        using var doc = new PdfiumDocumentService().Open(f.Source);
        using var bitmap = doc.RenderPage(0,1);
        Assert.Equal(SKColors.Gold, bitmap.GetPixel((int)box.CenterX + 8, bitmap.Height - (int)box.CenterY - 12));
        Assert.Equal(SKColors.Purple, bitmap.GetPixel(95,72));
        using var other = doc.RenderPage(1,1);
        Assert.True(neighbour.GetPixelSpan().SequenceEqual(other.GetPixelSpan()));
    });

    [Fact]
    public Task AlignAndDistributeTextAndImageWithOneUndoAndSaveEqualGaps() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "arrange-text-image.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var items = PageLayoutItem.Read(viewer.GetPageModel(0)!);
        Assert.Equal(3, items.Count);
        var initial = items.Select(i => i.Bounds).ToArray();
        void Apply(string mode)
        {
            var window = new PDFStudio.App.ArrangeObjectsWindow(viewer) { Left = -20000, ShowActivated = false };
            window.Dispatcher.BeginInvoke(() =>
            {
                window.Objects.SelectAll();
                window.Operation.SelectedItem = window.Operation.Items.Cast<ComboBoxItem>().Single(i => (string)i.Tag == mode);
                window.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (window.IsVisible) window.Close();
            });
            Assert.True(window.ShowDialog(), window.Status.Text);
        }
        Apply("Top");
        Assert.All(items, i => Assert.Equal(initial.Max(b => b.Top), i.Bounds.Top, 3));
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(initial, items.Select(i => i.Bounds).ToArray());
        Apply("HorizontalSpacing");
        var expected = items.OrderBy(i => i.Bounds.Left).Select(i => i.Bounds).ToArray();
        Assert.Equal(expected[1].Left - expected[0].Right, expected[2].Left - expected[1].Right, 3);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = PageLayoutItem.Read(new PdfAnalyzer().Analyze(f.Source).Pages[0]).OrderBy(i => i.Bounds.Left).ToArray();
        Assert.Equal(3, saved.Length);
        for (var i = 0; i < saved.Length; i++)
        {
            Assert.Equal(expected[i].Left, saved[i].Bounds.Left, 2);
            Assert.Equal(expected[i].Top, saved[i].Bounds.Top, 2);
        }
    });

    [Theory]
    [InlineData(0)] [InlineData(1)]
    public Task DraggingAShearedImageKeepsItsOrientationNeighbourAndOtherFormInstance(int pageIndex) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "skewed-image-instances.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.GoToPage(pageIndex + 1);
        viewer.IsEditMode = true;
        viewer.SetZoom(1.5);
        var page = viewer.GetPageModel(pageIndex)!;
        var target = page.ImageObjects[0];
        var box = target.BoundingBox;
        var x = viewer.Zoom * (box.Left + box.Width / 2);
        var y = viewer.Zoom * (page.HeightPt - box.Bottom - box.Height / 2);
        SKBitmap RenderOriginal()
        {
            using var original = new PdfiumDocumentService().Open(f.Source);
            return original.RenderPage(pageIndex, 1);
        }
        using var before = RenderOriginal();
        Assert.Same(target, viewer.SelectImageAt(pageIndex, x, y));
        Assert.True(viewer.BeginImageDrag(pageIndex, x, y), viewer.ImageMessage);
        viewer.UpdateImageDrag(pageIndex, x + 9 * viewer.Zoom, y - 6 * viewer.Zoom);
        Assert.NotNull(viewer.EndImageDrag());
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(box, target.CurrentBounds);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[pageIndex];
        var located = saved.ImageObjects[0];
        Assert.Equal(box.Left + 9, located.BoundingBox.Left, 2);
        Assert.Equal(box.Bottom + 6, located.BoundingBox.Bottom, 2);
        Assert.Equal(target.Ctm.A, located.Ctm.A, 3);
        Assert.Equal(target.Ctm.B, located.Ctm.B, 3);
        Assert.Equal(target.Ctm.C, located.Ctm.C, 3);
        Assert.Equal(target.Ctm.D, located.Ctm.D, 3);
        using var rendering = new PdfiumDocumentService().Open(f.Source);
        using var after = rendering.RenderPage(pageIndex, 1);
        int movedColors = 0, untouched = 0;
        Assert.True(target.DisplayTransform(box).TryInvert(out var toImage));
        for (int row = 0; row < before.Height; row++)
            for (int col = 0; col < before.Width; col++)
            {
                var color = before.GetPixel(col, row);
                if (color == SKColors.White) continue;
                var (u,v) = toImage.Transform(col + .5, before.Height - row - .5);
                if (u is > .08 and < .92 && v is > .08 and < .92)
                {
                    var moved = after.GetPixel(col + 9, row - 6);
                    Assert.True(Math.Abs(color.Red - moved.Red) <= 2 && Math.Abs(color.Green - moved.Green) <= 2 &&
                        Math.Abs(color.Blue - moved.Blue) <= 2, $"{col},{row}: {color} -> {moved}");
                    movedColors++;
                }
                else if (color == SKColors.Lime || pageIndex == 1 && col > box.Right + 80)
                {
                    Assert.Equal(color, after.GetPixel(col, row));
                    untouched++;
                }
            }
        Assert.True(movedColors > 40 && untouched > 40, $"{movedColors} pixels movidos, {untouched} vizinhos.");
    });
}
