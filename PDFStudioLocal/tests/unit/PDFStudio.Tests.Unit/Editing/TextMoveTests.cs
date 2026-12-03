using System.IO;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Editing;

public sealed class TextMoveTests
{
    [Fact]
    public void EditingTableDigitsRetainsThePositionsOfAllFourColumns()
    {
        var input = AnalysisTestSupport.CorpusPath("hard-06-tabela-tj-kerning.pdf");
        var model = new PdfAnalyzer().Analyze(input);
        var target = model.Pages[0].TextObjects.Single(t => t.CurrentText.StartsWith("001"));
        target.CurrentText = target.CurrentText.Replace("001", "004");
        var plan = Assert.Single(EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine()));
        Assert.Equal(3, plan.EncodedSpacing.Count);
        var output = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try
        {
            new DocumentSaveTransaction().Save(input, output, [plan], null, []);
            using var original = PdfDocument.Open(input);
            using var saved = PdfDocument.Open(output);
            var after = saved.GetPage(1);
            Assert.Contains("004", after.Text);
            var before = original.GetPage(1).Letters;
            Assert.Equal(before.Count, after.Letters.Count);
            for (var i = 0; i < before.Count; i++)
            {
                Assert.Equal(before[i].FontName, after.Letters[i].FontName);
                Assert.Equal(before[i].StartBaseLine, after.Letters[i].StartBaseLine);
            }
        }
        finally { File.Delete(output); }
    }

    [Theory]
    [InlineData("sample-01-texto-1pagina.pdf", "Tj")]
    [InlineData("sample-03-rotacionado-90.pdf", "Tj")]
    [InlineData("hard-06-tabela-tj-kerning.pdf", "TJ")]
    [InlineData("hard-16-texto-diagonal.pdf", "Tj")]
    [InlineData("real-02-word.pdf", "TJ")]
    public void DragPreservesGlyphsFontSizeAndFollowingText(string file, string op)
    {
        var input = AnalysisTestSupport.CorpusPath(file);
        var model = new PdfAnalyzer().Analyze(input);
        var target = model.Pages[0].TextObjects.First(t => t.CanMove && t.ShowOperator == op);
        var delta = new ModelPoint(12, -15);
        var command = new MoveTextCommand(target, delta);
        var bounds = target.BoundingBox;
        command.Execute();
        command.Undo();
        Assert.Equal(bounds, target.BoundingBox);
        command.Execute();
        var output = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try
        {
            var plan = Assert.Single(EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine()));
            Assert.True(plan.Move!.UseOriginalOperator);
            new DocumentSaveTransaction().Save(input, output, [plan], null, []);
            using var original = PdfDocument.Open(input);
            using var saved = PdfDocument.Open(output);
            var reopened = new PdfAnalyzer().Analyze(output).Pages[0].TextObjects;
            Assert.Contains(reopened, t => t.CanMove && t.OriginalText == target.OriginalText &&
                Math.Abs(t.BoundingBox.Left - target.BoundingBox.Left) < .01 &&
                Math.Abs(t.BoundingBox.Bottom - target.BoundingBox.Bottom) < .01);
            var before = original.GetPage(1).Letters;
            var after = saved.GetPage(1).Letters;
            Assert.Equal(before.Count, after.Count);
            var ordinal = int.Parse(target.Id.Split("/t")[1]);
            Assert.Contains(before, l => l.TextSequence == ordinal);
            for (var i = 0; i < before.Count; i++)
            {
                var a = before[i];
                var b = after[i];
                Assert.Equal(a.Value, b.Value);
                Assert.Equal(a.FontName, b.FontName);
                Assert.Equal(a.PointSize, b.PointSize, 5);
                Assert.Equal(a.StartBaseLine.X + (a.TextSequence == ordinal ? delta.X : 0), b.StartBaseLine.X, 3);
                Assert.Equal(a.StartBaseLine.Y + (a.TextSequence == ordinal ? delta.Y : 0), b.StartBaseLine.Y, 3);
            }
        }
        finally { File.Delete(output); }
    }
}
