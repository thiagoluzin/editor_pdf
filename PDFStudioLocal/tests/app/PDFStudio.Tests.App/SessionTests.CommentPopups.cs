using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Support;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public Task CommentPopupsShowConnectorLinesMoveWithUndoAndPersistAcrossRotations(int rotation) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var initial = SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 400 300] /Resources << >> >>")),
            (3, B($"<< /Type /Page /Parent 2 0 R /Rotate {rotation} /Annots [4 0 R 5 0 R 6 0 R] >>")),
            (4, B("<< /Type /Annot /Subtype /Highlight /NM (destaque) /T (Ana) /Contents (Texto revisado) /Rect [40 160 110 180] /QuadPoints [40 180 110 180 40 160 110 160] /C [1 0.8 0] /Popup 5 0 R /F 4 >>")),
            (5, B("<< /Type /Annot /Subtype /Popup /Parent 4 0 R /Rect [160 140 280 210] /Open true >>")),
            (6, B("<< /Type /Annot /Subtype /Text /NM (sem-popup) /T (Bruno) /Contents (Sem balao inicial) /Rect [40 60 60 80] /F 4 >>"))
        ]);
        File.WriteAllBytes(f.Source, initial);
        await f.Open();
        await f.WaitForAnalysis();

        var viewer = f.Vm.Viewer!;
        var page = viewer.GetPageModel(0)!;
        var highlight = page.ExistingComments.Single(c => c.SourceName == "destaque");
        var secondNote = page.ExistingComments.Single(c => c.SourceName == "sem-popup");

        Assert.True(viewer.IsCommentPopupOpen(highlight));
        Assert.False(viewer.IsCommentPopupOpen(secondNote));
        Assert.NotNull(highlight.PopupBounds);

        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false };
        try
        {
            main.Show();
            viewer.SetZoom(1.5, rebuildNow: true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            var overlay = Assert.Single(viewer.Pages[0].CommentPopups);
            Assert.True(overlay.ShowConnector);
            Assert.Contains("Ana", overlay.HeaderText);
            Assert.Equal("Texto revisado", overlay.BodyText);

            var markupDip = CommentPopupOverlay.ToDipRect(highlight.Bounds, page.HeightPt, viewer.Zoom);
            var popupDip = new Rect(overlay.PopupX, overlay.PopupY, overlay.PopupWidth, overlay.PopupHeight);
            Assert.True(overlay.LineX1 >= markupDip.Left - 0.01 && overlay.LineX1 <= markupDip.Right + 0.01);
            Assert.True(overlay.LineY1 >= markupDip.Top - 0.01 && overlay.LineY1 <= markupDip.Bottom + 0.01);
            Assert.True(overlay.LineX2 >= popupDip.Left - 0.01 && overlay.LineX2 <= popupDip.Right + 0.01);
            Assert.True(overlay.LineY2 >= popupDip.Top - 0.01 && overlay.LineY2 <= popupDip.Bottom + 0.01);

            double xAt150 = overlay.PopupX;
            double lineX2At150 = overlay.LineX2;
            viewer.SetZoom(2.0, rebuildNow: true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(xAt150 * (2.0 / 1.5), overlay.PopupX, 2);
            Assert.Equal(lineX2At150 * (2.0 / 1.5), overlay.LineX2, 2);

            f.Vm.ShowConnectorLines = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(overlay.ShowConnector);
            Assert.Single(viewer.Pages[0].CommentPopups);

            f.Vm.ShowComments = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Empty(viewer.Pages[0].CommentPopups);

            f.Vm.ShowComments = true;
            f.Vm.ShowConnectorLines = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            overlay = Assert.Single(viewer.Pages[0].CommentPopups);
            Assert.True(overlay.ShowConnector);

            var originalPopup = highlight.PopupBounds!.Value;
            double oldLineX2 = overlay.LineX2;
            Assert.True(main.PrimaryViewerControl.DragCommentPopup(highlight, new Vector(20, -15)));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var movedPopup = highlight.PopupBounds!.Value;
            Assert.Equal(originalPopup.Left + 20, movedPopup.Left, 2);
            Assert.Equal(originalPopup.Bottom - 15, movedPopup.Bottom, 2);
            Assert.NotEqual(oldLineX2, overlay.LineX2);
            Assert.True(f.Vm.HasUnsavedEdits);

            await f.Vm.UndoCommand.ExecuteAsync(null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(originalPopup, highlight.PopupBounds);

            await f.Vm.RedoCommand.ExecuteAsync(null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(movedPopup, highlight.PopupBounds);

            Assert.True(viewer.EditCommentText(highlight, "Texto atualizado", "Carla"));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal("Texto atualizado", overlay.BodyText);
            Assert.Contains("Carla", overlay.HeaderText);

            viewer.OpenCommentPopup(secondNote);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(2, viewer.Pages[0].CommentPopups.Count);
            Assert.True(main.PrimaryViewerControl.DragCommentPopup(secondNote, new Vector(15, 10)));
            var secondMovedPopup = secondNote.PopupBounds!.Value;

            await f.Vm.SaveCommand.ExecuteAsync(null);
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);

            var reopened = new PdfAnalyzer().Analyze(f.Source).Pages[0];
            var savedHighlight = reopened.ExistingComments.Single(c => c.SourceName == "destaque");
            Assert.Equal("Texto atualizado", savedHighlight.Text);
            Assert.Equal("Carla", savedHighlight.Author);
            Assert.True(savedHighlight.PopupInitiallyOpen);
            Assert.NotNull(savedHighlight.PopupBounds);
            Assert.Equal(movedPopup.Left, savedHighlight.PopupBounds!.Value.Left, 2);
            Assert.Equal(movedPopup.Bottom, savedHighlight.PopupBounds!.Value.Bottom, 2);

            var savedSecond = reopened.ExistingComments.Single(c => c.SourceName == "sem-popup");
            Assert.True(savedSecond.PopupObject > 0);
            Assert.NotNull(savedSecond.PopupBounds);
            Assert.Equal(secondMovedPopup.Left, savedSecond.PopupBounds!.Value.Left, 2);
            Assert.Equal(secondMovedPopup.Bottom, savedSecond.PopupBounds!.Value.Bottom, 2);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task CommentingPreferencesPersistAuthorKeepToolAndConnectorLinesAcrossWindows() => Sta(async () =>
    {
        await using var scope = new Fixture();
        var history = new DocumentHistory(Path.Combine(scope.Folder, "history.json"));
        await using var f = new Fixture(history);
        await f.Open();

        var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        preferences.Loaded += (_, _) =>
        {
            preferences.Categories.SelectedItem = preferences.CommentingTab;
            preferences.CommentAuthorBox.Text = "Revisor Oficial";
            preferences.KeepCommentToolCheck.IsChecked = true;
            preferences.ShowConnectorLinesCheck.IsChecked = false;
            preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Assert.True(preferences.ShowDialog());

        Assert.Equal("Revisor Oficial", f.Vm.CommentAuthor);
        Assert.True(f.Vm.KeepCommentTool);
        Assert.False(f.Vm.ShowConnectorLines);
        Assert.False(f.Vm.Viewer!.ShowConnectorLines);

        var reloaded = new DocumentHistory(Path.Combine(scope.Folder, "history.json")).Read();
        Assert.Equal("Revisor Oficial", reloaded.CommentAuthor);
        Assert.Equal(System.Text.Json.JsonValueKind.True, reloaded.KeepCommentTool?.ValueKind);
        Assert.False(reloaded.ShowConnectorLines);
    });
}
