using PDFStudio.Analysis;
using PDFStudio.App;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData("")]
    [InlineData("Um arquivo de texto comum com extensão PDF.")]
    public Task OpeningAnInvalidDocumentKeepsTheLiveDraftAndAllowsSavingItAfterTheError(string invalid) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "Revisado";
        var original = File.ReadAllBytes(f.Source);
        File.WriteAllText(f.Other, invalid);
        var bad = File.ReadAllBytes(f.Other);
        f.Dialogs.Answer = System.Windows.MessageBoxResult.No;
        await f.Vm.OpenFileAsync(f.Other);
        Assert.Same(viewer, f.Vm.Viewer);
        Assert.Equal("Revisado", viewer.TextDraft!.Text);
        Assert.Contains(Path.GetFileName(f.Other), f.Dialogs.LastMessage);
        Assert.Equal(bad, File.ReadAllBytes(f.Other));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var reopened = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        Assert.Contains("Revisado", reopened.GetPage(1).Text);
    });

    [Fact]
    public Task RichCopyPreservesColumnsFontColorAndUtf8FragmentAndHonorsColumnSelection() => Sta(async () =>
    {
        using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var bold = pdf.AddTrueTypeFont(File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arialbd.ttf")));
        var normal = pdf.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Courier);
        var page = pdf.AddPage(300, 200);
        page.SetTextAndFillColor(180, 45, 70);
        page.AddText("Café", 14, new(20, 140), bold);
        page.AddText("R$ 10", 12, new(175, 140), normal);
        page.AddText("Total", 14, new(20, 100), bold);
        page.AddText("<12>", 12, new(175, 100), normal);
        pdf.AddPage(200, 100).AddText("Fim", 10, new(20, 50), normal);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        await viewer.SelectAllTextAsync(f.Source);
        FormattedSelection? read = null;
        await f.Vm.CopySelectionWithLayoutAsync(result => read = result);
        Assert.NotNull(read);
        Assert.Equal("Café\tR$ 10" + Environment.NewLine + "Total\t<12>" + Environment.NewLine + Environment.NewLine + "Fim", read.Text);
        Assert.Contains("width:155pt", read.Html);
        Assert.Contains("font-size:14pt", read.Html);
        Assert.Contains("font-weight:bold", read.Html);
        Assert.Contains("#B42D46", read.Html);
        Assert.Contains("&lt;12&gt;", read.Html);
        string header = read.WindowsHtml();
        int Offset(string field) => int.Parse(System.Text.RegularExpressions.Regex.Match(header, field + @":(\d+)").Groups[1].Value);
        var bytes = System.Text.Encoding.UTF8.GetBytes(header);
        Assert.Equal(bytes.Length, Offset("EndHTML"));
        Assert.Equal(read.Html, System.Text.Encoding.UTF8.GetString(bytes, Offset("StartFragment"), Offset("EndFragment") - Offset("StartFragment")));
        var g = viewer.GetGeometry(0);
        var a = g.ToPixels(170, 90);
        var b = g.ToPixels(255, 162);
        viewer.BeginSelection(0, a.X, a.Y, column: true);
        viewer.ExtendSelection(0, b.X, b.Y);
        viewer.EndSelection();
        await f.Vm.CopySelectionWithLayoutAsync(result => read = result);
        Assert.Equal("R$ 10" + Environment.NewLine + "<12>", read.Text);
        Assert.DoesNotContain("Caf", read.Html);
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task SelectingAGlyphMappedToALigatureOrSupplementaryCharacterCopiesEveryUnicodeScalar() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        static byte[] Stream(string s) => B($"<< /Length {s.Length} >>\nstream\n{s}\nendstream");
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")), (2, B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 130] /Resources << /Font << /F1 4 0 R >> >> /Contents 6 0 R >>")),
            (4, B("<< /Type /Font /Subtype /Type0 /BaseFont /QA /Encoding /Identity-H /DescendantFonts [7 0 R] /ToUnicode 5 0 R >>")),
            (5, Stream("begincmap\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n2 beginbfchar\n<0001> <00660069>\n<0002> <D83DDE42>\nendbfchar\nendcmap")),
            (6, Stream("BT /F1 18 Tf 15 80 Td <00010002> Tj ET")),
            (7, B("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /QA /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 8 0 R /DW 600 >>")),
            (8, B("<< /Type /FontDescriptor /FontName /QA /Flags 4 /FontBBox [0 0 750 750] /Ascent 750 /Descent 0 /CapHeight 700 /ItalicAngle 0 /StemV 75 >>")) ]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        await viewer.SelectAllTextAsync(f.Source);
        Assert.Equal("fi🙂", viewer.SelectedText);
        FormattedSelection? copy = null;
        await f.Vm.CopySelectionWithLayoutAsync(result => copy = result);
        Assert.Equal(viewer.SelectedText, copy!.Text);
        Assert.Contains("fi🙂", System.Net.WebUtility.HtmlDecode(copy.Html));
    });

    [Fact]
    public Task SelectingAllTextCopiesReadingOrderAcrossPagesAndOnlyHighlightsTheVisibleRange() => Sta(async () =>
    {
        using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        for (int i = 1; i <= 35; i++)
        {
            var page = pdf.AddPage(240, 300);
            if (i == 12) continue;
            page.AddText($"Folha {i}", 12, new(20, 210), font);
            page.AddText("Segundo trecho", 12, new(20, 150), font);
        }
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.UpdateViewport(0, 130, 240);
        await f.Vm.SelectAllDocumentTextAsync();
        Assert.True(f.Vm.CopyCommand.CanExecute(null));
        Assert.Equal(string.Join(Environment.NewLine, Enumerable.Range(1, 35).Where(i => i != 12)
            .SelectMany(i => new[] { $"Folha {i}", "Segundo trecho" })), viewer.SelectedText);
        Assert.Equal(4, viewer.Pages[0].Overlays.Count);
        Assert.Empty(viewer.Pages[34].Overlays);
        viewer.UpdateViewport(viewer.Layout!.GetPageTop(34) + 5, 130, 240);
        Assert.Equal(4, viewer.Pages[34].Overlays.Count);
        Assert.Empty(viewer.Pages[0].Overlays);
        viewer.ClearSelection();
        Assert.Empty(viewer.Pages[34].Overlays);
        Assert.False(f.Vm.CopyCommand.CanExecute(null));
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task SelectingOneColumnKeepsItsRowsAndHighlightAtNewZoomAndSearchClearsEarlierPages() => Sta(async () =>
    {
        using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var left = pdf.AddPage(240, 200);
        left.AddText("Item", 12, new(20, 135), font);
        left.AddText("Total", 12, new(140, 135), font);
        left.AddText("Cafe", 12, new(20, 95), font);
        left.AddText("Quatro", 12, new(140, 95), font);
        pdf.AddPage(240, 200).AddText("Item Final", 12, new(20, 135), font);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var g = viewer.GetGeometry(0);
        var a = g.ToPixels(205, 90);
        var b = g.ToPixels(138, 149);
        viewer.BeginSelection(0, a.X, a.Y, column: true);
        viewer.ExtendSelection(0, b.X, b.Y);
        viewer.EndSelection();
        Assert.Equal("Total" + Environment.NewLine + "Quatro", viewer.SelectedText);
        Assert.True(f.Vm.CopyCommand.CanExecute(null));
        var rect = viewer.Pages[0].Overlays.First();
        var x = rect.X;
        var width = rect.Width;
        viewer.SetZoom(viewer.Zoom * 1.5);
        await Task.Delay(350);
        Assert.Equal(x * 1.5, rect.X, 3);
        Assert.Equal(width * 1.5, rect.Width, 3);
        viewer.ClearSelection();
        Assert.False(f.Vm.CopyCommand.CanExecute(null));
        f.Vm.SearchText = "Item";
        await f.Vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(2, viewer.MatchCount);
        f.Vm.PreviousMatchCommand.Execute(null);
        Assert.Equal(2, viewer.CurrentMatchNumber);
        f.Vm.NextMatchCommand.Execute(null);
        Assert.Equal(1, viewer.CurrentMatchNumber);
        f.Vm.SearchText = "Final";
        await f.Vm.SearchCommand.ExecuteAsync(null);
        Assert.Empty(viewer.Pages[0].Overlays);
        Assert.Single(viewer.Pages[1].Overlays);
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task DocumentSearchMatchesCaseAndWholeWordsAcrossTextCommentsRepliesAndBookmarksAndOpensTheChosenPage() => Sta(async () =>
    {
        using var f = new Fixture();
        byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        const string body = "BT /F1 12 Tf 30 90 Td (SOL solo Sol) Tj ET";
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R /Outlines 8 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 160] /Resources << /Font << /F1 5 0 R >> >> /Contents 6 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 160] /Resources << >> /Annots [7 0 R 10 0 R] >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,B($"<< /Length {body.Length} >>\nstream\n{body}\nendstream")),
            (7,B("<< /Type /Annot /Subtype /Text /Rect [10 20 40 60] /Contents (Revisao SOL) /T (Ana) >>")),
            (8,B("<< /Type /Outlines /First 9 0 R /Last 9 0 R /Count 1 >>")),
            (9,B("<< /Title (Indice SOL) /Parent 8 0 R /Dest [4 0 R /Fit] >>")),
            (10,B("<< /Type /Annot /Subtype /Text /Rect [12 22 42 62] /IRT 7 0 R /Contents (Resposta SOL) /T (Bia) >>"))]);
        File.WriteAllBytes(f.Source, source);
        await f.Open();
        await f.Vm.FindDocumentContentAsync(async path =>
        {
            var dialog = new DocumentSearchWindow(path, "SOL");
            try
            {
                dialog.Whole.IsChecked = dialog.Sensitive.IsChecked = true;
                await dialog.SearchAsync();
                var hits = dialog.Results.Items.Cast<DocumentContentSearch.Hit>().ToArray();
                Assert.Equal(4, hits.Sum(h => h.Count));
                Assert.Contains(hits, h => h.Source == "Comentário" && h.Page == 2);
                Assert.Contains(hits, h => h.Source == "Resposta" && h.Page == 2);
                var mark = Assert.Single(hits, h => h.Source == "Marcador");
                dialog.Sensitive.IsChecked = false;
                dialog.Comments.IsChecked = dialog.Bookmarks.IsChecked = false;
                await dialog.SearchAsync();
                Assert.Equal(2, Assert.Single(dialog.Results.Items.Cast<DocumentContentSearch.Hit>()).Count);
                dialog.Whole.IsChecked = false;
                await dialog.SearchAsync();
                Assert.Equal(3, Assert.Single(dialog.Results.Items.Cast<DocumentContentSearch.Hit>()).Count);
                return mark;
            }
            finally { dialog.Close(); }
        });
        Assert.Equal(2, f.Vm.Viewer!.CurrentPage);
        Assert.Equal(source, File.ReadAllBytes(f.Source));
    });
}
