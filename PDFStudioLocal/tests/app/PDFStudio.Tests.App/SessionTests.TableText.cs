using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.UI.Viewing;
using System.Text;
using System.Text.Json.Nodes;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task EditingACidTableCellPreservesCharacterSpacingAndTheFollowingTextOperator() => Sta(async () =>
    {
        await using var f = new Fixture();
        CopyVerticalFixture(f.Other);
        var json = JsonNode.Parse(await ReadQpdfAsync("--json-output","--json-object=4,0",f.Other))!["qpdf"]!;
        var objects = json[1]!.AsObject();
        objects["obj:4 0 R"]!["value"]!["/Encoding"] = "/Identity-H";
        var stream = Encoding.ASCII.GetBytes("BT /F 24 Tf 1 0 0 1 20 260 Tm 1.25 Tc [<00010002> -800 <0003>] TJ <0002> Tj ET");
        objects["obj:8 0 R"] = new JsonObject { ["stream"] = new JsonObject
            { ["dict"] = new JsonObject(), ["data"] = Convert.ToBase64String(stream) } };
        string patch = Path.Combine(f.Folder,"cid-table.json");
        Assert.Contains("+",Convert.ToBase64String(stream));
        QpdfTool.WriteObjectPatch(patch, objects);
        await ReadQpdfAsync(f.Other,"--update-from-json=" + patch,f.Source);
        using var before = PdfDocument.Open(File.ReadAllBytes(f.Source));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var row = page.TextObjects.Single(t => t.OriginalText == "ABC");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page,viewer.Zoom),row.Quad);
        viewer.BeginInlineEdit(0,corners.Average(p => p.X),corners.Average(p => p.Y));
        Assert.IsType<InlineTextEdit>(viewer.TextDraft).Text = "BC";
        Assert.True(viewer.CommitInlineEdit(),viewer.EditMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
        using var after = PdfDocument.Open(File.ReadAllBytes(f.Source));
        var original = before.GetPage(1).Letters;
        var saved = after.GetPage(1).Letters;
        Assert.Equal("BCB",string.Concat(saved.Select(l => l.Value)));
        Assert.Equal(original[0].StartBaseLine,saved[0].StartBaseLine);
        for (int i = 1; i < saved.Count; i++)
        {
            Assert.Equal(original[i + 1].StartBaseLine.X,saved[i].StartBaseLine.X,4);
            Assert.Equal(original[i + 1].StartBaseLine.Y,saved[i].StartBaseLine.Y,4);
            Assert.Equal(original[i + 1].FontName,saved[i].FontName);
        }
    });

    [Theory]
    [InlineData("001", "7")]
    [InlineData("001", "(1)")]
    [InlineData("001", "001i")]
    [InlineData("Parafuso sextavado M8", "Porca M8")]
    public Task EditingOneTableCellKeepsThePrintedPositionsOfTheOtherColumns(string oldCell, string newCell) => Sta(async () =>
    {
        await using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/corpus/pdf/hard-06-tabela-tj-kerning.pdf"), f.Source, true);
        var original = File.ReadAllBytes(f.Source);
        using var before = PdfDocument.Open(original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var row = page.TextObjects.Single(t => t.OriginalText.StartsWith("001"));
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page,viewer.Zoom),row.Quad);
        viewer.BeginInlineEdit(0,corners.Average(p => p.X),corners.Average(p => p.Y));
        var editor = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        var typed = editor.Text.Replace(oldCell,newCell,StringComparison.Ordinal);
        Assert.NotEqual(editor.Text,typed);
        if (newCell == "7")
        {
            editor.Text = editor.Text.Replace("001","12345",StringComparison.Ordinal);
            Assert.False(viewer.CommitInlineEdit());
            Assert.Contains("coluna seguinte",viewer.EditMessage);
            Assert.Equal(row.OriginalText,row.CurrentText);
            Assert.Same(editor,viewer.TextDraft);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
        }
        editor.Text = typed;
        Assert.True(viewer.CommitInlineEdit(),viewer.EditMessage);
        f.Vm.UndoCommand.Execute(null);
        Assert.Equal(row.OriginalText,row.CurrentText);
        f.Vm.RedoCommand.Execute(null);
        Assert.Equal(original,File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
        using var after = PdfDocument.Open(File.ReadAllBytes(f.Source));
        var left = before.GetPage(1).Letters;
        var right = after.GetPage(1).Letters;
        var originalText = string.Concat(left.Select(l => l.Value));
        var first = originalText.IndexOf(oldCell,StringComparison.Ordinal);
        Assert.True(first >= 0);
        Assert.Equal(originalText.Remove(first,oldCell.Length).Insert(first,newCell),string.Concat(right.Select(l => l.Value)));
        for (int i = 0; i < left.Count; ++i)
        {
            if (i > first && i < first + oldCell.Length) continue;
            int j = i < first + oldCell.Length ? i : i + newCell.Length - oldCell.Length;
            Assert.Equal(left[i].FontName,right[j].FontName);
            Assert.Equal(left[i].PointSize,right[j].PointSize,4);
            Assert.Equal(left[i].StartBaseLine.X,right[j].StartBaseLine.X,3);
            Assert.Equal(left[i].StartBaseLine.Y,right[j].StartBaseLine.Y,3);
        }
        if (newCell == "7")
        {
            await f.WaitForAnalysis();
            viewer = f.Vm.Viewer!;
            viewer.IsEditMode = true;
            var reopenedPage = viewer.GetPageModel(0)!;
            var shortened = reopenedPage.TextObjects.Single(t => t.OriginalText == typed);
            corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(reopenedPage,viewer.Zoom),shortened.Quad);
            viewer.BeginInlineEdit(0,corners.Average(p => p.X),corners.Average(p => p.Y));
            var revised = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
            revised.Text = "12345" + typed[1..];
            Assert.False(viewer.CommitInlineEdit());
            revised.AllowLayoutChange = true;
            Assert.True(viewer.CommitInlineEdit(),viewer.EditMessage);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
            using var expanded = PdfDocument.Open(f.Source);
            var printed = expanded.GetPage(1).Letters;
            Assert.Equal(originalText.Replace("001","12345",StringComparison.Ordinal),string.Concat(printed.Select(l => l.Value)));
            Assert.True(printed[first + 5].StartBaseLine.X > left[first + 3].StartBaseLine.X);
            Assert.True(printed[first + 5].StartBaseLine.X > printed[first + 4].EndBaseLine.X);
            Assert.Equal(left[^1].StartBaseLine,printed[^1].StartBaseLine);
        }
    });
}
