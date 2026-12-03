using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData("سلام 12 ABC", true)]
    [InlineData("Total 12 שלום", false)]
    public Task MixedDirectionTextKeepsLigaturesDigitsAndPhysicalAlignmentInTheSavedPdf(string sample, bool rtl) => Sta(async () =>
    {
        using var f = new Fixture();
        var blank = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        blank.AddPage(300, 200);
        File.WriteAllBytes(f.Source, blank.Build());
        await f.Open();
        var request = new TextInsertionRequest(0, 25, 72, 220, sample, "Arial", 18,
            ModelColor.Black, PDFStudio.DocumentModel.TextAlignment.Left, 0);
        var plan = f.Vm.Viewer!.TextEngine.PlanInsertion(request);
        Assert.True(plan.CanApply, plan.Warning);
        var line = Assert.Single(plan.Insertion!.Lines);
        Assert.Equal(sample, string.Concat(line.Glyphs!.Select(g => g.ClusterText)));
        if (rtl) Assert.Contains(line.Glyphs!, g => g.ClusterText == "لا");
        new IncrementalPatchWriter().Apply(f.Source, f.Other, [plan]);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Other);
        var page = pdf.GetPage(1);
        Assert.Contains(sample, page.Text);

        var format = new System.Windows.Media.FormattedText(sample, System.Globalization.CultureInfo.CurrentCulture,
            rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Arial"),
            18, System.Windows.Media.Brushes.Black, 1) { MaxTextWidth = 220,
                TextAlignment = rtl ? System.Windows.TextAlignment.Right : System.Windows.TextAlignment.Left };
        var visual = new System.Windows.Media.DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, 250, 42));
            ctx.DrawText(format, new Point(25, 28 - format.Baseline));
        }
        var reference = new System.Windows.Media.Imaging.RenderTargetBitmap(500, 84, 192, 192,
            System.Windows.Media.PixelFormats.Pbgra32);
        reference.Render(visual);
        var pixels = new byte[500 * 84 * 4];
        reference.CopyPixels(pixels, 500 * 4, 0);
        using var saved = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Other);
        using var rendered = saved.RenderPage(0, 2);
        int top = (int)Math.Round((page.Height - 72 - 28) * 2);
        int union = 0, intersection = 0;
        for (int y = 0; y < 84; y++)
        for (int x = 0; x < 500; x++)
        {
            bool expected = pixels[(500 * y + x) * 4] < 160;
            bool actual = rendered.GetPixel(x, top + y).Red < 160;
            if (actual || expected) union++;
            if (actual && expected) intersection++;
        }
        Assert.True(intersection > 300 && intersection > 0.68 * union,
            $"Sobreposição do texto composto no Windows e no PDF: {intersection}/{union}");
    });

    [Theory]
    [InlineData("Arial", "سلام 123 ABC", "مرحبا 45")]
    [InlineData("MS UI Gothic", "日本語 123 ABC", "本語 32")]
    [InlineData("MS UI Gothic", "日本語 123 ABC", "東京 7")]
    public Task ReopenedMultilingualLineCanBeEditedAndMovedWithItsExactEmbeddedFace(string family, string initial, string changed) => Sta(async () =>
    {
        using var f = new Fixture();
        var blank = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        blank.AddPage(300, 200);
        File.WriteAllBytes(f.Source, blank.Build());
        await f.Open();
        var original = new TextInsertionRequest(0, 25, 72, 220, initial, family, 18,
            ModelColor.Black, PDFStudio.DocumentModel.TextAlignment.Left, 0);
        var opening = f.Vm.Viewer!.TextEngine.PlanInsertion(original);
        Assert.True(opening.CanApply, opening.Warning);
        new IncrementalPatchWriter().Apply(f.Source, f.Other, [opening]);
        string extracted = Path.Combine(f.Folder, "leitura.txt");
        AccessibleReadingPage.ExportText(f.Other, extracted, default);
        Assert.Equal(initial, File.ReadAllText(extracted).Trim());
        CheckCopy(f.Other, initial);
        await f.Vm.OpenFileAsync(f.Other);
        await f.WaitForAnalysis();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var text = Assert.Single(page.TextObjects);
        Assert.Equal(original.Text, text.OriginalText);
        var exact = PdfEmbeddedTypeface.Read(f.Other, text.Font!);
        Assert.NotNull(exact);
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
        viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        Assert.True(viewer.TextDraft is not null, viewer.EditMessage ?? text.EditCapabilityReason);
        var edit = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        edit.Text = changed;
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage ?? edit.Warning);
        viewer.PreviewTextMove(21 * viewer.Zoom, -14 * viewer.Zoom);
        viewer.FinishTextMove(true);
        Assert.Equal(21, text.MoveOffset.X, 4);
        Assert.Equal(14, text.MoveOffset.Y, 4);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var reopened = new PdfAnalyzer().Analyze(f.Other).Pages[0];
        AccessibleReadingPage.ExportText(f.Other, extracted, default);
        Assert.Equal(changed, File.ReadAllText(extracted).Trim());
        CheckCopy(f.Other, changed);
        var result = Assert.Single(reopened.TextObjects, t => t.OriginalText == changed);
        Assert.Equal(exact, PdfEmbeddedTypeface.Read(f.Other, result.Font!));
        var expectedFile = Path.Combine(f.Folder, "esperado.pdf");
        var expected = viewer.TextEngine.PlanInsertion(original with { Text = changed, BaselineX = 46, BaselineY = 86 });
        new IncrementalPatchWriter().Apply(f.Source, expectedFile, [expected]);
        using var reader = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Other);
        using var reference = new PDFStudio.Rendering.PdfiumDocumentService().Open(expectedFile);
        using var actual = reader.RenderPage(0, 2);
        using var control = reference.RenderPage(0, 2);
        Assert.True(actual.GetPixelSpan().SequenceEqual(control.GetPixelSpan()), "A edição mudou o desenho ou a posição da linha.");

        static void CheckCopy(string file, string expected)
        {
            Assert.Equal(expected, SelectionResolver.ReadDocument(file, default).Text);
            var full = FormattedSelection.Read(file, null, default);
            Assert.Equal(expected, full.Text);
            var html = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(full.Html, "<[^>]+>", ""));
            Assert.Equal(expected, html);
            using var extractor = new PdfPigTextExtractor(file);
            var page = extractor.Extract(0);
            var digits = Assert.Single(page.Words, w => w.Text.All(char.IsAsciiDigit));
            var chosen = new Dictionary<int, HashSet<PDFStudio.Core.Pdf.PdfRect>> { [0] = [digits.Bounds] };
            Assert.Equal(digits.Text, FormattedSelection.Read(file, chosen, default).Text);
            string firstWord = expected.Split(' ')[0];
            var nonLatin = Assert.Single(page.Words, w => w.Text.Any(ch => ch > 127));
            chosen[0] = [nonLatin.Bounds];
            Assert.Equal(firstWord, FormattedSelection.Read(file, chosen, default).Text);
        }
    });

    [Fact]
    public Task DraggingAType3GlyphMovesOnlyItsPaintAndCanBeUndone() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "graphics-rendering.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1);
        viewer.UpdateViewport(0, 400, 600);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var glyph = Assert.Single(page.TextObjects, t => t.Font?.IsType3 == true);
        Assert.False(glyph.IsNativelyEditable);
        Assert.True(glyph.CanMove);
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), glyph.Quad);
        viewer.SelectObjectAt(0, corners.Average(c => c.X), corners.Average(c => c.Y));
        Assert.Same(glyph, viewer.SelectedObject);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (viewer.Pages[0].Image is null || !viewer.Pages[0].ObjectOverlays.Any(o => o.ObjectId == glyph.Id))
            await Task.Delay(20, timeout.Token);
        var overlay = viewer.Pages[0].ObjectOverlays.Single(o => o.ObjectId == glyph.Id);
        viewer.PreviewTextMove(0, -12 * viewer.Zoom);
        var drag = Assert.IsType<System.Windows.Media.ImageBrush>(overlay.Fill);
        Assert.Same(viewer.Pages[0].Image, drag.ImageSource);
        Assert.InRange(drag.Viewbox.Width, 0.10, 0.15);
        viewer.FinishTextMove(true);
        Assert.IsNotType<System.Windows.Media.ImageBrush>(overlay.Fill);
        Assert.Equal(12, glyph.MoveOffset.Y, 4);
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(default, glyph.MoveOffset);
        f.Vm.RedoCommand.Execute(null);
        using var before = new PDFStudio.Rendering.PdfiumDocumentService().OpenSnapshot(f.Source);
        using var expected = before.RenderPage(0, 1);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var saved = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        using var actual = saved.RenderPage(0, 1);
        Assert.NotEqual(expected.GetPixel(356, 153), actual.GetPixel(356, 153));
        for (var y = 0; y < expected.Height; y++)
        for (var x = 0; x < expected.Width; x++)
        {
            var color = x >= 325 && y >= 85 ? y + 12 < expected.Height ? expected.GetPixel(x, y + 12) : SkiaSharp.SKColors.White
                : expected.GetPixel(x, y);
            Assert.Equal(color, actual.GetPixel(x, y));
        }
    });

    [Theory]
    [InlineData("cid-without-unicode.pdf")]
    [InlineData("cid-filter-chain.pdf")]
    public Task TextWithoutToUnicodeCanBeEditedUsingItsEmbeddedGlyphsAndSavedWithSearchableText(string file) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, file);
        var before = File.ReadAllBytes(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var text = Assert.Single(page.TextObjects);
        Assert.Equal("ΩÁ", text.OriginalText);
        Assert.False(text.Font!.HasToUnicode);
        Assert.Equal(0x3a9, text.Font.RecoveredCidText![120]);
        Assert.True(text.IsNativelyEditable, text.EditCapabilityReason);
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
        viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        Assert.NotNull(viewer.TextDraft);
        Assert.Equal("ΩÁ", viewer.TextDraft.Text);
        viewer.TextDraft.Text = "ÁΩ";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.True(File.ReadAllBytes(f.Source).AsSpan(0, before.Length).SequenceEqual(before));
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        Assert.Equal("Private typography", pdf.Information.Title);
        var letters = pdf.GetPage(1).Letters;
        Assert.Equal("ÁΩ", string.Concat(letters.Select(l => l.Value)));
        Assert.All(letters, l => Assert.Equal("StudioQATriangles", l.FontName));
        Assert.InRange(letters[0].StartBaseLine.X, 21.99, 22.01);
        var saved = Assert.Single(new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects);
        Assert.True(saved.Font?.HasToUnicode);
        Assert.Equal("7 5 R", saved.Font!.Reference);
        Assert.Equal(new byte[] { 0, 30, 0, 120 }, saved.SourceOperandBytes);
    });

    [Fact]
    public Task TypingShowsThePdfGlyphWhenTwoFontsShareAnEmbeddedFileButMapTextDifferently() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "cid-without-unicode.pdf");
        var original = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects.Single();
        var embedded = PdfEmbeddedTypeface.Read(f.Source, original.Font!)!;
        int glyph = TrueTypeFontProgram.Load(embedded)!.GetGlyphId('Ω');
        Assert.True(glyph > 0);
        byte[] B(string value) => System.Text.Encoding.ASCII.GetBytes(value);
        byte[] Stream(byte[] data) => [.. B($"<< /Length {data.Length} >>\nstream\n"), .. data, .. B("\nendstream")];
        byte[] Font(int mapping) => B($"<< /Type /Font /Subtype /Type0 /BaseFont /StudioQATriangles /Encoding /Identity-H /DescendantFonts [6 0 R] /ToUnicode {mapping} 0 R >>");
        byte[] Characters(string hex) => Stream(B($"begincmap\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n1 beginbfchar\n<0001> <{hex}>\nendbfchar\nendcmap"));
        var sample = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 12 0 R >>")),
            (4,Font(10)), (5,Font(11)),
            (6,B("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /StudioQATriangles /FontDescriptor 7 0 R /CIDToGIDMap 9 0 R /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> >>")),
            (7,B("<< /Type /FontDescriptor /FontName /StudioQATriangles /Flags 4 /FontBBox [0 0 1000 1000] /Ascent 800 /Descent -200 /CapHeight 700 /ItalicAngle 0 /StemV 80 /FontFile2 8 0 R >>")),
            (8,Stream(embedded)), (9,Stream([0,0,(byte)(glyph >> 8),(byte)glyph])), (10,Characters("AC00")), (11,Characters("D83DDE42")),
            (12,Stream(B("BT /F1 16 Tf 25 120 Td <0001> Tj ET BT /F2 16 Tf 25 50 Td <0001> Tj ET"))) ]);
        File.WriteAllBytes(f.Source, sample);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var objects = viewer.GetPageModel(0)!.TextObjects;
        foreach (var (resource, scalar) in new[] { ("F1", 0xac00), ("F2", 0x1f642) })
        {
            var text = objects.Single(t => t.ResourceName == resource);
            var family = await viewer.DraftFonts.FindAsync(f.Source, text);
            Assert.NotNull(family);
            var face = family.GetTypefaces().Select(t => t.TryGetGlyphTypeface(out var g) ? g : null).First(g => g is not null)!;
            Assert.Equal(glyph, (int)face.CharacterToGlyphMap[scalar]);
            Assert.Equal(embedded, PdfEmbeddedTypeface.Read(f.Source, text.Font!));
        }
        Assert.Equal(sample, File.ReadAllBytes(f.Source));
    });

    [Fact]
    public Task TextEditorLoadsTheEmbeddedTypefaceFromTheDocumentWithoutInstallingIt() => Sta(async () =>
    {
        using var f = new Fixture();
        const string sample = "Fonte privada Ω";
        var plan = new TextEngine().PlanInsertion(new TextInsertionRequest(0, 25, 72, 220, sample, "Arial", 14,
            ModelColor.Black, PDFStudio.DocumentModel.TextAlignment.Left, 0));
        Assert.True(plan.CanApply, plan.Warning);
        new IncrementalPatchWriter().Apply(f.Source, f.Source, [plan]);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var selected = page.TextObjects.Single(t => t.OriginalText == sample);
        var positions = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), selected.Quad);
        viewer.BeginInlineEdit(0, positions.Average(p => p.X), positions.Average(p => p.Y));
        var panel = new TextDraftPanel(viewer, Assert.IsType<InlineTextEdit>(viewer.TextDraft));
        var box = Assert.IsType<TextBox>(panel.FindName("DraftEditor"));
        var window = new Window { Content = panel, Left = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            var stop = DateTime.UtcNow.AddSeconds(10);
            System.Windows.Media.GlyphTypeface? actual = null;
            while (DateTime.UtcNow < stop)
            {
                var chosen = new System.Windows.Media.Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch);
                if (chosen.TryGetGlyphTypeface(out actual) && actual.FontUri.IsFile &&
                    actual.FontUri.LocalPath.Contains("pdfstudio-fonts-", StringComparison.OrdinalIgnoreCase)) break;
                actual = null;
                await Task.Delay(30);
            }
            Assert.NotNull(actual);
            Assert.Equal(PdfEmbeddedTypeface.Read(f.Source, selected.Font!), File.ReadAllBytes(actual.FontUri.LocalPath));
            Assert.True(actual.CharacterToGlyphMap.ContainsKey('Ω'));
            Assert.Equal(sample, box.Text);
        }
        finally { window.Close(); }
    });
}
