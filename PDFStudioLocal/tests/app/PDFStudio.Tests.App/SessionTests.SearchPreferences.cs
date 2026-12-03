using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Analysis;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task SavedSearchPreferencesApplyToQuickFindReplacementAndLocalFolderSearch() => Sta(async () =>
    {
        await using var profile = new Fixture();
        string path = Path.Combine(profile.Folder, "preferences.json");
        File.WriteAllText(path, """{"SearchOptions":{"Limit":"antigo","WholeWords":{}}}""");
        var history = new DocumentHistory(path);
        await using var editor = new Fixture(history);
        static byte[] B(string text) => System.Text.Encoding.ASCII.GetBytes(text);
        const string body = "BT /F1 12 Tf 30 90 Td (Solo sol SOL sola SOL SOL) Tj ET";
        byte[] pdf = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 160] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4,B($"<< /Length {body.Length} >>\nstream\n{body}\nendstream")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"))]);
        File.WriteAllBytes(editor.Source, pdf);
        await editor.Open();
        var vm = editor.Vm;
        vm.SearchText = "sol";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(6, vm.MatchCount);

        var preferences = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        Exception? failure = null;
        preferences.Loaded += (_, _) =>
        {
            try
            {
                preferences.Categories.SelectedItem = preferences.SearchTab;
                preferences.SearchWhole.IsChecked = preferences.SearchCase.IsChecked = true;
                preferences.SearchBookmarks.IsChecked = false;
                preferences.SearchSubfolders.IsChecked = false;
                preferences.SearchLimit.Text = "0";
                preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(preferences.SearchTab, preferences.Categories.SelectedItem);
                Assert.Equal(Visibility.Visible, preferences.ValidationMessage.Visibility);
                Assert.Equal(new SearchPreferences(), vm.SearchDefaults);
                preferences.SearchLimit.Text = "2";
                Assert.True(new DocumentHistory(path).SetDocumentPreferences(null, 27,
                    search: (new SearchPreferences(), new SearchPreferences(Comments: false))));
                preferences.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception error) { failure = error; preferences.Close(); }
        };
        preferences.ShowDialog();
        if (failure != null) throw failure;
        vm.SearchText = "SOL";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.MatchCount);
        Assert.Contains("limite", vm.StatusText);
        vm.SearchText = "sol";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.MatchCount);
        vm.SearchText = "SO";
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.MatchCount);
        var reopenedHistory = new DocumentHistory(path);
        Assert.Equal(27, reopenedHistory.Read().RecoverySeconds);
        await using var next = new Fixture(reopenedHistory);
        var saved = next.Vm.SearchDefaults;
        Assert.Equal(new SearchPreferences(true, true, false, false, false, 2), saved);
        File.WriteAllBytes(next.Source, pdf);
        await next.Open();
        next.Vm.SearchText = "SOL";
        await next.Vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(2, next.Vm.MatchCount);
        var advanced = new DocumentSearchWindow(editor.Source, "SOL", saved);
        var replace = new FindReplaceWindow(vm.Viewer!, saved);
        var root = Directory.CreateDirectory(Path.Combine(editor.Folder, "pesquisa"));
        File.WriteAllBytes(Path.Combine(root.FullName, "principal.pdf"), pdf);
        File.WriteAllBytes(Path.Combine(root.CreateSubdirectory("anexos").FullName, "anexo.pdf"), pdf);
        var folder = new FolderSearchWindow(root.FullName, preferences: saved);
        try
        {
            Assert.False(advanced.Bookmarks.IsChecked);
            Assert.False(advanced.Comments.IsChecked);
            await advanced.SearchAsync();
            Assert.Equal(3, Assert.Single(advanced.Results.Items.Cast<DocumentContentSearch.Hit>()).Count);
            replace.Query.Text = "SOL";
            await replace.FindAsync();
            Assert.Equal(3, replace.Results.Items.Count);
            Assert.True(folder.Whole.IsChecked);
            Assert.True(folder.Sensitive.IsChecked);
            Assert.False(folder.Recursive.IsChecked);
            folder.Phrase.Text = "SOL";
            async Task SearchFolder()
            {
                folder.Search.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (!folder.Folder.IsEnabled) await Task.Delay(20, timeout.Token);
            }
            await SearchFolder();
            Assert.Equal(3, Assert.Single(folder.Results.Items.Cast<FolderPdfSearch.Hit>()).Count);
            folder.Recursive.IsChecked = true;
            await SearchFolder();
            Assert.Equal(2, folder.Results.Items.Count);
            Assert.False(next.Vm.SearchDefaults.Subfolders);
            Assert.Equal(pdf, File.ReadAllBytes(editor.Source));
            Assert.False(vm.HasUnsavedEdits);
        }
        finally { advanced.Close(); replace.Close(); folder.Close(); }
    });
}
