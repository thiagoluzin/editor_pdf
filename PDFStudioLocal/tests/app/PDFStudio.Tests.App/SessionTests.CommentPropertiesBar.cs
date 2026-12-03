using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task RestylingANewTextBoxKeepsItsWordsAndAffectsTheNextBoxOnlyAfterChoosingTheStyle() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        f.Vm.StickyNoteText = "Revisão da caixa";
        f.Vm.AddFreeTextCommand.Execute(null);
        var original = Assert.Single(f.Vm.PageAnnotations);
        var larger = await f.Vm.RestyleCommentAsync(original, new(FontSize: 19));
        Assert.True(larger != null, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(19, larger.FontSizePt);
        var blue = await f.Vm.RestyleCommentAsync(larger, new(Color: ModelColor.FromRgb(0,0,1)));
        Assert.True(blue != null, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal("Revisão da caixa", blue.Text);
        Assert.Equal("#0000FF", blue.Color.ToString());
        Assert.Equal(19, blue.FontSizePt);
        f.Vm.StickyNoteText = "Segunda caixa";
        f.Vm.AddFreeTextCommand.Execute(null);
        var second = f.Vm.PageAnnotations.Single(a => a.AnnotationIndex == 0);
        Assert.Equal(blue.Color, second.Color);
        Assert.Equal(blue.FontSizePt, second.FontSizePt);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        await f.WaitForAnalysis();
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal(2, f.Vm.PageAnnotations.Count(a => a.FontSizePt == 19 && a.Color.ToString() == "#0000FF"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ChangingStampOpacityPreservesItsCustomArtworkAcrossRepeatedEdits(bool previousNativeOpacity) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        string art = (previousNativeOpacity ? "/Ink gs\n" : "") + "0 0 1 rg 0 0 20 30 re f 1 0 0 rg 40 0 20 30 re f";
        string alpha = previousNativeOpacity ? "/CA 0.4" : "";
        string resources = previousNativeOpacity ? "<< /ExtGState << /Ink << /ca 0.4 /CA 0.4 >> >> >>" : "<< >>";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Annots [4 0 R 6 0 R] >>")),
            (4,B($"<< /Type /Annot /Subtype /Stamp /Rect [40 50 100 80] /Contents (Selo) /NM (selo) {alpha} /AP << /N 5 0 R >> >>")),
            (5,B($"<< /Type /XObject /Subtype /Form /BBox [0 0 60 30] /Resources {resources} /Length {art.Length} >>\nstream\n{art}\nendstream")),
            (6,B($"<< /Type /Annot /Subtype /Stamp /Rect [100 100 160 130] /Contents (Outro) {alpha} /AP << /N 5 0 R >> >>"))]));
        await f.Open();
        foreach (double opacity in new[] { 0, .3, .75, 1 })
        {
            var item = f.Vm.PageAnnotations.Single(a => a.Text == "Selo");
            var updated = await f.Vm.RestyleCommentAsync(item, new(Opacity: opacity));
            Assert.True(updated != null, f.Dialogs.LastMessage ?? f.Vm.StatusText);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            await f.WaitForAnalysis();
            using var rendered = PdfiumDocumentService.RenderThumbnail(f.Source, 0, 200, false, default);
            int channel = (int)Math.Round(255 * (1 - opacity));
            var left = rendered.GetPixel(50,135);
            Assert.InRange((int)left.Red, channel - 2, channel + 2);
            Assert.Equal(255, left.Blue);
            Assert.Equal(SkiaSharp.SKColors.White, rendered.GetPixel(70,135));
            var right = rendered.GetPixel(90,135);
            Assert.Equal(255, right.Red);
            Assert.InRange((int)right.Blue, channel - 2, channel + 2);
            int unchanged = previousNativeOpacity ? 153 : 0;
            Assert.InRange((int)rendered.GetPixel(110, 85).Red, unchanged - 2, unchanged + 2);
            if (opacity == .75)
            {
                var model = f.Vm.Viewer!.GetPageModel(0)!;
                var plan = new PDFStudio.Core.Annotations.CommentPlacement(f.Source, model, default);
                string rotated = Path.Combine(f.Folder,"selo-girado.pdf");
                plan.Write(new Dictionary<int,PDFStudio.Core.Annotations.CommentTransform> { [0] = new(0,0,90) }, rotated, default);
                using var turned = PdfiumDocumentService.RenderThumbnail(rotated, 0, 200, false, default);
                var blue = turned.GetPixel(70,115);
                Assert.InRange((int)blue.Red, channel - 2, channel + 2);
                Assert.Equal(255, blue.Blue);
                string restored = Path.Combine(f.Folder,"selo-restaurado.pdf");
                new PDFStudio.Core.Annotations.CommentPlacement(rotated,model,default)
                    .Write(new Dictionary<int,PDFStudio.Core.Annotations.CommentTransform> { [0] = new(0,0,-90) },restored,default);
                using var restoredPage = PdfiumDocumentService.RenderThumbnail(restored,0,200,false,default);
                Assert.True(rendered.Pixels.AsSpan().SequenceEqual(restoredPage.Pixels));
            }
        }
    });

    [Fact]
    public Task RectangleToolSavesAnOpaqueFillWithNoOutlineAndRemembersTheChoice() => Sta(async () =>
    {
        await using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        pdf.AddPage(200,200);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false };
        try
        {
            main.Show();
            var control = main.PrimaryViewerControl;
            control.OpenAnnotationTools(PdfAnnotationKind.Rectangle);
            control.StyleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(control.StyleFillRow.IsVisible);
            control.StyleFill.Text = "#008000";
            control.StyleHex.Text = "#FF0000";
            control.StyleOpacity.Text = "100";
            control.StyleSize.Text = "0";
            control.RememberStyleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(control.CommentStylePopup.IsOpen,control.StyleError.Text);
            var image = Descendants<Image>(control).Single(i => i.Name == "PageImage");
            double z = f.Vm.Viewer!.Zoom;
            Assert.True(control.BeginPageComment(image, new Point(20*z,30*z)));
            control.PreviewPageComment(new Point(90*z,100*z));
            Assert.True(control.FinishPageComment(true));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            await f.WaitForAnalysis();
            var shape = Assert.Single(f.Vm.PageAnnotations);
            Assert.Equal(0, shape.InkWidth);
            Assert.Equal("#008000",shape.InteriorColor.ToString());
            using var rendered = PdfiumDocumentService.RenderThumbnail(f.Source,0,200,false,default);
            Assert.Equal(new SkiaSharp.SKColor(0,128,0),rendered.GetPixel(55,65));
            Assert.Equal(SkiaSharp.SKColors.White,rendered.GetPixel(19,65));
            Assert.Equal(new SkiaSharp.SKColor(0,128,0),rendered.GetPixel(20,65));
            control.OpenAnnotationTools(PdfAnnotationKind.Rectangle);
            control.StyleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("#008000",control.StyleFill.Text);
            Assert.Equal("0",control.StyleSize.Text);
            control.CommentStylePopup.IsOpen = false;
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task StylingACommentOnAnUnsavedDuplicateChangesOnlyThatPageAndKeepsItsNewIdentity() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Annots [4 0 R] >>")),
            (4,B("<< /Type /Annot /Subtype /Text /NM (nota) /Rect [30 40 55 68] /Contents (Conferir) /C [1 0 0] >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var note = Assert.Single(f.Vm.PageAnnotations);
        f.Vm.Thumbnails!.Items[0].IsSelected = true;
        f.Vm.Thumbnails.DuplicateCommand.Execute(null);
        f.Vm.Thumbnails.SelectedIndex = 1;
        var second = await f.Vm.RestyleCommentAsync(note, new(Color: ModelColor.FromRgb(0,0,1)));
        Assert.True(second != null, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(2, second.PageNumber);
        Assert.NotEqual("nota", second.SourceName);
        string[] Colors() => f.Vm.PageAnnotations.OrderBy(a => a.PageNumber).Select(a => a.Color.ToString()).ToArray();
        Assert.Equal(new[] {"#FF0000","#0000FF"}, Colors());
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        await f.WaitForAnalysis();
        Assert.Equal(new[] {"#FF0000","#0000FF"}, Colors());
        var reopened = await PDFStudio.Core.Annotations.PdfReviewComment.ReadAsync(f.Source, default);
        Assert.Equal(new[] {"#FF0000","#0000FF"}, reopened.OrderBy(c => c.Page).Select(c => c.Color));
    });

    [Fact]
    public Task AnArrowWithoutTextAndANewRectangleKeepTheirGeometryAndIndependentAppearance() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Annots [4 0 R] >>")),
            (4,B("<< /Type /Annot /Subtype /Line /Rect [17 17 103 83] /L [20 20 100 80] /LE [/None /ClosedArrow] /C [0 0 0] /BS << /W 2 >> >>"))]));
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var surface = f.Vm.Viewer!.Pages[0];
            var menu = main.PrimaryViewerControl.CommentMenuAt(0, new Point(.3 * surface.Width, .75 * surface.Height));
            Assert.NotNull(menu);
            Assert.Single(menu.Items.OfType<MenuItem>()).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var bar = main.CommentProperties;
            Assert.True(bar.IsVisible);
            Assert.Contains("Espessura (pt)", bar.PropertyBox.Items.Cast<string>());
            Assert.DoesNotContain("Preenchimento", bar.PropertyBox.Items.Cast<string>());
            bar.Swatches.SelectColorCommand.Execute(bar.Swatches.Colors.Single(c => c.Color.ToString() == "#FF0000"));
            await bar.CurrentWork;
            Assert.Equal("#FF0000", Assert.Single(f.Vm.PageAnnotations).Color.ToString());
            f.Vm.AddRectangleAnnotationCommand.Execute(null);
            main.PageComments.SelectedItem = f.Vm.PageAnnotations.Single(a => a.AnnotationIndex == 0);
            bar.PropertyBox.SelectedItem = "Preenchimento";
            bar.Swatches.SelectColorCommand.Execute(bar.Swatches.Colors.Single(c => c.Color.ToString() == "#0000FF"));
            await bar.CurrentWork;
            var rectangle = f.Vm.PageAnnotations.Single(a => a.Kind == PdfAnnotationKind.Rectangle);
            Assert.True(rectangle.InteriorColor?.ToString() == "#0000FF", f.Dialogs.LastMessage ?? f.Vm.StatusText);
            bar.ValueBox.Text = "Sem cor";
            bar.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await bar.CurrentWork;
            Assert.Null(f.Vm.PageAnnotations.Single(a => a.Kind == PdfAnnotationKind.Rectangle).InteriorColor);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var dump = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json", f.Source))!;
            var arrow = dump["qpdf"]![1]!.AsObject().Select(p => p.Value?["value"]).OfType<System.Text.Json.Nodes.JsonObject>()
                .Single(a => (string?)a["/Subtype"] == "/Line");
            Assert.Equal(new[] { 20, 20, 100, 80 }, arrow["/L"]!.AsArray().Select(n => (int)n!));
            Assert.Equal(new[] { "/None", "/ClosedArrow" }, arrow["/LE"]!.AsArray().Select(n => (string)n!));
            Assert.NotNull(arrow["/AP"]?["/N"]);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task CommentPropertiesBarRestylesOnlyTheSelectedDuplicateAndKeepsItsFillWhenReopened() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        var original = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> /Annots [4 0 R 5 0 R 6 0 R 7 0 R 8 0 R] >>")),
            (4,B("<< /Type /Annot /Subtype /Text /Rect [1 10 14 24] /Contents (Remover) >>")),
            (5,B("<< /Type /Annot /Subtype /Link /Rect [5 5 8 8] /Dest [3 0 R /Fit] >>")),
            (6,B("<< /Type /Annot /Subtype /Square /Rect [15 120 60 165] /NM (dup) /Contents (Caixa) /C [1 0 0] /F 9 0 R >>")),
            (7,B("<< /Type /Annot /Subtype /Square /Rect [110 80 180 150] /NM (dup) /Contents (Caixa) /C [1 0 0] /IC [1 1 0] /BS << /W 2 >> >>")),
            (8,B("<< /Type /Annot /Subtype /Text /Rect [110 80 125 95] /IRT 7 0 R /RT /R /Contents (Resposta) >>")),
            (9,B("128"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            main.Show();
            f.Vm.SelectLeftRailTabCommand.Execute(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var bar = main.CommentProperties;
            PdfAnnotationItem Target() => f.Vm.PageAnnotations.Single(a => a.Kind == PdfAnnotationKind.Rectangle && !a.IsLocked);
            main.PageComments.SelectedItem = f.Vm.PageAnnotations.Single(a => a.IsLocked);
            Assert.False(bar.IsVisible);
            f.Vm.RemoveAnnotationCommand.Execute(f.Vm.PageAnnotations.Single(a => a.Text == "Remover"));
            var target = Target();
            var surface = f.Vm.Viewer!.Pages[0];
            var point = new Point(target.Bounds.CenterX * surface.Width / 200, (200 - target.Bounds.CenterY) * surface.Height / 200);
            var menu = main.PrimaryViewerControl.CommentMenuAt(0, point)!;
            menu.Items.OfType<MenuItem>().Single(m => (string)m.Header == "Aparência do comentário…")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Same(target,main.PageComments.SelectedItem);
            Assert.True(bar.IsVisible);
            main.PageComments.SelectedItems.Clear();
            main.PrimaryViewerControl.OpenAnnotationTools();
            Assert.True(main.PrimaryViewerControl.SelectPageComment(0, point));
            Assert.Same(target, main.PageComments.SelectedItem);
            main.Width = 760;
            main.Height = 580;
            main.UpdateLayout();
            Assert.True(main.PrimaryViewerControl.ActualHeight > 150);
            var corner = bar.ApplyButton.TranslatePoint(new Point(bar.ApplyButton.ActualWidth, 0), bar);
            Assert.InRange(corner.X, 0, bar.ActualWidth + 1);
            bar.Swatches.SelectColorCommand.Execute(bar.Swatches.Colors.Single(c => c.Color.ToString() == "#0000FF"));
            await bar.CurrentWork;
            Assert.True(Target().Color.ToString() == "#0000FF", f.Dialogs.LastMessage ?? f.Vm.StatusText);
            Assert.Same(Target(), main.PageComments.SelectedItem);
            Assert.Equal("#FF0000", f.Vm.PageAnnotations.Single(a => a.IsLocked).Color.ToString());
            async Task Set(string property, string value)
            {
                bar.PropertyBox.SelectedItem = property;
                bar.ValueBox.Text = value;
                bar.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await bar.CurrentWork;
            }
            await Set("Preenchimento", "#008000");
            await Set("Espessura (pt)", "5");
            await Set("Opacidade (%)", "110");
            Assert.Contains("100%", bar.ErrorText.Text);
            await Set("Opacidade (%)", "50");
            Assert.Equal(.5, Target().Opacity);
            Assert.Equal(5, Target().InkWidth);
            Assert.Equal("#008000", Target().InteriorColor.ToString());
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(1, Target().Opacity);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Equal(.5, Target().Opacity);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            f.Vm.AddRectangleAnnotationCommand.Execute(null);
            var added = f.Vm.PageAnnotations.Single(a => a.AnnotationIndex == 0);
            Assert.Equal(5, added.InkWidth);
            Assert.Equal("#008000", added.InteriorColor.ToString());
            Assert.Equal("#0000FF", added.Color.ToString());
            Assert.Equal(.5, added.Opacity);
            // Leave the original target unobscured for the pixel check.
            await f.Vm.UndoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            await f.WaitForAnalysis();
            using var page = PdfiumDocumentService.RenderThumbnail(f.Source, 0, 200, false, default);
            var pixel = page.GetPixel(140,80);
            Assert.InRange(pixel.Red, 120, 135);
            Assert.InRange(pixel.Green, 185, 200);
            Assert.InRange(pixel.Blue, 120, 135);
            Assert.Contains(f.Vm.PageAnnotations, a => a.Text == "Resposta" && a.ReplyToObject > 0);
            Assert.DoesNotContain(f.Vm.PageAnnotations, a => a.Text == "Remover");
        }
        finally { main.Close(); }
    });
}
