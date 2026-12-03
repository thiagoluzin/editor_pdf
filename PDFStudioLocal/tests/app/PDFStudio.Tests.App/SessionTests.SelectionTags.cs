using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.Core.Compliance;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task MarkingALigatureUsesTheOriginalTwoByteGlyphAndRetainsAdjacentAdvances() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        static byte[] Stream(string s) => B($"<< /Length {s.Length} >>\nstream\n{s}\nendstream");
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 150] /Resources << /Font << /F 4 0 R >> >> /Contents 6 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type0 /BaseFont /QA /Encoding /Identity-H /DescendantFonts [7 0 R] /ToUnicode 5 0 R >>")),
            (5,Stream("begincmap\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n2 beginbfchar\n<0001> <00660069>\n<0002> <0042>\nendbfchar\nendcmap")),
            (6,Stream("BT /F 16 Tf 20 100 Td [<0002> -1000 <0001> -1000 <0002>] TJ <0002> Tj ET")),
            (7,B("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /QA /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 8 0 R /DW 600 >>")),
            (8,B("<< /Type /FontDescriptor /FontName /QA /Flags 4 /FontBBox [0 0 750 750] /Ascent 750 /Descent 0 /CapHeight 700 /ItalicAngle 0 /StemV 75 >>"))]);
        File.WriteAllBytes(f.Source,original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        using (var words = new PdfPigTextExtractor(f.Source))
        {
            var box = words.Extract(0).Words.Single(w => w.Text == "fi").Bounds;
            var p = viewer.GetGeometry(0).ToPixels(box.X + box.Width / 2,box.Y + box.Height / 2);
            viewer.KeyboardCursor = true;
            var left = viewer.GetGeometry(0).ToPixels(box.Left,box.Y + box.Height / 2);
            viewer.BeginSelection(0,left.X,left.Y);
            viewer.MoveReadingCursor(CursorMotion.Next,true);
            Assert.Equal("f",viewer.SelectedText);
            await f.Vm.TagSelectedTextAsync("Span");
            Assert.False(f.Vm.HasUnsavedEdits);
            Assert.Contains("letras juntas",f.Dialogs.LastMessage);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            viewer.KeyboardCursor = false;
            viewer.BeginSelection(0,p.X,p.Y);
            viewer.EndSelection();
        }
        await f.Vm.TagSelectedTextAsync("Span");
        Assert.True(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var before = UglyToad.PdfPig.PdfDocument.Open(original);
        using var after = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var page = after.GetPage(1);
        Assert.Equal(before.GetPage(1).Letters.Select(l => (l.Value,l.FontName,l.StartBaseLine,l.EndBaseLine)),
            page.Letters.Select(l => (l.Value,l.FontName,l.StartBaseLine,l.EndBaseLine)));
        Assert.Equal("fi",Assert.Single(Assert.Single(page.GetMarkedContents()).Letters).Value);
    });

    [Fact]
    public Task TaggingTheDocumentSelectionIncludesPendingTypingAndKeepsScreenReadingOrder() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        static byte[] Stream(string s) => B($"<< /Length {s.Length} >>\nstream\n{s}\nendstream");
        var bytes = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 310 190] /Resources << /Font << /F 5 0 R >> >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")),
            (6,Stream("BT /F 14 Tf 20 40 Td (Rodape) Tj ET BT /F 14 Tf 20 150 Td (Antigo) Tj ET")),
            (7,Stream("BT /F 14 Tf 20 150 Td (Segunda) Tj ET"))]);
        File.WriteAllBytes(f.Source,bytes);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var heading = page.TextObjects.Single(t => t.OriginalText == "Antigo");
        var points = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page,viewer.Zoom),heading.Quad);
        viewer.BeginInlineEdit(0,points.Average(p => p.X),points.Average(p => p.Y));
        Assert.IsType<PDFStudio.UI.Viewing.InlineTextEdit>(viewer.TextDraft).Text = "Novo";
        await f.Vm.SelectAllDocumentTextAsync();
        Assert.Contains("Novo",viewer.SelectedText);
        await f.Vm.TagSelectedTextAsync("P");
        Assert.Equal(bytes,File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
        using var copy = new TaggedPdfSession(f.Source);
        var tags = (await copy.ReadAsync(default)).Where(t => t.Type == "P").OrderBy(t => t.Page).ToArray();
        Assert.Equal(2,tags.Length);
        var first = await copy.ContentAsync(tags[0],default);
        Assert.Equal(new[] { "Novo","Rodape" },first["content"]!.AsArray().Select(c => ((string)c!["text"]!).Trim()));
        Assert.Equal("Segunda",((string)(await copy.ContentAsync(tags[1],default))["content"]![0]!["text"]!).Trim());
    });

    [Fact]
    public Task TaggingTwoWordsInOneNestedFormKeepsBothTagsOnTheChosenOccurrence() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        static byte[] Stream(string s,string dict = "") => B($"<< {dict} /Length {s.Length} >>\nstream\n{s}\nendstream");
        var bytes = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 340 200] /Resources << /XObject << /A 6 0 R >> >> /Contents 4 0 R >>")),
            (4,Stream("q 1 0 0 1 10 80 cm /A Do Q q 1 0 0 1 175 80 cm /A Do Q")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,Stream("/B Do","/Type /XObject /Subtype /Form /BBox [0 0 150 80] /Resources << /XObject << /B 7 0 R >> >>")),
            (7,Stream("BT /F 13 Tf 8 48 Td (Uma palavra final) Tj ET","/Type /XObject /Subtype /Form /BBox [0 0 150 80] /Resources << /Font << /F 5 0 R >> >>"))]);
        File.WriteAllBytes(f.Source,bytes);
        File.WriteAllBytes(f.Other,bytes);
        await f.Open();
        foreach (var (word,role) in new[] { ("palavra","H2"), ("final","Span") })
        {
            var viewer = f.Vm.Viewer!;
            using var extractor = new PdfPigTextExtractor(f.Source);
            var box = extractor.Extract(0).Words.Where(w => w.Text == word).OrderBy(w => w.Bounds.X).Last().Bounds;
            var point = viewer.GetGeometry(0).ToPixels(box.X + box.Width / 2,box.Y + box.Height / 2);
            viewer.BeginSelection(0,point.X,point.Y);
            viewer.EndSelection();
            Assert.Equal(word,viewer.SelectedText);
            await f.Vm.TagSelectedTextAsync(role);
            Assert.True(f.Vm.HasUnsavedEdits,f.Dialogs.LastMessage);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            await f.WaitForAnalysis();
        }
        var json = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=qpdf",f.Source))!["qpdf"]![1]!.AsObject();
        JsonNode Dict(string id) => json["obj:" + id]!["value"]!;
        var root = Dict((string)Dict((string)json["trailer"]!["value"]!["/Root"]!)["/StructTreeRoot"]!);
        var nums = Dict((string)root["/ParentTree"]!)["/Nums"]!.AsArray();
        var parents = nums[1]!.AsArray();
        Assert.Equal(2,parents.Count);
        var streams = new List<string>();
        for (int i = 0; i < parents.Count; i++)
        {
            var tag = Dict((string)parents[i]!);
            Assert.Equal(i == 0 ? "/H2" : "/Span",(string?)tag["/S"]);
            var refToInk = tag["/K"]![0]!;
            Assert.Equal(i,(int)refToInk["/MCID"]!);
            streams.Add((string)refToInk["/Stm"]!);
        }
        Assert.Equal(streams[0],streams[1]);
        Assert.Equal((int)nums[0]!, (int)json["obj:" + streams[0]]!["stream"]!["dict"]!["/StructParents"]!);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var marked = pdf.GetPage(1).GetMarkedContents().Where(m => m.MarkedContentIdentifier >= 0).ToArray();
        Assert.Equal(2,marked.Length);
        Assert.Equal(new[] { "palavra","final" },marked.Select(m => string.Concat(m.Letters.Select(l => l.Value))));
        Assert.All(marked.SelectMany(m => m.Letters),l => Assert.True(l.StartBaseLine.X > 175));
        var reading = AccessibleReadingPage.Read(f.Source,1,default);
        Assert.StartsWith("palavra" + Environment.NewLine + Environment.NewLine + "final",reading.Text);
        using var original = new PdfiumDocumentService().Open(f.Other);
        using var saved = new PdfiumDocumentService().Open(f.Source);
        using var a = original.RenderPage(0,2);
        using var b = saved.RenderPage(0,2);
        Assert.True(a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MarkingSelectedWordsPreservesInkAndTheOtherOccurrenceOfTheSamePageStream(bool existing) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        static byte[] Stream(string text) => B($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
        var objects = new List<(int,byte[])>
        {
            (1,B("<< /Type /Catalog /Pages 2 0 R " + (existing ? "/StructTreeRoot 8 0 R /MarkInfo << /Marked true >>" : "") + " >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 320 210] /Resources << /Font << /F 5 0 R >> >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Rotate 90 /Contents " + (existing ? "[7 0 R 6 0 R] /StructParents 4" : "6 0 R") + " >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")),
            (6,Stream("BT /F 13 Tf 1 0 0 1 30 145 Tm 20 TL " + (existing ? "2 0.5 (Antes ALVO Depois) \"" :
                "[(Antes A) -40 (LVO Depois)] TJ") + " ( continua) Tj ET"))
        };
        if (existing) objects.AddRange([
            (7,Stream("/P << /MCID 0 >> BDC BT /F 12 Tf 20 175 Td (Original) Tj ET EMC")),
            (8,B("<< /Type /StructTreeRoot /K 9 0 R /ParentTree 11 0 R /ParentTreeNextKey 5 /RoleMap << /Local /P >> >>")),
            (9,B("<< /Type /StructElem /S /Document /P 8 0 R /K 10 0 R >>")),
            (10,B("<< /Type /StructElem /S /P /P 9 0 R /Pg 4 0 R /K 0 >>")),
            (11,B("<< /Kids [12 0 R] >>")), (12,B("<< /Limits [4 4] /Nums [4 [10 0 R]] >>"))]);
        byte[] original = SyntheticPdf.Write(objects);
        File.WriteAllBytes(f.Source,original);
        File.WriteAllBytes(f.Other,original);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var window = new MainWindow(f.Vm,services) { Left = -16000, ShowInTaskbar = false };
        try
        {
            window.Show();
            Assert.False(window.TagSelectionMenu.IsEnabled);
            SelectWord();
            await System.Windows.Threading.Dispatcher.Yield();
            Assert.True(window.TagSelectionMenu.IsEnabled);
            window.TagHeadingMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitFor(() => !f.Vm.IsBusy);
            Assert.True(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
            await f.WaitForAnalysis();
            SelectWord();
            await f.Vm.TagSelectedTextAsync("P");
            Assert.Contains("já tem marcação",f.Dialogs.LastMessage);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { window.Close(); }
        using var saved = new TaggedPdfSession(f.Source);
        var tags = await saved.ReadAsync(default);
        var title = Assert.Single(tags,t => t.Type == "H1");
        Assert.Equal(2,title.Page);
        var content = await saved.ContentAsync(title,default);
        Assert.Equal("ALVO",string.Concat(content["content"]!.AsArray().Select(e => (string?)e!["text"])).Trim());
        Assert.Equal(existing ? 1 : 0,tags.Count(t => t.Type == "P"));
        var json = JsonNode.Parse(await ReadQpdfAsync("--json","--json-key=pages","--json-key=qpdf",f.Source))!;
        JsonNode Dict(string id) => json["qpdf"]![1]!["obj:" + id]!["value"]!;
        var catalog = Dict((string)json["qpdf"]![1]!["trailer"]!["value"]!["/Root"]!);
        var root = Dict((string)catalog["/StructTreeRoot"]!);
        var first = Dict((string)json["pages"]![0]!["object"]!);
        var second = Dict((string)json["pages"]![1]!["object"]!);
        Assert.Null(first["/StructParents"]);
        Assert.NotNull(second["/StructParents"]);
        if (existing) Assert.Equal("/P",(string?)root["/RoleMap"]!["/Local"]);
        var nums = Dict((string)root["/ParentTree"]!)["/Nums"]!.AsArray();
        Assert.Equal((int)second["/StructParents"]!,(int)nums[0]!);
        Assert.Equal("/H1",(string?)Dict((string)nums[1]!.AsArray().Last()!)["/S"]);
        using var before = new PdfiumDocumentService().Open(f.Other);
        using var after = new PdfiumDocumentService().Open(f.Source);
        for (int i = 0; i < 2; i++)
        {
            using var a = before.RenderPage(i,2);
            using var b = after.RenderPage(i,2);
            Assert.True(a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()),$"Página {i+1}");
        }

        void SelectWord()
        {
            var viewer = f.Vm.Viewer!;
            viewer.GoToPage(2);
            using var extract = new PdfPigTextExtractor(f.Source);
            var box = extract.Extract(1).Words.Single(w => w.Text == "ALVO").Bounds;
            var point = viewer.GetGeometry(1).ToPixels(box.X + box.Width/2,box.Y + box.Height/2);
            viewer.BeginSelection(1,point.X,point.Y);
            viewer.EndSelection();
            Assert.Equal("ALVO",viewer.SelectedText);
        }
    });
}
