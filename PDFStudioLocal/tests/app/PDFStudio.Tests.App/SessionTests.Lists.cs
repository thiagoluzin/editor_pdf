using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static void FormatList(TextDraftPanel panel, string item) =>
        ((MenuItem)panel.FindName(item)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task FittingMultilineTextRequiresConsentAndRestoresTheFontForTheNextWord(bool drag) => Sta(async () =>
    {
        using var f = new Fixture();
        const string content = "BT /F1 16 Tf 75 Tz 1 0 0 1 35 150 Tm (HHH) Tj 105 0 Td (VIZINHO) Tj ET";
        byte[] Bytes(string data) => System.Text.Encoding.ASCII.GetBytes(data);
        await System.IO.File.WriteAllBytesAsync(f.Source, PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, Bytes("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, Bytes("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, Bytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 250 200] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")),
            (4, Bytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")),
            (5, Bytes($"<< /Length {content.Length} >>\nstream\n{content}\nendstream"))]));
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var target = page.TextObjects.Single(t => t.CurrentText == "HHH");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), target.Quad);
        viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        draft.Text = "WWX\nWWX";
        Assert.False(viewer.CommitInlineEdit());
        draft.AllowLayoutChange = true;
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        if (drag)
        {
            viewer.SelectObjectAt(0, corners.Average(p => p.X), corners.Average(p => p.Y));
            viewer.PreviewTextMove(22 * viewer.Zoom, -9 * viewer.Zoom);
            viewer.FinishTextMove(true);
            Assert.Equal(22, target.MoveOffset.X, 2);
        }
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var words = pdf.GetPage(1).GetWords().ToList();
        var changed = words.Where(w => w.Text == "WWX").OrderByDescending(w => w.BoundingBox.Bottom).ToArray();
        Assert.Equal(2, changed.Length);
        Assert.All(changed, w => Assert.InRange(w.Letters[0].PointSize, 12.7, 15.9));
        Assert.All(changed, word => Assert.Equal(drag ? 57 : 35, word.Letters[0].StartBaseLine.X, 2));
        Assert.Equal(drag ? 159 : 150, changed[0].Letters[0].StartBaseLine.Y, 2);
        var untouched = Assert.Single(words, w => w.Text == "VIZINHO").Letters[0];
        Assert.Equal(changed[0].FontName, untouched.FontName);
        Assert.Equal(16, untouched.PointSize, 2);
        Assert.Equal(140, untouched.StartBaseLine.X, 2);
        Assert.Equal(150, untouched.StartBaseLine.Y, 2);
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task EnterAddsANewLineToAMixedFontParagraphWithoutClosingTheEditor(int turn) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "mixed-paragraph.pdf");
        if (turn != 0)
        {
            var pages = new PDFStudio.Core.Editing.PageSequence(1);
            pages.ApplyRotate([pages.Visible[0].Id], turn);
            new PDFStudio.Core.Editing.IncrementalPatchWriter().Apply(f.Source, f.Source, [], pages);
        }
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var text = page.TextObjects.Single(t => t.OriginalText == "GAMA");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
        viewer.SelectObjectAt(0, corners.Average(p => p.X), corners.Average(p => p.Y));
        viewer.EditParagraphCommand.Execute(null);
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        var panel = new TextDraftPanel(viewer, draft);
        var editor = (RichTextBox)panel.FindName("StyledEditor");
        var host = new Window { Content = panel, Left = -20000, ShowInTaskbar = false };
        host.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            host.Activate();
            Assert.True(editor.Focus());
            var lastParagraph = (System.Windows.Documents.Paragraph)editor.Document.Blocks.LastBlock;
            var lastSpan = (TextDraftPanel.SourceSpan)lastParagraph.Inlines.LastInline;
            editor.CaretPosition = lastSpan.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward);
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor)!,
                Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            editor.RaiseEvent(key);
            Assert.True(key.Handled);
            Assert.Same(draft, viewer.TextDraft);
            editor.Selection.Text = "SUL";
            Assert.EndsWith("\nSUL", draft.StyledValues![^1]);
            draft.AllowLayoutChange = true;
            Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            var letters = pdf.GetPage(1).Letters;
            var textOrder = string.Concat(letters.Select(l => l.Value));
            Assert.Contains("GAMASUL", textOrder);
            var added = letters[textOrder.IndexOf("SUL", StringComparison.Ordinal)];
            var bold = letters[textOrder.IndexOf("GAMA", StringComparison.Ordinal)];
            Assert.Equal(bold.FontName, added.FontName);
            var first = bold.StartBaseLine;
            var second = added.StartBaseLine;
            var above = page.DisplayToPage.Transform(first.X, first.Y);
            var below = page.DisplayToPage.Transform(second.X, second.Y);
            Assert.Equal(above.X, below.X, 2);
            Assert.True(below.Y < above.Y - 2);
            Assert.Contains("Fora", textOrder);
        }
        finally { host.Close(); }
    });

    [Theory]
    [InlineData(0)] [InlineData(90)] [InlineData(180)] [InlineData(270)]
    public Task MultilineEditsRespectTheCropAndNeighbourAfterRotation(int rotation) => Sta(async () =>
    {
        using var f = new Fixture();
        const string content = "BT /F1 16 Tf 1 0 0 1 70 160 Tm (TETO) Tj 1 0 0 1 70 141 Tm (PISO) Tj " +
            "1 0 0 1 130 40 Tm (BASE) Tj ET";
        byte[] Bytes(string data) => System.Text.Encoding.ASCII.GetBytes(data);
        var source = PDFStudio.Tests.Unit.Support.SyntheticPdf.Write([
            (1, Bytes("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, Bytes("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, Bytes($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 320 260] /CropBox [20 30 270 220] /Rotate {rotation} /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>")),
            (4, Bytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")),
            (5, Bytes($"<< /Length {content.Length} >>\nstream\n{content}\nendstream"))]);
        await System.IO.File.WriteAllBytesAsync(f.Source, source);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        foreach (var (word, reason) in new[] { ("TETO", "vizinho"), ("BASE", "borda") })
        {
            var target = page.TextObjects.Single(t => t.CurrentText == word);
            var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), target.Quad);
            viewer.BeginInlineEdit(0, corners.Average(p => p.X), corners.Average(p => p.Y));
            var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
            draft.Text = word + "\nSOL";
            draft.AllowLayoutChange = true;
            Assert.False(viewer.CommitInlineEdit());
            Assert.Contains(reason, viewer.EditMessage, StringComparison.OrdinalIgnoreCase);
            viewer.CancelInlineEdit();
        }
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(source, await System.IO.File.ReadAllBytesAsync(f.Source));
    });

    [Fact]
    public Task NumberedAndBulletedListsContinueAndSaveFromTheInsertionEditor() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsInsertMode = true;
        Assert.True(viewer.BeginInsertDrag(0, 25 * viewer.Zoom, 40 * viewer.Zoom));
        Assert.True(viewer.EndInsertDrag(0, 270 * viewer.Zoom, 130 * viewer.Zoom));
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        var panel = new TextDraftPanel(viewer, draft);
        var box = (TextBox)panel.FindName("DraftEditor");
        var host = new Window { Content = panel, Left = -20000, ShowInTaskbar = false };
        host.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            host.Activate();
            Assert.True(box.Focus());
            box.SelectedText = "Primeiro\r\nSegundo";
            box.SelectAll();
            FormatList(panel, "NumberList");
            Assert.Equal("1. Primeiro\n2. Segundo", draft.Text.ReplaceLineEndings("\n"));
            box.Select(box.Text.Length, 0);
            void Enter()
            {
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!,
                    Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                box.RaiseEvent(key);
                Assert.True(key.Handled);
            }
            Enter();
            Assert.EndsWith("3. ", box.Text);
            Enter();
            Assert.EndsWith("\n", box.Text);
            box.SelectedText = "Terceiro";
            box.SelectAll();
            FormatList(panel, "BulletList");
            Assert.Equal("• Primeiro\n• Segundo\n• Terceiro", draft.Text.ReplaceLineEndings("\n"));
            box.Select(0, box.Text.IndexOf('\r'));
            FormatList(panel, "RemoveList");
            Assert.StartsWith("Primeiro\r\n• Segundo", box.Text);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
            var text = pdf.GetPage(1).Text;
            Assert.Contains("Primeiro", text);
            Assert.Contains("• Segundo", text);
            Assert.Contains("• Terceiro", text);
        }
        finally { host.Close(); }
    });

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public Task ParagraphListPrefixesKeepTheOriginalFontsAndNeighbouringColumn(int turn) => Sta(async () =>
    {
        using var f = new Fixture();
        CopyFormFixture(f, "mixed-paragraph.pdf");
        if (turn != 0)
        {
            var pages = new PDFStudio.Core.Editing.PageSequence(1);
            pages.ApplyRotate([pages.Visible[0].Id], turn);
            new PDFStudio.Core.Editing.IncrementalPatchWriter().Apply(f.Source, f.Source, [], pages);
        }
        using var original = UglyToad.PdfPig.PdfDocument.Open(System.IO.File.ReadAllBytes(f.Source));
        var expected = original.GetPage(1).Letters.Where(l => l.Value != " ").ToArray();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        var page = viewer.ObjectProvider!.GetPageModel(0)!;
        var text = page.TextObjects.Single(t => t.OriginalText == "GAMA");
        var corners = TextObjectHitTester.DeviceCorners(TextObjectHitTester.DisplayGeometry(page, viewer.Zoom), text.Quad);
        viewer.SelectObjectAt(0, corners.Average(c => c.X), corners.Average(c => c.Y));
        viewer.EditParagraphCommand.Execute(null);
        var draft = Assert.IsType<InlineTextEdit>(viewer.TextDraft);
        var panel = new TextDraftPanel(viewer, draft);
        var rich = (RichTextBox)panel.FindName("StyledEditor");
        var old = draft.ParagraphLines!.Select(line => line.CurrentText).ToArray();
        rich.SelectAll();
        FormatList(panel, "NumberList");
        Assert.Equal(new[] { "1. " + old[0], old[1], "2. " + old[2], old[3] }, draft.StyledValues);
        rich.SelectAll();
        FormatList(panel, "RemoveList");
        Assert.Equal(old, draft.StyledValues);
        rich.SelectAll();
        FormatList(panel, "BulletList");
        draft.AllowLayoutChange = true;
        Assert.True(viewer.CommitInlineEdit(), viewer.EditMessage);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(f.Source);
        var letters = pdf.GetPage(1).Letters;
        Assert.Equal(2, letters.Count(l => l.Value == "•"));
        Assert.Contains(letters, l => l.Value == "G" && l.FontName!.Contains("Bold", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Fora", pdf.GetPage(1).Text);
        var after = letters.Where(l => l.Value is not ("•" or " ")).ToArray();
        Assert.Equal(expected.Length, after.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Value, after[i].Value);
            Assert.Equal(expected[i].FontName, after[i].FontName);
            Assert.Equal(expected[i].StartBaseLine.X, after[i].StartBaseLine.X, 3);
            Assert.Equal(expected[i].StartBaseLine.Y, after[i].StartBaseLine.Y, 3);
        }
    });
}
