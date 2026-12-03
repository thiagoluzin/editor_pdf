using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.Tests.Unit.Support;
using PDFStudio.UI.Viewing;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task PlacingANewBlockFromTheExpandedEditorKeepsItsLinesAndEmbeddedFont() => Sta(async () =>
    {
        await using var f = new Fixture();
        var pdf = new PdfDocumentBuilder();
        pdf.AddPage(310, 240);
        pdf.AddPage(420, 320);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var store = new TextEditorLayoutStore(f.Folder);
        store.WriteOpenExpanded(true);
        var reader = new PdfViewerControl(store) { DataContext = viewer };
        var window = new Window { Content = reader, Width = 690, Height = 560, Left = -16000, ShowInTaskbar = false };
        try
        {
            window.Show();
            viewer.IsInsertMode = true;
            viewer.SetZoom(1, true);
            Assert.True(viewer.BeginInsertDrag(0, 30, 45));
            Assert.True(viewer.EndInsertDrag(0, 195, 112));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var editor = Assert.Single(window.OwnedWindows.OfType<TextDraftWindow>()).Editor;
            Assert.True(editor.MoveTextButton.IsVisible);
            editor.MoveTextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(viewer.TextDraft);
            Assert.Contains("Digite", viewer.TextDraft.Warning);
            editor.DraftEditor.Text = "Revisão\nMovida";
            editor.MoveTextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(window.OwnedWindows.OfType<TextDraftWindow>());
            Assert.True(reader.TransferHint.IsVisible, viewer.EditMessage);
            Assert.True(viewer.SelectedObject?.IsInserted);
            Assert.False(viewer.IsInsertMode);
            var sourceBox = viewer.SelectedObject!.BoundingBox;
            string reference = Path.Combine(f.Folder, "texto-inserido.pdf");
            await f.Vm.WithCurrentRevisionAsync("Verificar fonte e posição", (path, _) => { File.Copy(path, reference); return Task.CompletedTask; });
            var before = new PdfAnalyzer().Analyze(reference).Pages[0].TextObjects;
            viewer.GoToPage(2);
            await reader.PlaceDraftTextAsync(1, new Point(80 * viewer.Zoom, 105 * viewer.Zoom));
            Assert.True(f.Vm.Viewer != viewer && f.Vm.Viewer?.CurrentPage == 2,
                $"{f.Vm.StatusText} {f.Dialogs.LastMessage} {reader.TransferHint.Visibility} {reader.TransferMessage.Text}");
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var pages = new PdfAnalyzer().Analyze(f.Source).Pages;
            Assert.Empty(pages[0].TextObjects);
            var moved = pages[1].TextObjects;
            Assert.Equal(new[] { "Revisão", "Movida" }, moved.Select(line => line.OriginalText));
            for (int i = 0; i < moved.Count; i++)
            {
                Assert.Equal(before[i].Font?.BaseFont, moved[i].Font?.BaseFont);
                Assert.True(moved[i].Font?.IsEmbedded);
                Assert.Equal(before[i].FontSize, moved[i].FontSize, 3);
                Assert.Equal(before[i].BoundingBox.Left - sourceBox.Left + 80, moved[i].BoundingBox.Left, 2);
                Assert.Equal(sourceBox.Top - before[i].BoundingBox.Top + 105, pages[1].HeightPt - moved[i].BoundingBox.Top, 2);
            }
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.OfType<TextDraftWindow>().ToArray()) dialog.Close();
            window.Close();
        }
    });

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 90)]
    [InlineData(1, 0, true)]
    public Task PlacingTextFromTheTypingPanelMovesAllEditedFontRunsAndUndoesOnlyTheMove(int targetIndex, int rotation, bool edge = false) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        const string ink = "BT /F1 16 Tf 1 0 0 1 48 180 Tm (ALFA ) Tj /F2 16 Tf 0 0 1 rg 1 0 0 1 94 180 Tm (BETA) Tj ET";
        const string pages = "/Type /Page /Parent 2 0 R /MediaBox [0 0 320 240] /Resources << /Font << /F1 4 0 R /F2 5 0 R >> >>";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 7 0 R] >>")),
            (3,B($"<< {pages} /Contents 6 0 R >>")), (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>")),
            (6,B($"<< /Length {ink.Length} >>\nstream\n{ink}\nendstream")), (7,B($"<< {pages} >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.DisplayMode = PdfPageDisplay.Single;
        viewer.ViewRotation = rotation;
        viewer.SetZoom(1.25, true);
        var reader = new PdfViewerControl(new TextEditorLayoutStore(f.Folder)) { DataContext = viewer };
        var host = new Window { Content = reader, Width = 640, Height = 540, Left = -16000, ShowInTaskbar = false };
        try
        {
            host.Show();
            var page = viewer.GetPageModel(0)!;
            var bold = page.TextObjects.Single(t => t.OriginalText == "BETA");
            var plain = page.TextObjects.Single(t => t.OriginalText.Trim() == "ALFA");
            var start = bold.OriginalBaselineStart!.Value;
            var plainStart = plain.OriginalBaselineStart!.Value;
            viewer.SelectObjectAt(0, bold.BoundingBox.CenterX * viewer.Zoom, (page.HeightPt - bold.BoundingBox.CenterY) * viewer.Zoom);
            Assert.Same(bold, viewer.SelectedObject);
            async Task<TextDraftPanel> OpenPanel()
            {
                viewer.EditParagraphCommand.Execute(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                return Assert.IsType<TextDraftPanel>(reader.DraftHost.Child);
            }
            var panel = await OpenPanel();
            var parts = ((RichTextBox)panel.FindName("StyledEditor")).Document.Blocks.OfType<System.Windows.Documents.Paragraph>()
                .SelectMany(p => p.Inlines.OfType<System.Windows.Documents.Span>()).ToArray();
            ((System.Windows.Documents.Run)parts[1].Inlines.FirstInline!).Text = "VIDA";
            Assert.True(panel.MoveTextButton.IsVisible);
            static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(panel.MoveTextButton);
            Assert.Null(viewer.TextDraft);
            Assert.True(reader.TransferHint.IsVisible, viewer.EditMessage);
            var location = new Point((edge ? 319 : 90) * viewer.Zoom, 100 * viewer.Zoom);
            var cancel = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(reader)!, 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            reader.PageList.RaiseEvent(cancel);
            Assert.True(cancel.Handled);
            await reader.PlaceDraftTextAsync(targetIndex, location);
            Assert.Equal("VIDA", bold.CurrentText);
            Assert.Equal(default, bold.MoveOffset);

            panel = await OpenPanel();
            Click(panel.MoveTextButton);
            Assert.True(reader.TransferHint.IsVisible);
            viewer.GoToPage(targetIndex + 1);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            (PdfPageViewModel Page, Point Local)? hit = null;
            while (hit?.Page.PageIndex != targetIndex)
            {
                await Task.Delay(20, timeout.Token);
                host.UpdateLayout();
                var image = Descendants<Image>(reader).FirstOrDefault(i => i.Name == "PageImage" && i.Source != null &&
                    i.DataContext == viewer.Pages[targetIndex] && i.ActualWidth > 0);
                if (image != null) hit = reader.PageAt(image.TranslatePoint(location, reader));
            }
            await reader.PlaceDraftTextAsync(hit.Value.Page.PageIndex, hit.Value.Local);
            Assert.False(reader.TransferHint.IsVisible);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            var undoViewer = f.Vm.Viewer!;
            var undone = Assert.Single(undoViewer.GetPageModel(0)!.TextObjects, t => t.CurrentText == "VIDA");
            Assert.Equal(default, undone.MoveOffset);
            Assert.Equal(start.X, undone.OriginalBaselineStart!.Value.X, 2);
            Assert.Equal(start.Y, undone.OriginalBaselineStart!.Value.Y, 2);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            var saved = new PdfAnalyzer().Analyze(f.Source).Pages;
            var destination = saved[targetIndex];
            Assert.Empty(saved[1 - targetIndex].TextObjects);
            var a = destination.TextObjects.Single(t => t.OriginalText.Trim() == "ALFA");
            var b = destination.TextObjects.Single(t => t.OriginalText == "VIDA");
            Assert.Equal(plain.Font?.BaseFont, a.Font?.BaseFont);
            Assert.Equal(bold.Font?.BaseFont, b.Font?.BaseFont);
            Assert.Equal(bold.FillColor, b.FillColor);
            Assert.Equal(bold.FontSize, b.FontSize);
            Assert.Equal(start.X - plainStart.X, b.OriginalBaselineStart!.Value.X - a.OriginalBaselineStart!.Value.X, 2);
            var box = a.BoundingBox.Union(b.BoundingBox);
            if (edge) { Assert.Equal(destination.WidthPt, box.Right, 2); Assert.Equal(100, destination.HeightPt - box.Top, 2); }
            else if (rotation == 0) { Assert.Equal(90, box.Left, 2); Assert.Equal(100, destination.HeightPt - box.Top, 2); }
            else { Assert.Equal(90, box.Left, 2); Assert.Equal(100, destination.HeightPt - box.Bottom, 2); }
        }
        finally { host.Close(); }
    });

    [Theory]
    [InlineData("Montante", "I", false, 0)]
    [InlineData("Montante", "I", true, 90)]
    [InlineData("I", "Montante", true, 270)]
    [InlineData("I", "Montante", false, 90)]
    [InlineData("I", "Montante", true, 90, 90)]
    public Task DraggingEditedTextToTheEdgeUsesTheVisibleLetters(string initial,string replacement,bool waitForPreview,int rotation,int pdfRotation=0) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string value) => Encoding.ASCII.GetBytes(value);
        string content = $"BT /F 18 Tf 42 165 Td ({initial}) Tj ET BT /F 14 Tf 55 42 Td (Vizinho) Tj ET";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 240] /CropBox [10 12 288 226] /Rotate {pdfRotation} /Resources << /Font << /F 4 0 R >> >> /Contents 5 0 R >>")),
            (4,B("<< /Type /Font /Subtype /Type1 /BaseFont /Times-BoldItalic >>")),
            (5,B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream"))]);
        File.WriteAllBytes(f.Source,original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var panel = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content=panel,Width=700,Height=600,Left=-16000,ShowInTaskbar=false,ShowActivated=false };
        try
        {
            window.Show();
            viewer.ViewRotation = rotation;
            viewer.SetZoom(1.2,true);
            viewer.IsEditMode = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var image = Descendants<Image>(panel).Single(i => i.Name == "PageImage");
            var page = viewer.GetPageModel(0)!;
            var text = page.TextObjects.Single(t => t.OriginalText == initial);
            var other = page.TextObjects.Single(t => t.OriginalText == "Vizinho");
            var box = text.BoundingBox;
            Point Local(double x,double y) => new(x*viewer.Zoom,(page.HeightPt-y)*viewer.Zoom);
            var grab = pdfRotation == 0 ? Local(box.Left+1,box.CenterY) : Local(box.CenterX,box.Top-1);
            Assert.NotNull(viewer.BeginInlineEdit(0,grab.X,grab.Y));
            viewer.TextDraft!.Text = replacement;
            Assert.True(viewer.CommitPendingText(),viewer.EditMessage);
            double? editedWidth = null;
            if (waitForPreview)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (viewer.SourceSha256 == viewer.BaselineSha256) await Task.Delay(20,timeout.Token);
                var measured = new PdfAnalyzer().Analyze(viewer.SourcePath).Pages[0].TextObjects.Single(t => t.CurrentText == replacement).BoundingBox;
                editedWidth = pdfRotation == 0 ? measured.Width : measured.Height;
                var farEnd = pdfRotation == 0 ? Local(Math.Max(box.Right,measured.Right)-1,measured.CenterY)
                    : Local(measured.CenterX,Math.Min(box.Bottom,measured.Bottom)+1);
                if (replacement.Length > initial.Length)
                {
                    Assert.Same(text,viewer.HitTestPageObject(0,farEnd.X,farEnd.Y).Text);
                    Assert.Same(text,viewer.HitTestObject(0,farEnd.X,farEnd.Y));
                }
                else Assert.Null(viewer.HitTestPageObject(0,farEnd.X,farEnd.Y).Text);
                grab = Local(measured.CenterX,measured.CenterY);
            }
            panel.BeginTextDrag(image,0,grab,false);
            var end = pdfRotation == 0 ? new Point(page.WidthPt*viewer.Zoom-.25,grab.Y)
                : new Point(grab.X,page.HeightPt*viewer.Zoom-.25);
            var edge = image.TranslatePoint(end,panel);
            panel.UpdateTextDrag(edge);
            await panel.EndTextDragAtAsync(edge);
            Assert.True((pdfRotation == 0 ? text.MoveOffset.X : -text.MoveOffset.Y) > 100,viewer.EditMessage ?? f.Dialogs.LastMessage);
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Equal(default,text.MoveOffset);
            Assert.Equal(replacement,text.CurrentText);
            await f.Vm.RedoCommand.ExecuteAsync(null);
            Assert.Equal(original,File.ReadAllBytes(f.Source));
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits,$"{f.Vm.StatusText} {f.Dialogs.LastMessage} {viewer.EditMessage}");
            var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
            var moved = saved.Single(t => t.CurrentText == replacement);
            if (pdfRotation == 0) Assert.Equal(page.WidthPt,moved.BoundingBox.Right,1);
            else Assert.Equal(0,moved.BoundingBox.Bottom,1);
            if (editedWidth.HasValue) Assert.Equal(editedWidth.Value,pdfRotation == 0 ? moved.BoundingBox.Width : moved.BoundingBox.Height,2);
            Assert.Equal(text.Font?.BaseFont,moved.Font?.BaseFont);
            Assert.Equal(text.FontSize,moved.FontSize,2);
            Assert.Equal(pdfRotation == 0 ? text.OriginalBaselineStart!.Value.Y : text.OriginalBaselineStart!.Value.X,
                pdfRotation == 0 ? moved.OriginalBaselineStart!.Value.Y : moved.OriginalBaselineStart!.Value.X,2);
            Assert.Equal(other.BoundingBox,saved.Single(t => t.CurrentText == "Vizinho").BoundingBox);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task MovingTwoObjectsAndEditingAgainSavesTheLatestTextAndBothPositions() => Sta(async () =>
    {
        await using var f = new Fixture();
        var pdf = new PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        var paper = pdf.AddPage(260,180);
        paper.AddText("I",16,new(48,120),font);
        paper.AddText("Total",12,new(20,36),font);
        File.WriteAllBytes(f.Source,pdf.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SetZoom(1,true);
        var page = viewer.GetPageModel(0)!;
        var first = page.TextObjects.Single(t => t.OriginalText == "I");
        var other = page.TextObjects.Single(t => t.OriginalText == "Total");
        var otherStart = other.BoundingBox;
        Assert.NotNull(viewer.BeginInlineEdit(0,first.BoundingBox.CenterX,page.HeightPt-first.BoundingBox.CenterY));
        viewer.TextDraft!.Text = "Montante";
        Assert.True(viewer.CommitPendingText(),viewer.EditMessage);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (viewer.SourceSha256 == viewer.BaselineSha256) await Task.Delay(20,timeout.Token);
        var items = viewer.MovablePageObjects(page);
        var width = items.Single(i => i.Id == first.Id).Bounds.Width;
        Assert.True(width > first.BoundingBox.Width*3);
        var delta = page.WidthPt - items.Max(i => i.Bounds.Right);
        viewer.MovePageObjects(items,new(delta,0));
        Assert.Equal(delta,first.MoveOffset.X,2);
        Assert.Equal(delta,other.MoveOffset.X,2);
        Assert.Contains(viewer.GetDirtyEditPlans(),plan => plan.NewText == "Montante");
        viewer.EditSelectedTextCommand.Execute(null);
        Assert.NotNull(viewer.TextDraft);
        viewer.TextDraft.Text = "M";
        Assert.True(viewer.CommitPendingText(),viewer.EditMessage);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal("Montante",first.CurrentText);
        Assert.Contains(viewer.GetDirtyEditPlans(),plan => plan.NewText == "Montante");
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0];
        Assert.Equal(first.OriginalBaselineStart!.Value.X+delta,saved.TextObjects.Single(t => t.OriginalText=="M").OriginalBaselineStart!.Value.X,2);
        Assert.Equal(otherStart.Left+delta,saved.TextObjects.Single(t => t.OriginalText=="Total").BoundingBox.Left,2);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TransferringAParagraphIncludesItsNewUnsavedLine(bool fromDraft) => Sta(async () =>
    {
        await using var f = new Fixture();
        File.Copy(f.Other, f.Source, true);
        await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        thumbs.SelectedIndex = 0;
        thumbs.InsertBlankCommand.Execute(null);
        thumbs.SelectedIndex = 0;
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1, rebuildNow: true);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var group = PDFStudio.Core.Editing.ParagraphClusterer.GroupPageParagraphs(page).First(g => g.Lines.Count == 2);
        var anchor = group.Lines[0];
        viewer.SelectObjectAt(0, anchor.BoundingBox.CenterX, page.HeightPt - anchor.BoundingBox.CenterY);
        viewer.EditParagraphCommand.Execute(null);
        viewer.TextDraft!.AllowLayoutChange = true;
        viewer.TextDraft.Text += Environment.NewLine + "Fim.";
        if (fromDraft)
        {
            var members = viewer.CommitTextForPlacement();
            Assert.Contains(anchor, members);
            await viewer.PlaceTextAtPoint!(viewer, members, 2, new(72,98));
        }
        else
        {
            viewer.MoveParagraphTogether = true;
            viewer.TextDestinationPage = "2";
            viewer.TextLeftPt = "72";
            viewer.TextTopPt = "98";
            await viewer.PositionSelectedTextCommand.ExecuteAsync(null);
        }
        Assert.True(f.Vm.Viewer!.CurrentPage == 2, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages;
        var moved = saved[1].TextObjects;
        Assert.Equal(3, moved.Count);
        Assert.Equal(new[] { anchor.OriginalText, group.Lines[1].OriginalText, "Fim." }, moved.Select(t => t.CurrentText));
        Assert.DoesNotContain(saved[0].TextObjects, t => moved.Any(m => m.CurrentText == t.CurrentText));
        Assert.Equal(72, moved[0].BoundingBox.Left, 2);
        Assert.Equal(98, saved[1].HeightPt - moved[0].BoundingBox.Top, 2);
        var baselines = moved.Select(t => t.OriginalBaselineStart!.Value.Y).ToArray();
        Assert.Equal(baselines[0] - baselines[1], baselines[1] - baselines[2], 2);
        Assert.Equal(group.Lines[1].Font!.BaseFont, moved[2].Font!.BaseFont);
    });

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    public Task EditedWordFitsAtThePageEdgeUsingItsNewWidth(string destinationPage) => Sta(async () =>
    {
        await using var f = new Fixture();
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.TimesBoldItalic);
        var page = builder.AddPage(520, 640);
        page.AddText("Montante", 18, new(52, 500), font);
        page.AddText("Vizinho", 18, new(160, 500), font);
        File.WriteAllBytes(f.Source, builder.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1, rebuildNow: true);
        viewer.IsEditMode = true;
        var before = viewer.GetPageModel(0)!;
        var word = before.TextObjects.Single(t => t.CurrentText == "Montante");
        var neighbor = before.TextObjects.Single(t => t.CurrentText == "Vizinho");
        Assert.NotNull(viewer.BeginInlineEdit(0, word.BoundingBox.CenterX, before.HeightPt - word.BoundingBox.CenterY));
        viewer.TextDraft!.Text = "I";
        viewer.TextDestinationPage = destinationPage;
        viewer.TextLeftPt = "510";
        viewer.TextTopPt = "65";
        await viewer.PositionSelectedTextCommand.ExecuteAsync(null);
        Assert.Same(word, f.Vm.Viewer!.SelectedObject);
        Assert.True(word.MoveOffset.X > 400, viewer.EditMessage ?? f.Dialogs.LastMessage);
        Assert.Equal("510", viewer.TextLeftPt);
        Assert.Equal("65", viewer.TextTopPt);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(0, word.MoveOffset.X);
        Assert.Equal("I", word.CurrentText);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = Assert.Single(new PdfAnalyzer().Analyze(f.Source).Pages);
        Assert.Equal(2, saved.TextObjects.Count);
        Assert.Contains(saved.TextObjects, t => t.OriginalText == "Vizinho" && t.BoundingBox == neighbor.BoundingBox);
        var moved = Assert.Single(saved.TextObjects, t => t.OriginalText == "I");
        Assert.Equal(510, moved.BoundingBox.Left, 2);
        Assert.Equal(65, saved.HeightPt - moved.BoundingBox.Top, 2);
        Assert.True(moved.BoundingBox.Right <= 520);
        Assert.Equal(word.Font?.BaseFont, moved.Font?.BaseFont);
    });

    [Theory]
    [InlineData("I")]
    [InlineData("Montante total")]
    public Task MovingEditedNativeTextBeforeSavingUsesItsWrittenPosition(string replacement) => Sta(async () =>
    {
        await using var f = new Fixture();
        var builder = new PdfDocumentBuilder();
        var face = builder.AddStandard14Font(Standard14Font.TimesBoldItalic);
        var first = builder.AddPage(520, 640);
        first.AddText("Montante", 18, new(52, 500), face);
        first.AddText("Origem", 12, new(40, 185), face);
        builder.AddPage(520, 640).AddText("Destino", 12, new(50, 360), face);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1, rebuildNow: true);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var line = Assert.Single(page.TextObjects, t => t.CurrentText == "Montante");
        var neighbor = Assert.Single(page.TextObjects, t => t.CurrentText == "Origem");
        var footer = Assert.Single(viewer.GetPageModel(1)!.TextObjects);
        var draft = viewer.BeginInlineEdit(0, line.BoundingBox.CenterX, page.HeightPt - line.BoundingBox.CenterY);
        Assert.NotNull(draft);
        viewer.TextDraft!.Text = replacement;
        Assert.True(viewer.CommitPendingText(), viewer.EditMessage);
        viewer.TextDestinationPage = "2";
        viewer.TextLeftPt = "110";
        viewer.TextTopPt = "78";
        await viewer.PositionSelectedTextCommand.ExecuteAsync(null);
        Assert.True(f.Vm.Viewer!.CurrentPage == 2, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(replacement, f.Vm.Viewer.SelectedObject?.CurrentText);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Contains(f.Vm.Viewer!.GetPageModel(0)!.TextObjects, t => t.CurrentText == replacement);
        await f.Vm.RedoCommand.ExecuteAsync(null);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages;
        var remaining = Assert.Single(saved[0].TextObjects);
        Assert.Equal((neighbor.CurrentText, neighbor.BoundingBox), (remaining.CurrentText, remaining.BoundingBox));
        Assert.Equal(2, saved[1].TextObjects.Count);
        Assert.Contains(saved[1].TextObjects, t => t.CurrentText == footer.CurrentText && t.BoundingBox == footer.BoundingBox);
        var moved = Assert.Single(saved[1].TextObjects, t => t.CurrentText == replacement);
        Assert.Equal(line.Font!.BaseFont, moved.Font!.BaseFont);
        Assert.Equal(line.FontSize, moved.FontSize, 2);
        Assert.Equal(110, moved.BoundingBox.Left, 2);
        Assert.Equal(78, saved[1].HeightPt - moved.BoundingBox.Top, 2);
    });

    [Fact]
    public Task AnInvalidTextDestinationKeepsTheSelectionAndTheUndoHistory() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        var v = f.Vm.Viewer!;
        v.SetZoom(1, rebuildNow: true);
        v.IsEditMode = true;
        var page = v.GetPageModel(0)!;
        var word = page.TextObjects.First(t => t.CanMove);
        v.SelectObjectAt(0, word.BoundingBox.CenterX, page.HeightPt - word.BoundingBox.CenterY);
        Assert.Same(word, v.SelectedObject);
        var original = File.ReadAllBytes(f.Source);
        var version = v.Stack!.CurrentVersion;
        v.TextDestinationPage = "0";
        await v.PositionSelectedTextCommand.ExecuteAsync(null);
        Assert.Contains("número", v.EditMessage);
        v.TextDestinationPage = "99";
        await v.PositionSelectedTextCommand.ExecuteAsync(null);
        Assert.Contains("1 a 3", f.Dialogs.LastMessage);
        v.TextDestinationPage = "2";
        v.TextLeftPt = "-40";
        await v.PositionSelectedTextCommand.ExecuteAsync(null);
        Assert.Contains("fora da página", f.Dialogs.LastMessage);
        Assert.Same(word, v.SelectedObject);
        Assert.Equal(version, v.Stack.CurrentVersion);
        Assert.False(f.Vm.HasUnsavedEdits);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    public Task MovingANewWideTextBoxBeforeSavingPreservesItsLinesAndEmbeddedFont(bool aligned, bool fillBlank = false) => Sta(async () =>
    {
        await using var f = new Fixture();
        var builder = new PdfDocumentBuilder();
        var face = builder.AddStandard14Font(Standard14Font.Courier);
        builder.AddPage(520, 640).AddText("Nota", 11, new(90, 190), face);
        var destination = builder.AddPage(520, 640);
        if (aligned) destination.AddText("Rodapé", 10, new(100, 50), face);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.SetZoom(1, rebuildNow: true);
        viewer.IsInsertMode = true;
        if (fillBlank)
        {
            viewer.GoToPage(2);
            Assert.True(viewer.BeginInsertDrag(1, 45, 260));
            Assert.True(viewer.EndInsertDrag(1, 245, 295));
            viewer.TextDraft!.Text = "Destino preenchido";
            Assert.True(viewer.CommitPendingText(), viewer.EditMessage);
            viewer.GoToPage(1);
            viewer.IsInsertMode = true;
        }
        Assert.True(viewer.BeginInsertDrag(0, 20, 40));
        Assert.True(viewer.EndInsertDrag(0, 420, 125));
        viewer.TextDraft!.Text = aligned ? "Nota\nRevisão" : "Nota";
        if (aligned) viewer.Insertion.Alignment = viewer.Insertion.Alignments.Single(a => a.Value == PDFStudio.DocumentModel.TextAlignment.Right);
        Assert.True(viewer.CommitPendingText(), viewer.EditMessage);
        viewer.IsEditMode = true;
        var page = viewer.GetPageModel(0)!;
        var block = Assert.Single(page.InsertedTextObjects);
        viewer.SelectObjectAt(0, block.BoundingBox.CenterX, page.HeightPt - block.BoundingBox.CenterY);
        Assert.Same(block, viewer.SelectedObject);
        var reference = Path.Combine(f.Folder, "antes.pdf");
        await f.Vm.WithCurrentRevisionAsync("Conferir texto", (path, _) => { File.Copy(path, reference); return Task.CompletedTask; });
        var before = new PdfAnalyzer().Analyze(reference).Pages[0].TextObjects.Where(t => t.Font?.BaseFont != "Courier").ToArray();
        Assert.Equal(aligned ? 2 : 1, before.Length);
        viewer.TextDestinationPage = "2";
        viewer.TextLeftPt = "70";
        viewer.TextTopPt = "85";
        await viewer.PositionSelectedTextCommand.ExecuteAsync(null);
        Assert.True(f.Vm.Viewer!.CurrentPage == 2, f.Dialogs.LastMessage ?? f.Vm.StatusText);
        Assert.Equal(before[0].CurrentText, f.Vm.Viewer.SelectedObject?.CurrentText);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages;
        Assert.Equal("Courier", Assert.Single(saved[0].TextObjects).Font?.BaseFont);
        var result = saved[1].TextObjects.Where(t => before.Any(b => b.CurrentText == t.CurrentText)).ToArray();
        Assert.Equal(before.Length, result.Length);
        if (aligned || fillBlank)
        {
            var footer = Assert.Single(new PdfAnalyzer().Analyze(reference).Pages[1].TextObjects);
            Assert.Contains(saved[1].TextObjects, obj => obj.CurrentText == footer.CurrentText &&
                obj.Font?.BaseFont == footer.Font?.BaseFont && obj.BoundingBox == footer.BoundingBox);
        }
        Assert.Equal(before.Length + (aligned || fillBlank ? 1 : 0), saved[1].TextObjects.Count);
        for (int i = 0; i < before.Length; i++)
        {
            var moved = result[i];
            Assert.Equal(before[i].CurrentText, moved.CurrentText);
            Assert.Equal(before[i].Font?.BaseFont, moved.Font?.BaseFont);
            Assert.NotNull(PdfEmbeddedTypeface.Read(f.Source, moved.Font!));
            Assert.Equal(before[i].FontSize, moved.FontSize, 3);
            Assert.Equal(before[i].BoundingBox.Left + 50, moved.BoundingBox.Left, 2);
            Assert.Equal(before[i].BoundingBox.Top - 45, moved.BoundingBox.Top, 2);
        }
    });

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 90)]
    [InlineData(false, 180)]
    [InlineData(true, 270)]
    public Task InspectorMovesTextToTheSpecifiedOccurrenceWithoutChangingItsFont(bool blank, int viewAngle) => Sta(async () =>
    {
        await using var f = new Fixture();
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.TimesBoldItalic);
        builder.AddPage(520, 640).AddText("Valor", 18, new(30, 500), font);
        builder.AddPage(530, 440).AddText("Destino", 12, new(60, 380), font);
        var original = builder.Build();
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var thumbs = f.Vm.Thumbnails!;
        thumbs.SelectedIndex = 1;
        if (blank) thumbs.InsertBlankCommand.Execute(null); else thumbs.DuplicateCommand.Execute(null);
        thumbs.SelectedIndex = 0;
        var viewer = f.Vm.Viewer!;
        viewer.ViewRotation = viewAngle;
        viewer.SetZoom(1, rebuildNow: true);
        viewer.IsEditMode = true;
        var source = viewer.GetPageModel(0)!;
        var word = Assert.Single(source.TextObjects);
        viewer.SelectObjectAt(0, word.BoundingBox.CenterX, source.HeightPt - word.BoundingBox.CenterY);
        Assert.Same(word, viewer.SelectedObject);
        var inspector = new ObjectInspectorPanel { DataContext = viewer };
        var window = new Window { Left = -16000, Width = 310, Height = 470, ShowInTaskbar = false, Content = inspector };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ((TextBox)inspector.FindName("MoveToPage")).Text = "3";
            ((TextBox)inspector.FindName("TextLeft")).Text = "105,25";
            ((TextBox)inspector.FindName("TextTop")).Text = "87,5";
            var command = Assert.IsAssignableFrom<CommunityToolkit.Mvvm.Input.IAsyncRelayCommand>(((Button)inspector.FindName("MoveTextTo")).Command);
            Assert.True(command.CanExecute(null));
            await command.ExecuteAsync(null);
            Assert.Equal(3, f.Vm.Viewer!.CurrentPage);
            Assert.Equal("Valor", f.Vm.Viewer.SelectedObject?.CurrentText);
            Assert.Equal(original, File.ReadAllBytes(f.Source));
            await f.Vm.UndoCommand.ExecuteAsync(null);
            Assert.Contains(f.Vm.Viewer!.GetPageModel(0)!.TextObjects, t => t.CurrentText == "Valor");
            await f.Vm.RedoCommand.ExecuteAsync(null);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            var saved = new PdfAnalyzer().Analyze(f.Source).Pages;
            Assert.Equal(3, saved.Count);
            Assert.Empty(saved[0].TextObjects);
            Assert.Equal("Destino", Assert.Single(saved[1].TextObjects).CurrentText);
            var target = saved[2];
            Assert.Equal(blank ? 1 : 2, target.TextObjects.Count);
            var moved = Assert.Single(target.TextObjects, t => t.CurrentText == "Valor");
            Assert.Equal(word.Font!.BaseFont, moved.Font!.BaseFont);
            Assert.Equal(word.FontSize, moved.FontSize, 3);
            var b = moved.BoundingBox;
            (double left, double top) = viewAngle switch
            {
                90 => (b.Bottom, b.Left),
                180 => (target.WidthPt - b.Right, b.Bottom),
                270 => (target.HeightPt - b.Top, target.WidthPt - b.Right),
                _ => (b.Left, target.HeightPt - b.Top)
            };
            Assert.Equal(105.25, left, 2);
            Assert.Equal(87.5, top, 2);
        }
        finally { window.Close(); }
    });
}
