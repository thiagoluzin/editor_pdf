using System.IO;
using PDFStudio.Analysis;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData("-500 -500 1000 1000 re W n", false)]
    [InlineData("-500 -500 1000 1000 re 200 100 2 2 re W* n", true)]
    [InlineData("10 10 120 100 re W n -500 -500 1000 1000 re W n", true)]
    [InlineData("q 10 10 120 100 re W n Q -500 -500 1000 1000 re W n", false)]
    [InlineData("-500 -500 m 500 -500 l 40 500 l h W n", true)]
    [InlineData("1 .5 .5 1 0 0 cm -100 -100 320 300 re W n 1.33333333 -.66666667 -.66666667 1.33333333 0 0 cm", true)]
    public Task TextGrowthRespectsActiveClipPathsEvenWhenTheirOuterBoundsCoverThePage(string clip, bool restricted) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        string stream = $"{clip} BT /F1 16 Tf 30 70 Td (Total) Tj ET";
        File.WriteAllBytes(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 160] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Times-BoldItalic >>")),
            (5,B($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream"))]));
        await f.Open();
        var page = f.Vm.Viewer!.GetPageModel(0)!;
        var text = Assert.Single(page.TextObjects);
        Assert.Equal(restricted, text.HasExplicitClip);
        var result = new PDFStudio.Core.Editing.TextEngine().Edit(text, "Taxas adicionais",
            PDFStudio.Core.Editing.EditPlanBuilder.Obstacles(page));
        Assert.Equal(!restricted, result.CanApply);
    });

    [Fact]
    public Task ReflowInsideRepeatedFormKeepsDeclaredLeadingAndOtherInvocation() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/reflow-scaled-form.pdf"), f.Source, true);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var text = page.TextObjects.First();
        var engine = new PDFStudio.Core.Editing.TextEngine();
        var space = PDFStudio.Core.Editing.EditPlanBuilder.Obstacles(page);
        const string replacement = "UM DIA TRES";
        var plan = engine.Edit(text, replacement, space);
        Assert.True(plan.CanApply, plan.Warning);
        var reflow = Assert.IsType<PDFStudio.Core.Editing.ReflowPlan>(plan.Reflow);
        Assert.Equal(2, reflow.Lines.Count);
        Assert.Equal(13d, reflow.LineStepTextUnits, 6);
        var clipped = page.TextObjects.Last();
        Assert.True(clipped.HasExplicitClip);
        Assert.False(engine.Edit(clipped, replacement, space).CanApply);
        Assert.False(engine.Edit(text, string.Join(" ", Enumerable.Repeat("EXEMPLO", 10)), space).CanApply);
        var explicitBreak = engine.Edit(text, "UM\r\n\r\nDIA", space);
        Assert.True(explicitBreak.CanApply, explicitBreak.Warning);
        Assert.Equal(new[] { "UM", "", "DIA" }, explicitBreak.Reflow!.Lines.Select(l => l.Text));
        var quad = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
        viewer.BeginInlineEdit(0, quad.Average(p => p.X), quad.Average(p => p.Y));
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        draft.Text = replacement;
        draft.AllowLayoutChange = true;
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        Assert.Equal(new[] { "UM DIA", "TRES", "EXEMPLO" }, saved.Select(t => t.OriginalText));
        Assert.Equal(19.5d, saved[0].TransformMatrix.F - saved[1].TransformMatrix.F, 4);
        Assert.Equal(text.TransformMatrix, saved[0].TransformMatrix);
        Assert.Equal(clipped.Quad, saved[2].Quad);
    });

    [Fact]
    public Task GrowTextIntoBlankSpaceWithOriginalFontAndKeepNextColumnFixed() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/font-state-spacing.pdf"), f.Source, true);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var text = page.TextObjects.Single(t => t.OriginalText == "NOME");
        Assert.Equal("Helvetica", text.Font?.BaseFont);
        Assert.Equal(12d, text.RawFontSize);
        Assert.Equal(100d, text.HorizScale);
        Assert.Equal(0d, text.LetterSpacing);
        Assert.Equal(0d, text.WordSpacing);
        Assert.Equal(0d, text.Rise);
        var adjacent = page.TextObjects.Single(t => t.OriginalText == "FIXO");
        var space = PDFStudio.Core.Editing.EditPlanBuilder.Obstacles(page);
        var engine = new PDFStudio.Core.Editing.TextEngine();
        var limit = engine.Edit(text, "NOME COM UM SOBRENOME MUITO MAIS LONGO", space);
        Assert.False(limit.CanApply && limit.Level == PDFStudio.Core.Editing.TextEditLevel.Native);
        var quad = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
        viewer.BeginInlineEdit(0, quad.Average(p => p.X), quad.Average(p => p.Y));
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        draft.Text = "NOME NOVO";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var reopened = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        var edited = reopened.Single(t => t.OriginalText == "NOME NOVO");
        Assert.Equal(text.Font?.BaseFont, edited.Font?.BaseFont);
        Assert.Equal(text.RawFontSize, edited.RawFontSize);
        Assert.Equal(text.TransformMatrix, edited.TransformMatrix);
        Assert.Equal(adjacent.Quad, reopened.Single(t => t.OriginalText == "FIXO").Quad);
        Assert.True(edited.BoundingBox.Right < adjacent.BoundingBox.Left);
    });

    [Fact]
    public Task EditingAndMovingTaggedHeadingRetainsItsOriginalStructureReference() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var fixtures = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures");
        var analyzer = new PdfAnalyzer();
        var shared = analyzer.Analyze(Path.Combine(fixtures, "tagged-title-shared.pdf"));
        Assert.All(shared.Pages[0].TextObjects, t => Assert.False(t.IsNativelyEditable));
        var source = Path.Combine(fixtures, "tagged-title-form.pdf");
        var model = analyzer.Analyze(source);
        var title = Assert.Single(model.Pages[0].TextObjects);
        Assert.True(title.CanMove);
        title.CurrentText = "NOVO";
        title.MoveOffset = new(20, -50);
        var plans = PDFStudio.Core.Editing.EditPlanBuilder.CollectDirtyPlans(model.Pages, new PDFStudio.Core.Editing.TextEngine());
        new PDFStudio.Core.Editing.IncrementalPatchWriter().Apply(source, f.Other, plans);
        var saved = Assert.Single(analyzer.Analyze(f.Other).Pages[0].TextObjects);
        var form = Assert.Single(saved.FormPath);
        Assert.Equal(6, form.ObjectNumber); // The heading's MCR points to this stream.
        Assert.True(form.HasStructureParent && form.IsOnlyInvocation);
        Assert.Equal("NOVO", saved.OriginalText);
        using var tags = new PDFStudio.Core.Compliance.TaggedPdfSession(f.Other);
        Assert.Contains(await tags.ReadAsync(default), t => t.Type == "H1");
        using var document = PdfDocument.Open(f.Other);
        var first = document.GetPage(1).Letters[0];
        Assert.Equal(42d, first.StartBaseLine.X, 4);
        Assert.Equal(55d, first.StartBaseLine.Y, 4);
        using var reader = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Other);
        using var bitmap = reader.RenderPage(0, 1);
        Assert.Contains(Enumerable.Range(42, 37), x => Enumerable.Range(132, 15).Any(y =>
            bitmap.GetPixel(x, y).Red < 100));
    });

    [Fact]
    public Task MoveTextPastMixedFormClipKeepsColoredBackgroundAndFollowingText() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var fixtures = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures");
        File.Copy(Path.Combine(fixtures, "mixed-form-move.pdf"), f.Source, true);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var selected = page.TextObjects.Last(t => t.OriginalText == "AB");
        Assert.True(selected.NextShowUsesAdvance);
        var quad = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), selected.Quad);
        viewer.SelectObjectAt(0, quad.Average(p => p.X), quad.Average(p => p.Y));
        viewer.PreviewTextMove(23 * viewer.Zoom, 50 * viewer.Zoom);
        viewer.FinishTextMove(true);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        Assert.Equal(2, saved.Count(t => t.OriginalText == "FIM"));
        Assert.Equal(2, saved.Count(t => t.OriginalText == "AB"));
        using var expected = new PDFStudio.Rendering.PdfiumDocumentService().Open(Path.Combine(fixtures, "mixed-form-move-expected.pdf"));
        using var actual = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        using var expectedPage = expected.RenderPage(0, 2);
        using var actualPage = actual.RenderPage(0, 2);
        Assert.True(actualPage.GetPixelSpan().SequenceEqual(expectedPage.GetPixelSpan()));
    });

    [Fact]
    public Task EditAndDragOneNestedFormWithoutChangingItsOtherDrawings() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/repeated-nested-forms.pdf"), f.Source, true);
        var original = new PdfAnalyzer().Analyze(f.Source);
        var originalBytes = File.ReadAllBytes(f.Source);
        using var beforePdf = PdfDocument.Open(originalBytes);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var repeated = page.TextObjects.Where(x => x.OriginalText == "ORIGINAL").ToArray();
        Assert.Equal(4, repeated.Length);
        var target = repeated[1];
        Assert.Equal(2, target.FormPath.Count);
        Assert.True(target.CanMove);
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), target.Quad);
        viewer.SelectObjectAt(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        Assert.Same(target, viewer.SelectedObject);
        viewer.EditSelectedTextCommand.Execute(null);
        Assert.True(viewer.TextDraft is not null, viewer.EditMessage);
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        draft.Text = "EDITADO";
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        viewer.PreviewTextMove(20 * viewer.Zoom, 60 * viewer.Zoom);
        viewer.FinishTextMove(true);
        var moved = target.MoveOffset;
        Assert.NotEqual(default, moved);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.True(File.ReadAllBytes(f.Source).AsSpan().StartsWith(originalBytes));
        var saved = new PdfAnalyzer().Analyze(f.Source);
        for (int i = 0; i < 2; i++)
        {
            var before = original.Pages[i].TextObjects;
            var after = saved.Pages[i].TextObjects;
            Assert.Equal(5, after.Count);
            for (var run = 0; run < before.Count; run++)
            {
                var selected = i == 0 && run == 1;
                Assert.Equal(selected ? "EDITADO" : before[run].OriginalText, after[run].OriginalText);
                Assert.Equal(before[run].Font?.BaseFont, after[run].Font?.BaseFont);
                if (!selected) Assert.Equal(before[run].Quad, after[run].Quad);
            }
        }
        var expectedFile = Path.Combine(root.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/repeated-nested-forms-expected.pdf");
        using var reference = new PDFStudio.Rendering.PdfiumDocumentService().Open(expectedFile);
        using var rendered = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        for (int i = 0; i < 2; i++)
        {
            using var expectedPage = reference.RenderPage(i, 2);
            using var actualPage = rendered.RenderPage(i, 2);
            Assert.True(actualPage.GetPixelSpan().SequenceEqual(expectedPage.GetPixelSpan()), $"A imagem da página {i + 1} mudou.");
        }
        using var pdf = PdfDocument.Open(f.Source);
        var beforeLetter = beforePdf.GetPage(1).Letters[8];
        var afterLetter = pdf.GetPage(1).Letters[8];
        Assert.Equal(beforeLetter.StartBaseLine.X + moved.X, afterLetter.StartBaseLine.X, 3);
        Assert.Equal(beforeLetter.StartBaseLine.Y + moved.Y, afterLetter.StartBaseLine.Y, 3);
        Assert.Single(pdf.GetPage(1).Letters, l => l.Value == "T");
        Assert.DoesNotContain(pdf.GetPage(2).Letters, l => l.Value == "T");
    });
}
