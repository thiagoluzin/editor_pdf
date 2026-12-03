using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Core.Editing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task TextExportFollowsColumnsAndKeepsLogicalArabicDigitsAndJapaneseTogether() => Sta(async () =>
    {
        using var fixture = new Fixture();
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var normal = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = builder.AddPage(540, 300);
        for (int line = 0; line < 3; line++)
        {
            page.AddText($"Right line {line + 1}", 12, new(320, 250 - 15 * line), normal);
            page.AddText($"Left line {line + 1}", 12, new(30, 250 - 15 * line), normal);
        }
        builder.AddPage(540, 300);
        byte[] original = builder.Build();
        File.WriteAllBytes(fixture.Source, original);
        await fixture.Open();
        var engine = fixture.Vm.Viewer!.TextEngine;
        var arabic = new TextInsertionRequest(1, 30, 230, 210, "سلام 123 ABC", "Arial", 18,
            PDFStudio.DocumentModel.ModelColor.Black, PDFStudio.DocumentModel.TextAlignment.Left, 0);
        var japanese = arabic with { Text = "日本語 12", Family = "MS UI Gothic", BaselineY = 160 };
        var edits = new[] { engine.PlanInsertion(japanese), engine.PlanInsertion(arabic) };
        Assert.All(edits, edit => Assert.True(edit.CanApply, edit.Warning));
        new IncrementalPatchWriter().Apply(fixture.Source, fixture.Other, edits);
        string output = Path.Combine(fixture.Folder, "texto.txt");
        AccessibleReadingPage.ExportText(fixture.Other, output, default);
        var pages = File.ReadAllText(output).Split('\f');
        Assert.Equal(2, pages.Length);
        static string Words(string value) => System.Text.RegularExpressions.Regex.Replace(value.Trim(), @"\s+", " ");
        Assert.Equal("Left line 1 Left line 2 Left line 3 Right line 1 Right line 2 Right line 3", Words(pages[0]));
        Assert.Equal("سلام 123 ABC 日本語 12", Words(pages[1]));
        Assert.Equal(original, File.ReadAllBytes(fixture.Source));
    });

    [Fact]
    public void XmlExportKeepsTaggedReadingOrderBookmarksAndOptionalOriginalImages()
    {
        using var fixture = new Fixture();
        CopyFormFixture(fixture, "reading-order.pdf");
        string xml = Path.Combine(fixture.Folder, "leitura.xml");
        AccessibleReadingPage.ExportXml(fixture.Source, xml, false, default);
        var document = System.Xml.Linq.XDocument.Load(xml);
        var pages = document.Root!.Elements("page").ToArray();
        Assert.Equal(2, pages.Length);
        var content = pages[0].Element("content")!;
        Assert.Equal(new[] { "Leia primeiro", "Painted first" }, content.Elements("P").Select(p => p.Value));
        Assert.Equal("Mapa do bairro", (string?)content.Element("Figure")!.Attribute("alt"));
        Assert.Equal("Second page", pages[1].Element("content")!.Value);
        Assert.DoesNotContain("Footer", document.Root.Value);
        var written = File.ReadAllBytes(xml);
        Assert.Throws<OperationCanceledException>(() => AccessibleReadingPage.ExportXml(fixture.Source, xml, true, new CancellationToken(true)));
        Assert.Equal(written, File.ReadAllBytes(xml));

        CopyFormFixture(fixture, "outline-levels-actions.pdf");
        AccessibleReadingPage.ExportXml(fixture.Source, xml, false, default);
        var marks = System.Xml.Linq.XDocument.Load(xml).Root!.Element("bookmarks")!.Elements("bookmark").ToArray();
        Assert.Equal(new[] { "Parte A", "Anexo" }, marks.Select(m => (string?)m.Attribute("title")));
        var children = marks[0].Elements("bookmark").ToArray();
        Assert.Equal("1", (string?)children[0].Attribute("page"));
        Assert.Equal("Referencia", (string?)children[1].Attribute("title"));
        Assert.Null(children[1].Attribute("page"));

        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        using var stamp = new SkiaSharp.SKBitmap(16, 8);
        stamp.Erase(SkiaSharp.SKColors.DarkRed);
        using var png = stamp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        builder.AddPage(200, 100).AddPng(png.ToArray(), new UglyToad.PdfPig.Core.PdfRectangle(10, 10, 26, 18));
        File.WriteAllBytes(fixture.Other, builder.Build());
        AccessibleReadingPage.ExportXml(fixture.Other, xml, true, default);
        var image = Assert.Single(System.Xml.Linq.XDocument.Load(xml).Descendants("image"));
        using var decoded = SkiaSharp.SKBitmap.Decode(Convert.FromBase64String(image.Value));
        Assert.Equal((16, 8), (decoded.Width, decoded.Height));
        Assert.Equal(stamp.Pixels, decoded.Pixels);
        AccessibleReadingPage.ExportXml(fixture.Other, xml, false, default);
        Assert.Empty(System.Xml.Linq.XDocument.Load(xml).Descendants("image"));
    }

    [Fact]
    public Task ReadingViewFollowsTagsRespectsPagesAndSynthesizesLocalSpeech() => Sta(async () =>
    {
        using var fixture = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var path = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/reading-order.pdf");
        var first = AccessibleReadingPage.Read(path, 1, default);
        Assert.Equal("Ordem das tags", first.Order);
        Assert.Equal(string.Join(Environment.NewLine + Environment.NewLine, "Leia primeiro", "Painted first", "Mapa do bairro"), first.Text);
        Assert.Equal("Second page", AccessibleReadingPage.Read(path, 2, default).Text);
        string exported = Path.Combine(fixture.Folder, "texto.txt");
        AccessibleReadingPage.ExportText(path, exported, default);
        Assert.Equal(first.Text + "\n\f\nSecond page", await File.ReadAllTextAsync(exported));
        Assert.Throws<OperationCanceledException>(() => AccessibleReadingPage.ExportText(path, exported, new CancellationToken(true)));
        Assert.Equal(first.Text + "\n\f\nSecond page", await File.ReadAllTextAsync(exported));
        Assert.NotEmpty(AccessibleReadingPage.Read(fixture.Source, 1, default).Text);
        var window = new ReadingWindow(path, 1) { Left = -20000, Width = 420, Height = 450, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            var limit = DateTime.UtcNow.AddSeconds(20);
            while (window.Body.Text.Length == 0 && DateTime.UtcNow < limit) await Task.Delay(40);
            Assert.Equal(first.Text, window.Body.Text);
            window.TypeSize.Value = 42;
            window.UpdateLayout();
            Assert.Equal(42d, window.Body.FontSize);
            Assert.True(window.ReadPage.IsEnabled, window.Status.Text);
        }
        finally { window.Close(); }

        string wav = Path.Combine(fixture.Folder, "voz.wav");
        dynamic audio = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpFileStream", true)!)!;
        try
        {
            audio.Open(wav, 3, false);
            using var speech = new LocalSpeech();
            speech.SetAudioStream(audio);
            speech.Speak(first.Text + " <texto>", speech.DefaultVoice, 3, 2, 70);
            var limit = DateTime.UtcNow.AddSeconds(30);
            while (!speech.Finished && DateTime.UtcNow < limit) await Task.Delay(50);
            Assert.True(speech.Finished);
        }
        finally { audio.Close(); Marshal.ReleaseComObject(audio); }
        byte[] bytes = await File.ReadAllBytesAsync(wav);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(bytes, 8, 4));
        Assert.True(bytes.Length > 8000 && bytes.Skip(1024).Distinct().Count() > 32, "A síntese precisa produzir amostras de áudio.");
    });
}
