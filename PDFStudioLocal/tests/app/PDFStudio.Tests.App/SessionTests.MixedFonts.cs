using System.IO;
using System.Windows.Controls;
using System.Windows.Documents;
using PDFStudio.Analysis;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task LightAndDarkTextStayLegibleWhileTypingAndKeepTheirOriginalInkAndPositions() => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        const string content = "0 g 43 174 47 23 re f BT /F1 16 Tf 1 g 1 0 0 1 48 180 Tm (ALFA ) Tj " +
            "/F2 16 Tf 0 g 1 0 0 1 94 180 Tm (BETA) Tj ET";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 320 230] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>")),
            (6,B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream"))]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        viewer.EditParagraphCommand.Execute(null);
        var editor = (RichTextBox)new TextDraftPanel(viewer, Assert.IsType<InlineTextEdit>(viewer.TextDraft)).FindName("StyledEditor");
        var words = Assert.Single(editor.Document.Blocks.Cast<Paragraph>()).Inlines.Cast<Span>().ToArray();
        Assert.Equal(2, words.Length);
        var original = viewer.GetPageModel(0)!.TextObjects.Select(t => (t.FillColor, Font: t.Font?.BaseFont, t.TransformMatrix)).ToArray();
        for (int i = 0; i < words.Length; i++)
        {
            var ink = ((System.Windows.Media.SolidColorBrush)words[i].Foreground).Color;
            var paper = Assert.IsType<System.Windows.Media.SolidColorBrush>(words[i].Background ?? editor.Background).Color;
            Assert.Equal(i == 0 ? System.Windows.Media.Colors.White : System.Windows.Media.Colors.Black, ink);
            Assert.Equal(i == 0 ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White, paper);
        }
        ((Run)words[0].Inlines.FirstInline!).Text = "SUL ";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        Assert.Equal(new[] { "SUL", "BETA" }, saved.Select(t => t.OriginalText.Trim()));
        Assert.Equal(original, saved.Select(t => (t.FillColor, t.Font?.BaseFont, t.TransformMatrix)));
    });

    [Fact]
    public Task ReplaceOneHitInUnsavedDuplicateKeepsOriginalPageAndFileUntilSave() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "mixed-font-line.pdf");
        var original = File.ReadAllBytes(f.Source);
        await f.Open();
        f.Vm.Thumbnails!.Items[0].IsSelected = true;
        f.Vm.Thumbnails.DuplicateCommand.Execute(null);
        var viewer = await f.Vm.PrepareTextSearchAsync();
        Assert.NotNull(viewer);
        Assert.Equal(2, viewer.PageCount);
        Assert.True(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        var dialog = new PDFStudio.App.FindReplaceWindow(viewer);
        try
        {
            dialog.Query.Text = "BETA";
            dialog.Replacement.Text = "VIDA";
            await dialog.FindAsync();
            Assert.Equal(2, dialog.Results.Items.Count);
            dialog.Results.SelectedIndex = 1;
            dialog.One.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.Contains("1 ocorrência", dialog.Status.Text);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var pages = new PdfAnalyzer().Analyze(f.Source).Pages;
            Assert.Contains(pages[0].TextObjects, t => t.OriginalText.Trim() == "BETA");
            Assert.Contains(pages[1].TextObjects, t => t.OriginalText.Trim() == "VIDA");
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public Task ReplaceAllAcrossFontRunsKeepsPositionsAndUndoesBothPagesInOneStep() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "mixed-font-line.pdf");
        File.Copy(f.Source, f.Other, true);
        Assert.True(new PDFStudio.Core.Editing.QpdfTool().Merge([f.Other, f.Other], f.Source).Success);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var original = new PdfAnalyzer().Analyze(f.Source).Pages.SelectMany(p => p.TextObjects)
            .Select(t => (t.OriginalText, BaseFont: t.Font?.BaseFont, t.TransformMatrix)).ToArray();
        var dialog = new PDFStudio.App.FindReplaceWindow(viewer);
        try
        {
            dialog.Query.Text = "alfa beta";
            dialog.MatchCase.IsChecked = true;
            await dialog.FindAsync();
            Assert.Empty(dialog.Results.Items);
            dialog.MatchCase.IsChecked = false;
            dialog.WholeWords.IsChecked = true;
            dialog.Replacement.Text = "ALFA VIDA";
            await dialog.FindAsync();
            Assert.Equal(2, dialog.Results.Items.Count);
            var initial = viewer.Stack!.UndoCount;
            dialog.All.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.Equal(initial + 1, viewer.Stack.UndoCount);
            f.Vm.UndoCommand.Execute(null);
            Assert.All(Enumerable.Range(0, 2), i => Assert.Contains(viewer.GetPageModel(i)!.TextObjects, o => o.CurrentText.Trim() == "BETA"));
            f.Vm.RedoCommand.Execute(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var saved = new PdfAnalyzer().Analyze(f.Source).Pages.SelectMany(p => p.TextObjects).ToArray();
            Assert.Equal(original.Length, saved.Length);
            for (int i = 0; i < saved.Length; i++)
            {
                Assert.Equal(original[i].OriginalText.Replace("BETA", "VIDA"), saved[i].OriginalText);
                Assert.Equal(original[i].BaseFont, saved[i].Font?.BaseFont);
                Assert.Equal(original[i].TransformMatrix, saved[i].TransformMatrix);
            }
        }
        finally { dialog.Close(); }
    });

    [Theory]
    [InlineData(0)] [InlineData(1)]
    public Task EditingAngledAndShearedTextKeepsItsAxesAndTheFollowingGlyphs(int pageIndex) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "rotated-skewed-text.pdf");
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.GoToPage(pageIndex + 1);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(pageIndex)!;
        var target = page.TextObjects.Single(t => t.CurrentText == "MAPA");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), target.Quad);
        viewer.BeginInlineEdit(pageIndex, corners.Average(p => p.X), corners.Average(p => p.Y));
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        draft.Text = draft.ParagraphLines is { } lines ? string.Join(Environment.NewLine, lines.Select(t => t == target ? "CÉU" : t.CurrentText)) : "CÉU";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        using var before = UglyToad.PdfPig.PdfDocument.Open(File.ReadAllBytes(f.Source));
        var original = before.GetPage(pageIndex + 1).Letters;
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var after = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var saved = after.GetPage(pageIndex + 1).Letters;
        Assert.Equal("CÉUVIZINHO", string.Concat(saved.Select(g => g.Value)));
        Assert.Equal(original[0].FontName, saved[0].FontName);
        Assert.Equal(original[0].StartBaseLine.X, saved[0].StartBaseLine.X, 3);
        Assert.Equal(original[0].StartBaseLine.Y, saved[0].StartBaseLine.Y, 3);
        foreach (var (a, b) in original.Skip(4).Zip(saved.Skip(3)))
        {
            Assert.Equal(a.StartBaseLine.X, b.StartBaseLine.X, 3);
            Assert.Equal(a.StartBaseLine.Y, b.StartBaseLine.Y, 3);
        }
        var edited = new PdfAnalyzer().Analyze(f.Source).Pages[pageIndex].TextObjects.Single(t => t.CurrentText == "CÉU");
        Assert.Equal(target.TransformMatrix, edited.TransformMatrix);
    });

    [Theory]
    [InlineData(0, false)] [InlineData(1, false)] [InlineData(2, false)] [InlineData(3, false)]
    [InlineData(0, true)] [InlineData(1, true)] [InlineData(2, true)] [InlineData(3, true)]
    public Task EditingAndDraggingFromTheBoldWordMovesTheWholeMixedParagraph(int turns, bool uniformFont) => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var source = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/mixed-paragraph.pdf");
        if (uniformFont)
        {
            // Keep the text operators and their positions, changing only the font selection.
            var contents = File.ReadAllText(source, System.Text.Encoding.Latin1).Replace("/F2 16 Tf", "/F1 16 Tf");
            source = Path.Combine(f.Folder, "mesma-fonte.pdf");
            File.WriteAllText(source, contents, System.Text.Encoding.Latin1);
        }
        if (turns == 0) File.Copy(source, f.Source, true);
        else
        {
            var pages = new PDFStudio.Core.Editing.PageSequence(1);
            for (var i = 0; i < turns; i++) pages.ApplyRotate([pages.Visible[0].Id], 1);
            new PDFStudio.Core.Editing.IncrementalPatchWriter().Apply(source, f.Source, [], pages);
        }
        (string Text, string? Font, double X, double Y)[] Words()
        {
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            return pdf.GetPage(1).Letters.GroupBy(letter => letter.TextSequence)
                .Select(group => (string.Concat(group.Select(l => l.Value)).TrimEnd(), group.First().FontName,
                    group.First().StartBaseLine.X, group.First().StartBaseLine.Y)).ToArray();
        }
        var before = Words();
        await f.Open();
        var v = f.Vm.Viewer!;
        v.IsEditMode = true;
        var page = v.ObjectProvider!.GetPageModel(0)!;
        var selected = page.TextObjects.Single(t => t.OriginalText == "GAMA");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, v.Zoom), selected.Quad);
        v.SelectObjectAt(0, corners.Average(c => c.X), corners.Average(c => c.Y));
        v.EditParagraphCommand.Execute(null);
        var draft = Assert.IsType<InlineTextEdit>(v.TextDraft);
        var editor = (RichTextBox)new TextDraftPanel(v, draft).FindName("StyledEditor");
        var paragraphs = editor.Document.Blocks.Cast<Paragraph>().ToArray();
        Assert.Equal(2, paragraphs.Length);
        foreach (var para in paragraphs) Assert.Equal(2, para.Inlines.Count);
        var groupCorners = page.TextObjects.Where(t => t.OriginalText != "Fora")
            .SelectMany(t => TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, v.Zoom), t.Quad)).ToArray();
        Assert.All(groupCorners, pt =>
        {
            Assert.InRange(pt.X, draft.X, draft.X + draft.Width);
            Assert.InRange(pt.Y, draft.Y, draft.Y + draft.Height);
        });
        var end = (Span)paragraphs[1].Inlines.LastInline!;
        ((Run)end.Inlines.FirstInline!).Text = "SUL";
        Assert.True(v.CommitInlineEdit(), v.EditMessage);
        v.MoveParagraphTogether = true;
        v.PreviewTextMove(v.Zoom * 11, v.Zoom * -9);
        v.FinishTextMove(true);
        Assert.Equal(4, page.TextObjects.Count(t => t.MoveOffset.X == 11 && t.MoveOffset.Y == 9));
        f.Vm.UndoCommand.Execute(null);
        Assert.All(page.TextObjects, t => Assert.Equal(default, t.MoveOffset));
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var after = Words();
        Assert.Equal(5, before.Length);
        Assert.Equal(before.Length, after.Length);
        foreach (var original in before)
        {
            var delta = original.Text == "Fora" ? 0 : 1;
            Assert.Contains(after, t => t.Text == (original.Text == "GAMA" ? "SUL" : original.Text) && t.Font == original.Font &&
                Math.Abs(t.X - original.X - 11 * delta) < .01 && Math.Abs(t.Y - original.Y - 9 * delta) < .01);
        }
    });

    [Theory]
    [InlineData(".8660254 .5 -.5 .8660254 85 82", 90)]
    [InlineData(".8660254 -.5 .5 .8660254 64 165", 0)]
    [InlineData("1 .25 .15 1 40 60", 270)]
    [InlineData("0 1 -1 0 100 50", 180)]
    public Task EditingAnInclinedParagraphKeepsItsFourRunsTogetherAndTheNeighborInPlace(string matrix, int rotation) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        string content = $"q {matrix} cm " +
            "BT /F1 14 Tf 1 0 0 1 0 30 Tm (NOVA ) Tj /F2 14 Tf 1 0 0 1 43 30 Tm (ROTA) Tj ET " +
            "BT /F1 14 Tf 1 0 0 1 0 10 Tm (NOVA ) Tj /F2 14 Tf 1 0 0 1 43 10 Tm (META) Tj ET " +
            "BT /F1 14 Tf 1 0 0 1 164 30 Tm (FORA) Tj ET Q";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 350 310] /Rotate {rotation} /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >> /Contents 6 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Bold >>")),
            (6,B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream"))]));
        using var before = UglyToad.PdfPig.PdfDocument.Open(File.ReadAllBytes(f.Source));
        await f.Open();
        var v = f.Vm.Viewer!;
        v.IsEditMode = true;
        var page = v.GetPageModel(0)!;
        var target = page.TextObjects.Single(t => t.CurrentText == "META");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, v.Zoom), target.Quad);
        var x = corners.Average(c => c.X);
        var y = corners.Average(c => c.Y);
        v.BeginInlineEdit(0, x, y);
        Assert.Equal(new[] { "NOVA ", "META" }, v.TextDraft!.ParagraphLines!.Select(t => t.CurrentText));
        v.CancelInlineEdit();
        v.SelectObjectAt(0, x, y);
        v.EditParagraphCommand.Execute(null);
        var draft = Assert.IsType<InlineTextEdit>(v.TextDraft);
        Assert.Equal(new[] { "NOVA ", "ROTA", "NOVA ", "META" }, draft.ParagraphLines!.Select(t => t.CurrentText));
        var editor = (RichTextBox)new TextDraftPanel(v, draft).FindName("StyledEditor");
        var rows = editor.Document.Blocks.Cast<Paragraph>().ToArray();
        Assert.Equal(2, rows.Length);
        ((Run)((Span)rows[0].Inlines.LastInline!).Inlines.FirstInline!).Text = "VIA";
        Assert.True(v.CommitInlineEdit(), v.EditMessage);
        v.MoveParagraphTogether = true;
        v.PreviewTextMove(11 * v.Zoom, -9 * v.Zoom);
        v.FinishTextMove(true);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var after = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var oldRuns = before.GetPage(1).Letters.GroupBy(l => l.TextSequence).ToArray();
        var newRuns = after.GetPage(1).Letters.GroupBy(l => l.TextSequence).ToArray();
        Assert.Equal(5, newRuns.Length);
        foreach (var (oldRun, newRun) in oldRuns.Zip(newRuns))
        {
            var a = oldRun.First();
            var b = newRun.First();
            string oldText = string.Concat(oldRun.Select(l => l.Value));
            Assert.Equal(oldText == "ROTA" ? "VIA" : oldText, string.Concat(newRun.Select(l => l.Value)));
            Assert.Equal(a.FontName, b.FontName);
            Assert.Equal(a.FontSize, b.FontSize, 3);
            Assert.Equal(a.StartBaseLine.X + (oldText == "FORA" ? 0 : 11), b.StartBaseLine.X, 3);
            Assert.Equal(a.StartBaseLine.Y + (oldText == "FORA" ? 0 : 9), b.StartBaseLine.Y, 3);
            Assert.Equal(Math.Atan2(a.EndBaseLine.Y - a.StartBaseLine.Y, a.EndBaseLine.X - a.StartBaseLine.X),
                Math.Atan2(b.EndBaseLine.Y - b.StartBaseLine.Y, b.EndBaseLine.X - b.StartBaseLine.X), 3);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task MovingANarrowColumnKeepsBothRowsOfTheNeighborAtTheirOriginalCoordinates(bool fullColumn) => Sta(async () =>
    {
        using var f = new Fixture();
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        var firstRow = fullColumn ? "1 0 0 1 80 210 Tm (A1) Tj " : "";
        string content = $"BT /F 14 Tf 1 0 0 1 50 210 Tm (A1) Tj {firstRow}" +
            "1 0 0 1 50 190 Tm (A2) Tj 1 0 0 1 80 190 Tm (A2) Tj ET";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 250] /Resources << /Font << /F 4 0 R >> >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>")),
            (5,B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream"))]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var lowerRight = page.TextObjects.Single(t => t.CurrentText == "A2" && t.BoundingBox.Left > 75);
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), lowerRight.Quad);
        viewer.SelectObjectAt(0, corners.Average(c => c.X), corners.Average(c => c.Y));
        viewer.MoveParagraphTogether = true;
        viewer.PreviewTextMove(20 * viewer.Zoom, 0);
        viewer.FinishTextMove(true);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var saved = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var origins = saved.GetPage(1).Letters.GroupBy(l => l.TextSequence).Select(g => g.First().StartBaseLine).ToArray();
        var expected = new List<(double X, double Y)> { (50, 210) };
        if (fullColumn) expected.Add((100, 210));
        expected.Add((50, 190));
        expected.Add((100, 190));
        Assert.Equal(expected.Count, origins.Length);
        foreach (var (actual, wanted) in origins.Zip(expected))
        {
            Assert.Equal(wanted.X, actual.X, 3);
            Assert.Equal(wanted.Y, actual.Y, 3);
        }
    });

    [Fact]
    public Task AccentsUseTheOriginalMacRomanAndCustomCharacterCodes() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/simple-font-encodings.pdf"), f.Source, true);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        foreach (var target in page.TextObjects)
        {
            var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), target.Quad);
            viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
            Assert.True(viewer.TextDraft is not null, viewer.EditMessage);
            viewer.TextDraft.Text = target.OriginalText == "ABCD" ? "çéá" : "Été";
            Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        }
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        Assert.Equal("Étéçéá", string.Concat(letters.Select(l => l.Value)));
        Assert.Contains("Helvetica", letters[0].FontName);
        Assert.Contains("Times", letters[3].FontName);
        Assert.Equal(new byte[] { 40, 41, 92 }, new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects[1].SourceOperandBytes);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ShorteningAHorizontalRunPreservesTheNextBaselineAndQuoteOperators(bool changeFont) => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/chained-text-shows.pdf"), f.Source, true);
        await f.Open();
        var original = Glyphs();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        foreach (var (before, after) in new[] { ("ALFA ", "A("), ("SEGUINTE", "LINHA"), ("FINAL", "FIM") })
        {
            var target = Assert.Single(page.TextObjects, t => t.OriginalText == before);
            var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), target.Quad);
            viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
            var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
            draft.AllowLayoutChange = true;
            draft.Text = draft.ParagraphLines is { } runs
                ? string.Join(Environment.NewLine, runs.Select(t => t == target ? after : t.CurrentText)) : after;
            Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
            if (changeFont && before == "ALFA ")
            {
                viewer.SelectObjectAt(0, corners.Average(p => p.X), corners.Average(p => p.Y));
                viewer.TextStyle.Family = "Arial";
                Assert.True(viewer.TextStyle.ApplyCommand.CanExecute(null), viewer.TextStyle.Message);
                viewer.TextStyle.ApplyCommand.Execute(null);
            }
            if (before == "FINAL")
            {
                viewer.PreviewTextMove(12, 15);
                viewer.FinishTextMove(true);
                Assert.NotEqual(default, target.MoveOffset);
            }
        }
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = Glyphs();
        foreach (var word in new[] { "BETA", "VIZINHO" })
        {
            var first = original.Text.IndexOf(word, StringComparison.Ordinal);
            var second = saved.Text.IndexOf(word, StringComparison.Ordinal);
            Assert.True(first >= 0 && second >= 0, saved.Text);
            for (var i = 0; i < word.Length; i++)
            {
                Assert.Equal(original.Letters[first + i].StartBaseLine.X, saved.Letters[second + i].StartBaseLine.X, 4);
                Assert.Equal(original.Letters[first + i].StartBaseLine.Y, saved.Letters[second + i].StartBaseLine.Y, 4);
            }
        }
        Assert.Contains("A(", saved.Text);
        if (changeFont) Assert.Contains("Arial", saved.Letters[0].FontName);
        Assert.Contains("LINHA", saved.Text);
        Assert.Contains("FIM", saved.Text);
        var moved = Assert.Single(page.TextObjects, t => t.OriginalText == "FINAL");
        var start = original.Letters[original.Text.IndexOf("FINAL", StringComparison.Ordinal)].StartBaseLine;
        var end = saved.Letters[saved.Text.IndexOf("FIM", StringComparison.Ordinal)].StartBaseLine;
        Assert.Equal(start.X + moved.MoveOffset.X, end.X, 4);
        Assert.Equal(start.Y + moved.MoveOffset.Y, end.Y, 4);

        (string Text, UglyToad.PdfPig.Content.Letter[] Letters) Glyphs()
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            var letters = doc.GetPage(1).Letters.ToArray();
            return (string.Concat(letters.Select(l => l.Value)), letters);
        }
    });

    [Fact]
    public Task ReplacingASelectionAcrossFontsKeepsTheSuffixInItsOriginalFont() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/mixed-font-line.pdf"), f.Source, true);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var first = Assert.Single(page.TextObjects, t => t.OriginalText.Trim() == "ALFA");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), first.Quad);
        viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        var panel = new TextDraftPanel(viewer, draft);
        var editor = Assert.IsType<RichTextBox>(panel.FindName("StyledEditor"));
        var paragraph = Assert.IsType<Paragraph>(editor.Document.Blocks.FirstBlock);
        var spans = paragraph.Inlines.Cast<Span>().ToArray();
        var a = (Run)spans[0].Inlines.FirstInline!;
        var b = (Run)spans[1].Inlines.FirstInline!;
        editor.Selection.Select(a.ContentStart.GetPositionAtOffset(1)!, b.ContentStart.GetPositionAtOffset(2)!);
        editor.Selection.Text = "X";
        Assert.Equal(new[] { "AX", "TA" }, draft.Text.ReplaceLineEndings("\n").Split('\n'));
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters.Take(4).ToArray();
        Assert.Equal("AXTA", string.Concat(letters.Select(l => l.Value)));
        Assert.Contains("Helvetica", letters[1].FontName);
        Assert.Contains("Times", letters[2].FontName);
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task MixedFontLineEditsThroughOneWindowWithoutChangingTheAdjacentColumn(int turns) => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var sample = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/mixed-font-line.pdf");
        if (turns == 0) File.Copy(sample, f.Source, true);
        else
        {
            var pages = new PDFStudio.Core.Editing.PageSequence(1);
            for (var i = 0; i < turns; i++) pages.ApplyRotate([pages.Visible[0].Id], 1);
            new PDFStudio.Core.Editing.IncrementalPatchWriter().Apply(sample, f.Source, [], pages);
        }
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var anchor = Assert.Single(page.TextObjects, t => t.OriginalText == "BETA");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), anchor.Quad);
        viewer.BeginInlineEdit(0, corners.Average(c => c.X), corners.Average(c => c.Y));
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        Assert.True(draft.IsMixedStyleLine);
        Assert.Equal(2, draft.ParagraphLines!.Count);
        var window = new TextDraftWindow(viewer, draft);
        try
        {
            var editor = Assert.IsType<RichTextBox>(window.Editor.FindName("StyledEditor"));
            var paragraph = Assert.IsType<Paragraph>(editor.Document.Blocks.FirstBlock);
            var spans = paragraph.Inlines.Cast<Span>().ToArray();
            Assert.NotEqual(spans[0].FontFamily, spans[1].FontFamily);
            Assert.IsType<Run>(spans[0].Inlines.FirstInline).Text = "SOL ";
            Assert.IsType<Run>(spans[1].Inlines.FirstInline).Text = "LUA";
            Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        }
        finally { window.Close(); }
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal("BETA", anchor.CurrentText);
        Assert.Contains(page.TextObjects, t => t.CurrentText.TrimEnd() == "ALFA");
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var after = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        foreach (var (original, edited) in new[] {("ALFA", "SOL"), ("BETA", "LUA"), ("TOTAL", "TOTAL"), ("OUTRA LINHA", "OUTRA LINHA")})
        {
            var before = Assert.Single(page.TextObjects, t => t.OriginalText.TrimEnd() == original);
            var saved = Assert.Single(after, t => t.OriginalText.TrimEnd() == edited);
            Assert.Equal(before.Font?.BaseFont, saved.Font?.BaseFont);
            Assert.Equal(before.TransformMatrix, saved.TransformMatrix);
        }
    });
}
