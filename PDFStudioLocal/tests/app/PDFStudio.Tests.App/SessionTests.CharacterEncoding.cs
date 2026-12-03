using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.Core.Compliance;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task AccessibilityFindsUnmappedCharactersInsideAFormEvenWhenTheFontDeclaresUnicode() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string content, string entries = "") =>
            B($"<< /Length {content.Length} {entries} >>\nstream\n{content}\nendstream");
        const string cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Partial def /CMapType 2 def " +
            "1 begincodespacerange <0000> <FFFF> endcodespacerange 2 beginbfchar <0001> <00E9> <0003> <00660069> endbfchar " +
            "endcmap CMapName currentdict /CMap defineresource pop end end";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 220 140] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 5 0 R /Resources << /Font << /F 8 0 R >> >> >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /CropBox [10 12 205 130] /Rotate 90 /Contents 6 0 R /Resources << /XObject << /X 7 0 R >> >> >>")),
            (5,Stream("BT /F 18 Tf 1 0 0 1 25 80 Tm <00010003> Tj ET")),
            (6,Stream("/X Do")),
            (7,Stream("BT /F 18 Tf 1 0 0 1 25 80 Tm <000100020002> Tj ET",
                "/Type /XObject /Subtype /Form /BBox [0 0 220 140] /Resources << /Font << /F 8 0 R >> >>")),
            (8,B("<< /Type /Font /Subtype /Type0 /BaseFont /ExemploCID /Encoding /Identity-H /DescendantFonts [9 0 R] /ToUnicode 10 0 R >>")),
            (9,B("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /ExemploCID /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 1000 >>")),
            (10,Stream(cmap))]);
        File.WriteAllBytes(f.Source,original);
        var findings = PdfCharacterEncoding.Inspect(f.Source,[1,2,2],default);
        var issue = Assert.Single(findings);
        Assert.Equal((2,"ExemploCID",2),(issue.Page,issue.Font,issue.Count));
        var bounds = Assert.IsType<PDFStudio.Core.Pdf.PdfRect>(issue.FirstBounds);
        Assert.InRange(bounds.Left,.43,.70);
        Assert.InRange(bounds.Top,.13,.28);
        using var session = new TaggedPdfSession(f.Source);
        var structure = await session.CheckAsync(default);
        var checkedText = await session.CheckAsync(default,null,PdfCharacterEncoding.Inspect);
        Assert.Equal("passed",EncodingRule(structure)["status"]?.ToString());
        Assert.Equal("failed",EncodingRule(checkedText)["status"]?.ToString());
        Assert.Equal((int)structure["failed"]! + 1,(int)checkedText["failed"]!);
        Assert.Equal((int)structure["passed"]! - 1,(int)checkedText["passed"]!);
        var window = new TaggedPdfWindow(f.Source,f.Source,[],() => true) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await window.CurrentWork;
            window.Tabs.SelectedItem = window.CheckTab;
            async Task Check(string pages)
            {
                window.CheckPages.Text = pages;
                window.CheckButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.CurrentWork;
            }
            await Check("");
            Assert.Contains("Falhou · Codificação de caracteres",window.Report.Text);
            Assert.Contains("Página 2 · Fonte ExemploCID",window.Report.Text);
            Assert.True(window.LocateCharacter.IsVisible);
            var open = window.Dispatcher.InvokeAsync(() => window.LocateCharacter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await WaitFor(() => window.OwnedWindows.OfType<AttachmentPreviewWindow>().Any());
            var preview = window.OwnedWindows.OfType<AttachmentPreviewWindow>().Single();
            try
            {
                await WaitFor(() => preview.PageImage.Source != null);
                Assert.Equal("Página 2 de 2",preview.Status.Text);
                var frame = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(preview.PageImage.Source);
                int[] pixels = new int[frame.PixelWidth * frame.PixelHeight];
                frame.CopyPixels(pixels,frame.PixelWidth * 4,0);
                int x = (int)(bounds.Left * frame.PixelWidth);
                int y = (int)((bounds.Top + bounds.Bottom) * .5 * frame.PixelHeight);
                Assert.Contains(pixels.Skip(y * frame.PixelWidth + x - 4).Take(6), p => (p & 0xffffff) == 0xbb3f00);
            }
            finally { preview.Close(); }
            await open;
            await window.CurrentWork;
            await Check("1");
            Assert.Contains("Aprovado · Codificação de caracteres",window.Report.Text);
            Assert.DoesNotContain("Fonte ExemploCID",window.Report.Text);
            Assert.False(window.LocateCharacter.IsVisible);
            await Check("2");
            Assert.Contains("Página 2 · Fonte ExemploCID",window.Report.Text);
            Assert.False(window.UndoButton.IsEnabled);
        }
        finally { window.Close(); }
        Assert.Equal(original,File.ReadAllBytes(f.Source));
    });

    private static JsonNode EncodingRule(JsonObject report) =>
        report["results"]!.AsArray().Single(r => (string?)r!["rule"] == "character-encoding")!;

    [Fact]
    public Task CheckingAccessibilityIncludesTheTagTextBeingTypedAndKeepsItUndoable() => Sta(async () =>
    {
        await using var f = new Fixture();
        var original = PartiallyTaggedForm();
        File.WriteAllBytes(f.Source,original);
        var window = new TaggedPdfWindow(f.Source,f.Source,[],() => true) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await window.CurrentWork;
            TaggedPdfSession.Tag Heading() => window.Tags.Items.Cast<TaggedPdfSession.Tag>().Single(tag => tag.Type == "H1");
            async Task Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await window.CurrentWork; }
            window.Tags.SelectedItem = Heading();
            window.Property.SelectedValue = "actual_text";
            window.Value.Text = "Cabeçalho para leitura";
            window.Tabs.SelectedItem = window.CheckTab;
            window.CheckPages.Text = "99";
            await Click(window.CheckButton);
            Assert.Empty(window.Report.Text);
            Assert.True(window.UndoButton.IsEnabled);
            Assert.NotEqual("Cabeçalho para leitura", (string?)Heading().Properties["actual_text"]);
            window.CheckPages.Clear();
            await Click(window.CheckButton);
            Assert.NotEmpty(window.Report.Text);
            Assert.Equal("Cabeçalho para leitura",(string?)Heading().Properties["actual_text"]);
            await Click(window.UndoButton);
            Assert.NotEqual("Cabeçalho para leitura",(string?)Heading().Properties["actual_text"]);
            await Click(window.RedoButton);
            await window.SaveCopyToAsync(f.Other);
            using var copy = new TaggedPdfSession(f.Other);
            var heading = (await copy.ReadAsync(default)).Single(tag => tag.Type == "H1");
            Assert.Equal("Cabeçalho para leitura",(string?)heading.Properties["actual_text"]);
        }
        finally { window.Close(); }
        Assert.Equal(original,File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task CharacterFailuresKeepTheExistingFontFindingWithoutCountingTheRuleTwice() => Sta(async () =>
    {
        await using var f = new Fixture();
        CopyFormFixture(f,"cid-without-unicode.pdf");
        using var session = new TaggedPdfSession(f.Source);
        var structure = await session.CheckAsync(default);
        var full = await session.CheckAsync(default,null,PdfCharacterEncoding.Inspect);
        Assert.Equal("failed",EncodingRule(structure)["status"]?.ToString());
        Assert.Equal(structure["failed"]?.ToString(),full["failed"]?.ToString());
        Assert.Equal(EncodingRule(structure)["findings"]!.AsArray().Count + 1,EncodingRule(full)["findings"]!.AsArray().Count);
        Assert.Contains("StudioQATriangles",EncodingRule(full)["findings"]!.AsArray().Last()!["message"]!.ToString());
        var window = new TaggedPdfWindow(f.Source,f.Source,[],() => true) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await window.CurrentWork;
            window.CheckButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.CurrentWork;
            Assert.Contains("Unicode declarada pela fonte StudioQATriangles",window.Report.Text);
            Assert.DoesNotContain("doesn't map its characters",window.Report.Text);
        }
        finally { window.Close(); }
    });
}
