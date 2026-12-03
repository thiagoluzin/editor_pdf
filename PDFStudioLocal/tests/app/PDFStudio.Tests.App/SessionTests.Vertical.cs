using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Analysis;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "'")]
    [InlineData(true, "'")]
    [InlineData(false, "\"")]
    [InlineData(true, "\"")]
    public Task VerticalColumnCanBeMovedWithoutMovingFollowingText(bool edit, string? lineOperator) => Sta(async () =>
    {
        using var f = new Fixture();
        if (lineOperator == null) CopyVerticalFixture(f.Source);
        else
        {
            CopyVerticalFixture(f.Other);
            var operand = lineOperator == "\"" ? "3 1.5 <000100020003>" : "<000100020003>";
            var stream = Encoding.ASCII.GetBytes($"BT /F 24 Tf 1 0 0 1 90 260 Tm 18 TL {operand} {lineOperator} <0003> Tj ET");
            var patch = new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 },
                new JsonObject { ["obj:8 0 R"] = new JsonObject { ["stream"] = new JsonObject
                    { ["dict"] = new JsonObject(), ["data"] = Convert.ToBase64String(stream) } } }) };
            var json = Path.Combine(f.Folder, "vertical.json");
            File.WriteAllText(json, patch.ToJsonString());
            await ReadQpdfAsync(f.Other, "--update-from-json=" + json, f.Source);
        }
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SetZoom(1.5);
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var target = Assert.Single(page.TextObjects, t => t.OriginalText == "ABC");
        Assert.Equal(lineOperator ?? "TJ", target.ShowOperator);
        var neighbor = Assert.Single(page.TextObjects, t => t.OriginalText == "C");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), target.Quad);
        viewer.SelectObjectAt(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        var original = target.BoundingBox;
        if (edit)
        {
            viewer.EditSelectedTextCommand.Execute(null);
            Assert.IsType<InlineTextEdit>(viewer.TextDraft).Text = "BC";
            Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        }
        viewer.PreviewTextMove(18, 27);
        viewer.FinishTextMove(true);
        Assert.Equal(12, target.MoveOffset.X);
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(default, target.MoveOffset);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0];
        var moved = Assert.Single(saved.TextObjects, t => t.OriginalText == (edit ? "BC" : "ABC"));
        var next = Assert.Single(saved.TextObjects, t => t.OriginalText == "C");
        Assert.Equal(target.Font?.BaseFont, moved.Font?.BaseFont);
        Assert.Equal(original.Left + 12, moved.BoundingBox.Left, 2);
        // Shortening the column changes its bottom edge. The start stays at the moved top.
        Assert.Equal(original.Top - 18, moved.BoundingBox.Top, 2);
        Assert.Equal(neighbor.BoundingBox, next.BoundingBox);
        Assert.Equal(neighbor.LetterSpacing,next.LetterSpacing);
        Assert.Equal(neighbor.WordSpacing,next.WordSpacing);
    });

    [Fact]
    public Task VerticalCidEditKeepsFontKerningAndFollowingGlyphAfterSave() => Sta(async () =>
    {
        using var f = new Fixture();
        CopyVerticalFixture(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var first = Assert.Single(page.TextObjects, t => t.OriginalText == "ABC");
        var following = Assert.Single(page.TextObjects, t => t.OriginalText == "C");
        Assert.Equal(WritingMode.Vertical, first.WritingMode);
        var points = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), first.Quad);
        viewer.SelectObjectAt(0, points.Average(p => p.X), points.Average(p => p.Y));
        Assert.Same(first, viewer.SelectedObject);
        viewer.EditSelectedTextCommand.Execute(null);
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        draft.Text = "Q";
        Assert.False(viewer.CommitInlineEdit());
        draft.Text = "CCCC";
        Assert.False(viewer.CommitInlineEdit());
        draft.Text = "BC";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal("ABC", first.CurrentText);
        f.Vm.RedoCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0];
        var edited = Assert.Single(saved.TextObjects, t => t.OriginalText == "BC");
        Assert.Equal(first.Font?.BaseFont, edited.Font?.BaseFont);
        Assert.Equal(first.FontSize, edited.FontSize);
        Assert.Equal(first.TransformMatrix, edited.TransformMatrix);
        Assert.Equal(new byte[] { 0, 2, 0, 3 }, edited.SourceOperandBytes);
        Assert.Contains(edited.SpacingAdjustments, a => a.Offset == 2 && a.Amount == 80);
        Assert.Contains(edited.SpacingAdjustments, a => a.Offset == 4 && a.Amount == 900);
        var last = Assert.Single(saved.TextObjects, t => t.OriginalText == "C");
        Assert.Equal(following.BoundingBox.Bottom, last.BoundingBox.Bottom, 3);
        Assert.Equal(following.BoundingBox.Left, last.BoundingBox.Left, 3);
    });

    [Theory]
    [InlineData(.75)]
    [InlineData(1.2)]
    public Task VerticalStyleRestoresOriginalFontSizeColorAndCursorForNextGlyph(double scale) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyVerticalFixture(f.Source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var target = page.TextObjects.Single(t => t.OriginalText == "ABC");
        var neighbor = page.TextObjects.Single(t => t.OriginalText == "C");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), target.Quad);
        viewer.SelectObjectAt(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        viewer.EditSelectedTextCommand.Execute(null);
        Assert.IsType<InlineTextEdit>(viewer.TextDraft).Text = "BC";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        var color = new ModelColor(255, 24, 80, 168);
        viewer.TextStyle.SelectedColor = color;
        viewer.TextStyle.SizePt = target.FontSize * scale;
        Assert.True(viewer.TextStyle.ApplyCommand.CanExecute(null), viewer.TextStyle.Message);
        viewer.TextStyle.ApplyCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var reopened = new PdfAnalyzer().Analyze(f.Source).Pages[0];
        var styled = reopened.TextObjects.Single(t => t.OriginalText == "BC");
        var following = reopened.TextObjects.Single(t => t.OriginalText == "C");
        Assert.Equal(color, styled.FillColor);
        Assert.Equal(target.Font?.BaseFont, styled.Font?.BaseFont);
        Assert.Equal(target.FontSize * scale, styled.FontSize, 3);
        Assert.Equal(neighbor.FontSize, following.FontSize, 3);
        Assert.Equal(neighbor.FillColor, following.FillColor);
        Assert.Equal(neighbor.BoundingBox.Bottom, following.BoundingBox.Bottom, 3);
        Assert.Equal(neighbor.BoundingBox.Left, following.BoundingBox.Left, 3);
    });

    private static void CopyVerticalFixture(string destination)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PDFStudioLocal.slnx"))) dir = dir.Parent;
        File.Copy(Path.Combine(dir!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/vertical-cid.pdf"), destination, true);
    }
}
