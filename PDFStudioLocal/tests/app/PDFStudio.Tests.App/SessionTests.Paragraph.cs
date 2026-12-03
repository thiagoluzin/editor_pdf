using System.IO;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task NativeAuditDetectsTextBehindSolidRectangleWithoutDisclosingIt() => Sta(async () =>
    {
        using var f = new Fixture();
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PDFStudioLocal.slnx"))) dir = dir.Parent;
        File.Copy(Path.Combine(dir!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/covered-text-audit.pdf"), f.Source, true);
        await f.Open();
        await f.Vm.AuditRedactionsCommand.ExecuteAsync(null);
        Assert.Contains("Página 1", f.Vm.RedactionSummaryText);
        Assert.DoesNotContain("MARCADOR", f.Vm.RedactionSummaryText);
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task ParagraphCanGrowThenMoveAndSaveAsOneGroup(int turn) => Sta(async () =>
    {
        using var f = new Fixture();
        File.Copy(f.Other, f.Source, true);
        if (turn != 0)
        {
            var pages = new PageSequence(1);
            pages.ApplyRotate([pages.Visible[0].Id], turn);
            new IncrementalPatchWriter().Apply(f.Source, f.Source, [], pages);
        }
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var group = ParagraphClusterer.GroupPageParagraphs(page).First(block => block.Lines.Count == 2);
        var first = group.Lines[0];
        var before = group.Lines.Select(line => (line.CurrentText, line.BoundingBox)).ToArray();
        var points = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), first.Quad);
        viewer.SelectObjectAt(0, points.Average(p => p.X), points.Average(p => p.Y));
        viewer.EditParagraphCommand.Execute(null);
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        draft.AllowLayoutChange = true;
        draft.Text += Environment.NewLine + "Fim.";
        viewer.MoveParagraphTogether = true;
        if (turn % 2 == 0)
        {
            Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
            viewer.PreviewTextMove(8 * viewer.Zoom, -5 * viewer.Zoom);
            viewer.FinishTextMove(true);
        }
        else
        {
            viewer.TextLeftPt = (first.BoundingBox.Left + 8).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            viewer.TextTopPt = (page.HeightPt - first.BoundingBox.Top - 5).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(viewer.PositionSelectedTextCommand.CanExecute(null));
            await viewer.PositionSelectedTextCommand.ExecuteAsync(null);
            Assert.Null(viewer.TextDraft);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.All(group.Lines, line => Assert.Equal(default, line.MoveOffset));
            Assert.EndsWith("\nFim.", group.Lines[^1].CurrentText);
            await f.Vm.RedoCommand.ExecuteAsync(null);
        }
        Assert.EndsWith("\nFim.", group.Lines[^1].CurrentText);
        Assert.All(group.Lines, line => Assert.Equal(8, line.MoveOffset.X, 3));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0];
        var added = Assert.Single(saved.TextObjects, line => line.CurrentText == "Fim.");
        var originalLast = Assert.Single(saved.TextObjects, line => line.CurrentText == before[^1].CurrentText);
        Assert.Equal(originalLast.ResourceName, added.ResourceName);
        Assert.Equal(originalLast.RawFontSize, added.RawFontSize);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        var allText = string.Concat(letters.Select(l => l.Value));
        (double X, double Y) Baseline(string name)
        {
            var p = letters[allText.IndexOf(name, StringComparison.Ordinal)].StartBaseLine;
            return saved.DisplayToPage.Transform(p.X, p.Y);
        }
        var a = Baseline(before[0].CurrentText);
        var b = Baseline(before[^1].CurrentText);
        var c = Baseline("Fim.");
        Assert.Equal(b.X, c.X, 2);
        Assert.Equal(a.Y - b.Y, b.Y - c.Y, 2);
        foreach (var (value, rect) in before)
        {
            var moved = Assert.Single(saved.TextObjects, line => line.CurrentText == value);
            Assert.Equal(rect.Left + 8, moved.BoundingBox.Left, 2);
            Assert.Equal(rect.Bottom + 5, moved.BoundingBox.Bottom, 2);
        }
    });

    [Fact]
    public Task ParagraphEditsOriginalLinesAtomicallyAndPreservesBaselinesAfterSave() => Sta(async () =>
    {
        using var f = new Fixture();
        File.Copy(f.Other, f.Source, overwrite: true);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var group = ParagraphClusterer.GroupPageParagraphs(page).First(block => block.Lines.Count >= 2);
        var first = group.Lines[0];
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), first.Quad);
        viewer.SelectObjectAt(0, corners.Average(c => c.X), corners.Average(c => c.Y));
        viewer.MoveParagraphTogether = true;
        viewer.PreviewTextMove(10 * viewer.Zoom, 4 * viewer.Zoom);
        viewer.FinishTextMove(true);
        Assert.All(group.Lines, line => { Assert.Equal(10, line.MoveOffset.X, 3); Assert.Equal(-4, line.MoveOffset.Y, 3); });
        f.Vm.UndoCommand.Execute(null);
        Assert.All(group.Lines, line => Assert.Equal(default, line.MoveOffset));
        viewer.EditParagraphCommand.Execute(null);
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        var original = group.Lines.Select(line => line.CurrentText).ToArray();
        Assert.Equal(string.Join(Environment.NewLine, original), draft.Text);
        Assert.False(f.Vm.HasUnsavedEdits);
        var rows = original.ToArray();
        rows[0] = "Um";
        rows[1] = "Dois";
        draft.Text = string.Join(Environment.NewLine, rows) + Environment.NewLine + "Fim";
        Assert.False(viewer.CommitInlineEdit());
        Assert.Equal(original, group.Lines.Select(line => line.CurrentText));
        draft.Text = string.Join(Environment.NewLine, rows);
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        Assert.Equal(rows, group.Lines.Select(line => line.CurrentText));
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(original, group.Lines.Select(line => line.CurrentText));
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0];
        for (var i = 0; i < 2; i++)
        {
            var line = Assert.Single(saved.TextObjects, t => t.CurrentText == rows[i]);
            Assert.Equal(group.Lines[i].Font?.BaseFont, line.Font?.BaseFont);
            Assert.Equal(group.Lines[i].FontSize, line.FontSize, 3);
            Assert.Equal(group.Lines[i].TransformMatrix, line.TransformMatrix);
        }
    });
}

