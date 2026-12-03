using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PDFStudio.Analysis;
using PDFStudio.App.Services;

namespace PDFStudio.App;

public partial class FolderSearchWindow : Window
{
    private CancellationTokenSource? _search;
    private IReadOnlyList<string> _unread = [];
    private readonly string? _indexDirectory;
    public FolderPdfSearch.Hit? SelectedHit { get; private set; }

    public FolderSearchWindow(string? initialFolder, string? indexDirectory = null) : this(initialFolder, new SearchPreferences(), indexDirectory) { }

    internal FolderSearchWindow(string? initialFolder, SearchPreferences preferences, string? indexDirectory = null)
    {
        _indexDirectory = indexDirectory;
        InitializeComponent();
        Whole.IsChecked = preferences.WholeWords;
        Sensitive.IsChecked = preferences.MatchCase;
        Recursive.IsChecked = preferences.Subfolders;
        Folder.Text = initialFolder ?? "";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Loaded += (_, _) => Phrase.Focus();
        Closed += (_, _) => _search?.Cancel();
        Results.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Results.SelectedItem is not null) { e.Handled = true; OpenSelected(); }
        };
    }

    private void ChangeMode(object sender, RoutedEventArgs e)
    {
        var indexed = Indexed.IsChecked == true;
        Whole.Visibility = Sensitive.Visibility = indexed ? Visibility.Collapsed : Visibility.Visible;
        IndexOptions.Visibility = indexed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearIndex(object sender, RoutedEventArgs e)
    {
        if (_search is not null || !System.IO.Directory.Exists(Folder.Text)) return;
        try
        {
            FolderSearchIndex.Clear(Folder.Text, Recursive.IsChecked == true, _indexDirectory);
            Results.ItemsSource = null;
            Failures.Visibility = Visibility.Collapsed;
            Status.Text = "Índice apagado.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        if (_search is not null) return;
        var picker = new OpenFolderDialog { Title = "Pasta de PDFs" };
        if (System.IO.Directory.Exists(Folder.Text)) picker.InitialDirectory = Folder.Text;
        if (picker.ShowDialog(this) == true) Folder.Text = picker.FolderName;
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        if (_search is { } running) { running.Cancel(); return; }
        if (string.IsNullOrWhiteSpace(Phrase.Text)) { Status.Text = "Digite uma palavra ou frase."; Phrase.Focus(); return; }
        if (!System.IO.Directory.Exists(Folder.Text)) { Status.Text = "Escolha uma pasta existente."; Folder.Focus(); return; }
        using var cts = new CancellationTokenSource();
        _search = cts;
        Search.Content = "Cancelar";
        Folder.IsEnabled = Phrase.IsEnabled = Recursive.IsEnabled = Whole.IsEnabled = Sensitive.IsEnabled = false;
        Indexed.IsEnabled = IndexOptions.IsEnabled = false;
        Results.ItemsSource = null;
        Failures.Visibility = Visibility.Collapsed;
        Status.Text = "Pesquisando…";
        string folder = Folder.Text, phrase = Phrase.Text;
        bool recursive = Recursive.IsChecked == true, whole = Whole.IsChecked == true, matchCase = Sensitive.IsChecked == true;
        bool indexed = Indexed.IsChecked == true, stems = Stems.IsChecked == true;
        var progress = new Progress<string>(file => { if (ReferenceEquals(_search, cts)) Status.Text = file; });
        try
        {
            var result = await Task.Run(() => indexed
                ? FolderSearchIndex.Find(folder, phrase, recursive, stems, cts.Token, progress, _indexDirectory)
                : FolderPdfSearch.Find(folder, phrase, recursive, whole, matchCase, cts.Token, progress), cts.Token);
            Results.ItemsSource = result.Pages;
            _unread = result.UnreadFiles;
            Failures.Visibility = _unread.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Status.Text = $"{result.Pages.Sum(p => p.Count)} ocorrência(s) em {result.Pages.Count} página(s). PDFs lidos: {result.FilesRead}.";
        }
        catch (OperationCanceledException) { Status.Text = "Pesquisa cancelada."; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            _search = null;
            Search.Content = "Pesquisar";
            Folder.IsEnabled = Phrase.IsEnabled = Recursive.IsEnabled = Whole.IsEnabled = Sensitive.IsEnabled = true;
            Indexed.IsEnabled = IndexOptions.IsEnabled = true;
        }
    }

    private void SelectRow(object sender, SelectionChangedEventArgs e) => OpenPage.IsEnabled = Results.SelectedItem is FolderPdfSearch.Hit;
    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Results, e.OriginalSource as DependencyObject) is DataGridRow) OpenSelected();
    }
    private void OpenSelection(object sender, RoutedEventArgs e) => OpenSelected();
    private void OpenSelected()
    {
        if (Results.SelectedItem is not FolderPdfSearch.Hit hit) return;
        SelectedHit = hit;
        DialogResult = true;
    }
    private void ShowFailures(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, string.Join(Environment.NewLine, _unread), "Arquivos e pastas que não puderam ser lidos");
}
