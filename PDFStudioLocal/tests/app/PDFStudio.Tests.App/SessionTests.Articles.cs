using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ArticleLinkOpensTheChosenColumnAfterUndoSaveAndReopen() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Link(int x, string action) => B($"<< /Type /Annot /Subtype /Link /Rect [{x} 0 {x+17} 20] /A << /S /Thread {action} >> >>");
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Threads [6 0 R 8 0 R] >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 150] /Resources <<>> /Annots [11 0 R 12 0 R 13 0 R 14 0 R 15 0 R] >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 150] /CropBox [20 10 180 120] /Rotate 90 /Resources <<>> >>")),
            (6,B("<< /Type /Thread /I << /Title (Indice) >> /F 7 0 R >>")),
            (7,B("<< /T 6 0 R /P 3 0 R /R [2 106 47 120] /N 7 0 R /V 7 0 R >>")),
            (8,B("<< /Type /Thread /I << /Title (Noticias) >> /F 9 0 R >>")),
            (9,B("<< /T 8 0 R /P 3 0 R /R [110 50 185 130] /N 10 0 R /V 10 0 R >>")),
            (10,B("<< /P 4 0 R /R [40 40 68 58] /N 9 0 R /V 9 0 R >>")),
            (11,Link(0, "/D (Noticias)")),
            (12,Link(20, "/D 1 /B 1")),
            (13,Link(40, "/D 8 0 R /B 7 0 R")),
            (14,Link(60, "/D 7 /B 9")),
            (15,Link(80, "/D (Noticias) /F (arquivo-distinto.pdf)"))
        ]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var articles = PdfArticles.Read(f.Source, default);
        var expected = PdfArticles.VisibleRegion(f.Source, articles[1].Passages[1]);
        await f.Vm.AddArticleLinkAsync((frame, choices) =>
        {
            var picker = new ScreenRegionWindow(frame);
            picker.ConfigureArticleLink(choices);
            Assert.False(picker.AcceptButton.IsEnabled);
            picker.ArticleChoice.SelectedIndex = 1;
            picker.PassageChoice.SelectedIndex = 1;
            picker.SelectArea(new(.12 * frame.PixelWidth, .1 * frame.PixelHeight), new(.4 * frame.PixelWidth, .3 * frame.PixelHeight));
            Assert.True(picker.AcceptButton.IsEnabled);
            var choice = (picker.SelectedFraction, picker.ArticleDestination!);
            picker.Close();
            return choice;
        });
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Null(await f.Vm.Viewer!.ReadLinkAsync(0, .25, .2));
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var viewer = f.Vm.Viewer!;
        var target = Assert.IsType<PDFStudio.Rendering.PdfLinkTarget>(await viewer.ReadLinkAsync(0, .25, .2));
        Assert.Equal(1, target.PageIndex);
        Assert.Equal(5u, target.Fit);
        Assert.Equal(expected.Left, target.Left!.Value, 5);
        Assert.Equal(expected.Top, target.Top!.Value, 5);
        Assert.Equal(expected.Right - expected.Left, target.RegionWidth!.Value, 5);
        Assert.Equal(expected.Bottom - expected.Top, target.RegionHeight!.Value, 5);
        viewer.UpdateViewport(0, 110, 200);
        viewer.GoToPage(1);
        Assert.Equal(1, viewer.CurrentPage);
        viewer.FollowDestination(target);
        Assert.Equal(2, viewer.CurrentPage);
        viewer.PreviousViewCommand.Execute(null);
        Assert.Equal(1, viewer.CurrentPage);
        var first = Assert.IsType<PDFStudio.Rendering.PdfLinkTarget>(await viewer.ReadLinkAsync(0, .04, .93));
        Assert.Equal(0, first.PageIndex);
        Assert.Equal(.55, first.Left!.Value, 5);
        Assert.Equal(target, await viewer.ReadLinkAsync(0, .14, .93));
        foreach (double x in new[] { .24, .34 }) Assert.Null(await viewer.ReadLinkAsync(0, x, .93));
        var byTitle = (await viewer.ReadLinkAsync(0, .44, .93))?.ArticleFile;
        Assert.Equal(new PDFStudio.Core.Pdf.LinkedArticleFile("arquivo-distinto.pdf", null, "Noticias", 0), byTitle);
        var objects = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json-output", "--json-stream-data=none", f.Source))!["qpdf"]![1]!;
        var pageRef = System.Text.Json.Nodes.JsonNode.Parse(await ReadQpdfAsync("--json", "--json-key=pages", f.Source))!["pages"]![0]!["object"];
        var annots = objects["obj:" + pageRef]!["value"]!["/Annots"]!.AsArray();
        var action = objects["obj:" + annots.Last()]!["value"]!["/A"]!;
        Assert.Equal("/Thread", (string?)action["/S"]);
        Assert.Equal("u:Noticias", (string?)objects["obj:" + action["/D"]]!["value"]!["/I"]!["/Title"]);
        Assert.Equal(new[] {40, 40, 68, 58}, objects["obj:" + action["/B"]]!["value"]!["/R"]!.AsArray().Select(n => (int)n!));

        var folder = Directory.CreateDirectory(Path.Combine(f.Folder, "Artigos")).FullName;
        var other = Path.Combine(folder, "Edição de sábado.pdf");
        File.WriteAllBytes(other, original);
        await f.Vm.AddArticleLinkAsync((_, choices) =>
        {
            var region = choices[1].Passages[1];
            return (new Rect(.55, .2, .22, .3), new(choices[1].ThreadIndex, region.BeadIndex));
        }, other);
        Assert.True(f.Vm.HasUnsavedEdits, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var external = (await f.Vm.Viewer!.ReadLinkAsync(0, .6, .3))?.ArticleFile;
        Assert.Equal(new PDFStudio.Core.Pdf.LinkedArticleFile("Artigos/Edição de sábado.pdf", 1, null, 1), external);
        await f.Vm.FollowArticleFileAsync(external!, other);
        Assert.Equal(2, f.Vm.Tabs.Count);
        var second = f.Vm.Viewer!;
        Assert.Equal(other, second.FilePath);
        Assert.Equal(2, second.CurrentPage);
        second.UpdateViewport(0, 120, 150);
        Assert.Equal(Math.Min(150d / 18, 120d / 28), second.Zoom, 4);
        Assert.Equal(2, second.CurrentPage);
        await f.Vm.FollowArticleFileAsync(byTitle!, other);
        Assert.Same(second, f.Vm.Viewer);
        Assert.Equal(1, second.CurrentPage);
        Assert.Equal(original, File.ReadAllBytes(other));
    });

    [Fact]
    public Task ArticleReaderFollowsPrintedRegionsAcrossColumnsAndRotatedPages() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Paint(string text) => B($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
        var sample = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Threads [8 0 R] >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 150] /Resources <<>> /Contents 5 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 150] /CropBox [20 10 180 120] /Rotate 90 /Resources <<>> /Contents 6 0 R >>")),
            (5,Paint("1 0 0 rg 0 0 100 150 re f 0 1 0 rg 100 0 100 150 re f")),
            (6,Paint("0 0 1 rg 40 40 28 18 re f")),
            (8,B("<< /I << /Title (Noticia local) >> /F 9 0 R >>")),
            (9,B("<< /T 8 0 R /P 4 0 R /R [40 40 68 58] /N 10 0 R /V 11 0 R >>")),
            (10,B("<< /P 3 0 R /R [102 10 180 110] /N 11 0 R /V 9 0 R >>")),
            (11,B("<< /P 3 0 R /R [10 10 95 110] /N 9 0 R /V 10 0 R >>"))
        ]);
        File.WriteAllBytes(f.Source, sample);
        await f.Open();
        var articles = PdfArticles.Read(f.Source, default);
        var article = Assert.Single(articles);
        Assert.Equal("Noticia local", article.Title);
        Assert.Equal(new[] { 2, 1, 1 }, article.Passages.Select(p => p.Page));
        var window = new ArticleReaderWindow(f.Source, articles) { Left = -18000, ShowInTaskbar = false };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        async Task Check(byte red, byte green, byte blue)
        {
            while (window.Preview.Source is null && !window.Articles.IsEnabled) await Task.Delay(20, deadline.Token);
            Assert.True(window.Preview.Source != null, window.Status.Text);
            var pixels = new FormatConvertedBitmap((BitmapSource)window.Preview.Source!, PixelFormats.Bgra32, null, 0);
            var color = new byte[4];
            foreach (var fraction in new[] { .15, .50, .85 })
            {
                pixels.CopyPixels(new Int32Rect((int)(pixels.PixelWidth * fraction), (int)(pixels.PixelHeight * fraction), 1, 1), color, 4, 0);
                Assert.Equal(new byte[] { blue, green, red, 255 }, color);
            }
        }
        try
        {
            window.Show();
            await Check(0, 0, 255);
            window.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Check(0, 255, 0);
            window.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Check(255, 0, 0);
            Assert.False(window.Next.IsEnabled);
            window.Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Check(0, 255, 0);
        }
        finally { window.Close(); }
        await f.Vm.ReadArticlesAsync((_, items) => items[0].Passages[0].Page);
        Assert.Equal(2, f.Vm.Viewer!.CurrentPage);
        Assert.Equal(sample, File.ReadAllBytes(f.Source));
    });
}
