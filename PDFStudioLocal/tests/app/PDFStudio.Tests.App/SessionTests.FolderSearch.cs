using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Analysis;
using PDFStudio.App;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task FolderIndexSearchesPhrasesProximityAndStemsAndDropsSupersededText() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        string sample = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/font-state-spacing.pdf");
        var area = Directory.CreateDirectory(Path.Combine(f.Folder, "arquivos")).FullName;
        var cache = Path.Combine(f.Folder, "indice");
        var a = Path.Combine(area, "A.pdf");
        var b = Path.Combine(area, "B.pdf");
        string content = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(sample));
        void Write(string file, string word) => File.WriteAllBytes(file, System.Text.Encoding.Latin1.GetBytes(content.Replace("(NOME)", "(" + word + ")")));
        Write(a, "NOME");
        Write(b, "RUNS");
        FolderPdfSearch.Result Find(string query, bool stems = false) =>
            FolderSearchIndex.Find(area, query, true, stems, default, cache: cache);
        Assert.Equal(2, Find("nome OR runs").Pages.Count);
        Assert.Single(Find("base AND fixo NOT nome").Pages);
        Assert.Single(Find("\"nome fixo\"").Pages);
        Assert.Single(Find("NEAR(nome fixo, 1)").Pages);
        Assert.Empty(Find("NEAR(base fixo, 0)").Pages);
        Assert.Single(Find("running", true).Pages);
        Assert.Empty(Find("running").Pages);
        Assert.Throws<ArgumentException>(() => Find("nome AND ("));
        var stamp = File.GetLastWriteTimeUtc(a);
        Write(a, "RUA1");
        File.SetLastWriteTimeUtc(a, stamp);
        File.Delete(b);
        Assert.Empty(Find("nome OR runs").Pages);
        Assert.Equal(a, Assert.Single(Find("rua1").Pages).FilePath);
        File.WriteAllText(b, "ilegível");
        Assert.Single(Find("rua1").UnreadFiles);
        var window = new FolderSearchWindow(area, cache) { Left = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            ((CheckBox)window.FindName("Indexed")).IsChecked = true;
            ((TextBox)window.FindName("Phrase")).Text = "rua1 AND fixo";
            ((Button)window.FindName("Search")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var results = (DataGrid)window.FindName("Results");
            while (results.Items.Count == 0) await Task.Delay(20, timeout.Token);
            Assert.Equal(a, Assert.IsType<FolderPdfSearch.Hit>(results.Items[0]).FilePath);
        }
        finally { window.Close(); }
        FolderSearchIndex.Clear(area, true, cache);
        Assert.Empty(Directory.GetFiles(cache));
    });

    [Fact]
    public Task SearchLocalFoldersWithCaseWordBoundariesErrorsAndPageNavigation() => Sta(async () =>
    {
        using var f = new Fixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PDFStudioLocal.slnx"))) root = root.Parent;
        var area = Directory.CreateDirectory(Path.Combine(f.Folder, "busca")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(area, "Pasta com espaços")).FullName;
        var fixture = Path.Combine(root!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/font-state-spacing.pdf");
        File.Copy(fixture, Path.Combine(area, "a.pdf"));
        File.Copy(fixture, Path.Combine(nested, "b.PDF"));
        File.WriteAllText(Path.Combine(area, "invalido.pdf"), "Arquivo ilegível de controle.");
        var result = FolderPdfSearch.Find(area, "nome", true, true, false, default);
        Assert.Equal(2, result.FilesRead);
        Assert.Equal(2, result.Pages.Count);
        Assert.All(result.Pages, h => { Assert.Equal(1, h.Page); Assert.Equal(1, h.Count); Assert.Contains("NOME", h.Excerpt); });
        Assert.Single(result.UnreadFiles);
        Assert.Single(FolderPdfSearch.Find(area, "nom", false, false, false, default).Pages);
        Assert.Empty(FolderPdfSearch.Find(area, "nom", false, true, false, default).Pages);
        Assert.Empty(FolderPdfSearch.Find(area, "nome", false, true, true, default).Pages);
        Assert.Throws<OperationCanceledException>(() => FolderPdfSearch.Find(area, "nome", true, true, false, new CancellationToken(true)));
        var window = new FolderSearchWindow(area) { Left = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            var phrase = Assert.IsType<TextBox>(window.FindName("Phrase"));
            phrase.Text = "nome";
            var start = Assert.IsType<Button>(window.FindName("Search"));
            start.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var table = Assert.IsType<DataGrid>(window.FindName("Results"));
            var limit = DateTime.UtcNow.AddSeconds(15);
            while (table.Items.Count == 0 && DateTime.UtcNow < limit) await Task.Delay(30);
            Assert.Equal(2, table.Items.Count);
            table.SelectedIndex = 1;
            Assert.True(Assert.IsType<Button>(window.FindName("OpenPage")).IsEnabled);
            Assert.Equal(Path.Combine(nested, "b.PDF"), Assert.IsType<FolderPdfSearch.Hit>(table.SelectedItem).FilePath);
        }
        finally { window.Close(); }
    });
}
