using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(12, double.PositiveInfinity)]
    public Task InvalidInsertionMeasurementsKeepRecoverableTypingUntilTheUserCorrectsThem(double size, double spacing) => Sta(async () =>
    {
        await using var first = new Fixture();
        await first.Open();
        var viewer = first.Vm.Viewer!;
        viewer.IsInsertMode = true;
        viewer.SetZoom(1);
        Assert.True(viewer.BeginInsertDrag(0, 40, 80));
        Assert.True(viewer.EndInsertDrag(0, 290, 145));
        var draft = viewer.TextDraft!;
        draft.Text = "Texto guardado";
        viewer.Insertion.SizePt = size;
        viewer.Insertion.LineSpacingPt = spacing;
        var before = File.ReadAllBytes(first.Source);
        await first.Vm.SaveCommand.ExecuteAsync(null);
        Assert.Same(draft, viewer.TextDraft);
        Assert.Contains(double.IsNaN(size) ? "fonte" : "entrelinha", draft.Warning);
        Assert.Equal(before, File.ReadAllBytes(first.Source));
        var json = JsonSerializer.Serialize(Assert.IsType<PendingTextDraft>(viewer.CapturePendingText()));

        await using var second = new Fixture();
        await second.Open();
        var restored = second.Vm.Viewer!;
        Assert.True(restored.RestorePendingText(JsonSerializer.Deserialize<PendingTextDraft>(json)!));
        Assert.Equal("Texto guardado", restored.TextDraft!.Text);
        Assert.False(restored.CommitPendingText());
        restored.Insertion.SizePt = 12;
        restored.Insertion.LineSpacingPt = 0;
        await second.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(second.Vm.HasUnsavedEdits, second.Vm.StatusText);
        Assert.Single(new PdfAnalyzer().Analyze(second.Source).Pages[0].TextObjects, t => t.OriginalText == "Texto guardado");
    });

    [Fact]
    public Task PreferredExpandedEditorOpensOnAnotherDocumentAndReturnsTheSameDraftToThePage() => Sta(async () =>
    {
        await using var first = new Fixture();
        await using var second = new Fixture();
        var folder = Path.Combine(first.Folder, "editor");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "open-expanded.json"), "invalid");
        async Task OpenEditor(Fixture fixture, bool expectExpanded)
        {
            await fixture.Open();
            var viewer = fixture.Vm.Viewer!;
            var reader = new PdfViewerControl(new TextEditorLayoutStore(folder)) { DataContext = viewer };
            var owner = new Window { Content = reader, Width = 800, Height = 600, Left = -18000, ShowInTaskbar = false };
            SpellingReview.SetPreferences(owner, new SpellingPreferences("en-US", false));
            try
            {
                owner.Show();
                viewer.IsEditMode = true;
                viewer.SelectAdjacentObject(1);
                var original = viewer.SelectedObject!;
                viewer.EditSelectedTextCommand.Execute(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var dialog = owner.OwnedWindows.OfType<TextDraftWindow>().SingleOrDefault();
                Assert.Equal(expectExpanded, dialog?.IsVisible == true);
                var panel = dialog?.Editor ?? Assert.IsType<TextDraftPanel>(reader.DraftHost.Child);
                Assert.Equal(SpellingReview.GetPreferences(owner), SpellingReview.GetPreferences(panel.DraftEditor));
                Assert.Equal(expectExpanded, panel.OpenExpanded.IsChecked);
                panel.OpenExpanded.IsChecked = !expectExpanded;
                panel.OpenExpanded.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(!expectExpanded, new TextEditorLayoutStore(folder).ReadOpenExpanded());
                if (!expectExpanded) return;
                var edit = (TextBox)panel.FindName("DraftEditor");
                edit.SelectAll();
                edit.SelectedText = "SOL";
                edit.Select(1, 2);
                panel.ExpandButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Same(panel, reader.DraftHost.Child);
                Assert.True(reader.DraftHost.IsVisible);
                Assert.Equal("OL", edit.SelectedText);
                Assert.Equal("SOL", viewer.TextDraft!.Text);
                panel.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await fixture.Vm.SaveCommand.ExecuteAsync(null);
                var saved = Assert.Single(new PdfAnalyzer().Analyze(fixture.Source).Pages[original.PageIndex].TextObjects,
                    item => item.OriginalText == "SOL");
                Assert.Equal(original.Font?.BaseFont, saved.Font?.BaseFont);
                Assert.Equal(original.FontSize, saved.FontSize);
                Assert.Equal(original.TransformMatrix, saved.TransformMatrix);
                viewer = fixture.Vm.Viewer!;
                reader.DataContext = viewer;
                viewer.IsEditMode = true;
                viewer.SelectAdjacentObject(1);
                Assert.True(viewer.EditSelectedTextCommand.CanExecute(null));
                viewer.EditSelectedTextCommand.Execute(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Empty(owner.OwnedWindows.OfType<TextDraftWindow>());
                Assert.True(reader.DraftHost.IsVisible);
            }
            finally
            {
                foreach (var window in owner.OwnedWindows.OfType<TextDraftWindow>().ToArray()) window.Close();
                owner.Close();
            }
        }
        await OpenEditor(first, false);
        await OpenEditor(second, true);
    });

    [Fact]
    public Task FloatingTextEditorTracksTheDrawnBoxAfterZoomAndRotation() => Sta(async () =>
    {
        await using var f = new Fixture();
        var source = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        source.AddPage(400,400);
        File.WriteAllBytes(f.Source,source.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var reader = new PdfViewerControl { DataContext = viewer };
        var window = new Window { Content = reader, Width = 940, Height = 780, Left = -16000, ShowInTaskbar = false };
        try
        {
            window.Show();
            reader.OpenAnnotationTools();
            viewer.SetZoom(1);
            viewer.ViewRotation = 90;
            viewer.IsInsertMode = true;
            Assert.True(viewer.BeginInsertDrag(0,40,72));
            Assert.True(viewer.EndInsertDrag(0,200,118));
            viewer.TextDraft!.Text = "Texto no lugar";
            var host = reader.DraftHost;
            async Task Check(double zoom)
            {
                viewer.SetZoom(zoom);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var image = Descendants<Image>(reader).Single(i => i.Name == "PageImage");
                while (Math.Abs(image.ActualWidth - 400*zoom) > 1 || !host.IsVisible)
                    await Task.Delay(20,timeout.Token);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var outline = viewer.Pages[0].InsertBox!;
                Assert.Equal(40*zoom,outline.X,3);
                Assert.Equal(160*zoom,outline.Width,3);
                var selected = image.TransformToVisual(reader.DraftLayer).TransformBounds(
                    new Rect(40*zoom,72*zoom,160*zoom,46*zoom));
                Assert.True(selected.Bottom + host.ActualHeight + 8 <= reader.DraftLayer.ActualHeight);
                Assert.InRange(Canvas.GetTop(host),selected.Bottom+3,selected.Bottom+5);
                Assert.InRange(Canvas.GetTop(host)+host.ActualHeight,0,reader.DraftLayer.ActualHeight);
            }
            await Check(1);
            window.Width = 760;
            await Check(1.5);
            Assert.Equal("Texto no lugar", viewer.TextDraft.Text);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits,f.Vm.StatusText);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task RecoveringASmallTextBoxAtMinimumZoomPreservesBothDragCorners() => Sta(async () =>
    {
        await using var first = new Fixture();
        await first.Open();
        var viewer = first.Vm.Viewer!;
        viewer.SetZoom(2);
        viewer.IsInsertMode = true;
        // Start at the bottom-right, then change magnification before releasing at the top-left.
        Assert.True(viewer.BeginInsertDrag(0,2*75,2*134));
        viewer.SetZoom(1.5);
        Assert.True(viewer.EndInsertDrag(0,1.5*49,1.5*120));
        viewer.TextDraft!.Text = "Oi";
        var saved = Assert.IsType<PendingTextDraft>(viewer.CapturePendingText());
        Assert.Equal((49d,120d,26d,14d),(saved.X,saved.Y,saved.Width,saved.Height));

        await using var other = new Fixture();
        await other.Open();
        var restored = other.Vm.Viewer!;
        restored.SetZoom(PdfViewerViewModel.MinZoom);
        Assert.True(restored.RestorePendingText(saved));
        Assert.Equal(saved,restored.CapturePendingText());
        await other.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(other.Vm.HasUnsavedEdits,other.Vm.StatusText);
        Assert.Contains(new PdfAnalyzer().Analyze(other.Source).Pages[0].TextObjects,t=>t.OriginalText=="Oi");
    });

    [Fact]
    public Task TypingStaysReachableBesideALongFontWarningInACompactWindow() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        var original = viewer.SelectedObject!;
        viewer.EditSelectedTextCommand.Execute(null);
        var draft = viewer.TextDraft!;
        var panel = new TextDraftPanel(viewer, draft, new TextEditorLayoutStore(f.Folder));
        var dialog = new TextDraftWindow(panel) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            dialog.Show();
            dialog.Width = 325;
            dialog.Height = 235;
            draft.Warning = string.Join(Environment.NewLine, Enumerable.Repeat("A fonte incorporada não contém os caracteres solicitados.", 8));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var options = (ScrollViewer)panel.FindName("OptionsScroll");
            var editor = (TextBox)panel.FindName("DraftEditor");
            var apply = (Button)panel.FindName("ApplyButton");
            Assert.True(options.ScrollableHeight > 0);
            Assert.True(editor.ActualHeight >= 60);
            options.ScrollToEnd();
            dialog.UpdateLayout();
            Assert.True(options.VerticalOffset > 0);
            var check = (CheckBox)panel.FindName("AllowLayout");
            Assert.InRange(check.TranslatePoint(new Point(0, check.ActualHeight), options).Y, 1, options.ActualHeight);
            var corner = apply.TranslatePoint(new Point(apply.ActualWidth, apply.ActualHeight), panel);
            Assert.InRange(corner.X, 1, panel.ActualWidth);
            Assert.InRange(corner.Y, 1, panel.ActualHeight);
            editor.SelectAll();
            editor.SelectedText = "SOL";
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("SOL", original.CurrentText);
        }
        finally { dialog.Close(); }
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[original.PageIndex].TextObjects.Single(t => t.OriginalText == "SOL");
        Assert.Equal(original.Font?.BaseFont, saved.Font?.BaseFont);
        Assert.Equal(original.TransformMatrix, saved.TransformMatrix);
    });

    [Fact]
    public Task UndoAfterDeletingAnEditedTextBlockRestoresTheLastTyping() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        var text = viewer.SelectedObject!;
        var before = text.CurrentText;
        viewer.EditSelectedTextCommand.Execute(null);
        viewer.TextDraft!.Text = "SOL";
        viewer.DeleteSelectedTextCommand.Execute(null);
        Assert.True(text.IsDeleted || string.IsNullOrEmpty(text.CurrentText));
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal("SOL", text.CurrentText);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(before, text.CurrentText);
    });

    [Fact]
    public Task StartingAnotherBlockOrSwitchingToolsPreservesBothInsertionsAndRefusedTyping() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsInsertMode = true;
        var z = viewer.Zoom;
        void DrawAt(double y)
        {
            Assert.True(viewer.BeginInsertDrag(0, 40 * z, y * z), viewer.EditMessage);
            Assert.True(viewer.EndInsertDrag(0, 290 * z, (y + 44) * z), viewer.EditMessage);
        }
        DrawAt(80);
        viewer.TextDraft!.Text = "PRIMEIRA CAIXA";
        DrawAt(165);
        var second = viewer.TextDraft!;
        second.Text = string.Concat(Enumerable.Repeat("DOCUMENTO", 68));
        Assert.False(viewer.BeginInsertDrag(0, 40 * z, 260 * z));
        viewer.IsImageInsertMode = true;
        Assert.False(viewer.IsImageInsertMode);
        viewer.IsInsertMode = false;
        Assert.True(viewer.IsInsertMode);
        Assert.Same(second, viewer.TextDraft);
        Assert.Equal(612, second.Text.Length);
        Assert.False(string.IsNullOrWhiteSpace(second.Warning));
        second.Text = "SEGUNDA CAIXA";
        viewer.IsImageInsertMode = true;
        Assert.True(viewer.IsImageInsertMode);
        Assert.False(viewer.IsInsertMode);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[0].TextObjects;
        Assert.Single(saved, t => t.OriginalText == "PRIMEIRA CAIXA");
        Assert.Single(saved, t => t.OriginalText == "SEGUNDA CAIXA");
    });

    [Fact]
    public Task EnlargingTypingAndReopeningTheEditorKeepsOriginalFontSizeAndPositionInPdf() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.IsEditMode = true;
        viewer.SelectAdjacentObject(1);
        var original = viewer.SelectedObject!;
        viewer.EditSelectedTextCommand.Execute(null);
        var draft = viewer.TextDraft!;
        string folder = Path.Combine(f.Folder, "preferencias");
        var store = new TextEditorLayoutStore(folder);
        store.WriteSize(true, new Size(140, 80));
        store.WriteSize(false, new Size(95, 75));
        Assert.Null(store.ReadSize(false));
        var panel = new TextDraftPanel(viewer, draft, store);
        var editor = (TextBox)panel.FindName("DraftEditor");
        var dialog = new TextDraftWindow(panel) { Left = -18000, Top = -18000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            dialog.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(dialog.ActualWidth >= 320 && dialog.ActualHeight >= 235);
            Assert.True(editor.IsVisible);
            editor.SelectAll();
            editor.SelectedText = "SOL";
            editor.Select(1, 2);
            panel.SetReadingScale(2, remember: true);
            var area = (Grid)panel.FindName("TypingArea");
            Assert.Equal(2, ((ScaleTransform)area.LayoutTransform).ScaleX);
            Assert.Equal("OL", editor.SelectedText);
            Assert.Equal("SOL", draft.Text);
            dialog.Width = 580;
            dialog.Height = 360;
            dialog.UpdateLayout();
        }
        finally { dialog.Close(); }
        var readAgain = new TextEditorLayoutStore(folder);
        Assert.Equal(2, readAgain.ReadScale());
        Assert.Equal(new Size(580, 360), readAgain.ReadSize(true));
        var reopened = new TextDraftPanel(viewer, draft, readAgain);
        Assert.Equal(2, reopened.ReadingScale);
        Assert.Equal("SOL", draft.Text);
        Assert.True(viewer.CommitInlineEdit());
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var saved = new PdfAnalyzer().Analyze(f.Source).Pages[original.PageIndex].TextObjects.Single(t => t.OriginalText == "SOL");
        Assert.Equal(original.Font?.BaseFont, saved.Font?.BaseFont);
        Assert.Equal(original.FontSize, saved.FontSize);
        Assert.Equal(original.TransformMatrix, saved.TransformMatrix);
    });
}
