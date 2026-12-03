using System.Windows;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;
using PDFStudio.App.Services;

namespace PDFStudio.App;

public partial class FindReplaceWindow : Window
{
    private readonly PdfViewerViewModel _viewer;
    private readonly int _currentPage;
    private CancellationTokenSource? _search;
    private IReadOnlyList<EditableTextMatch> _matches = [];

    internal FindReplaceWindow(PdfViewerViewModel viewer, SearchPreferences? preferences = null)
    {
        InitializeComponent();
        MatchCase.IsChecked = preferences?.MatchCase == true;
        WholeWords.IsChecked = preferences?.WholeWords == true;
        _viewer = viewer;
        _currentPage = viewer.CurrentPage - 1;
        Width = Math.Min(660, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(530, SystemParameters.WorkArea.Height * .92);
        Loaded += (_, _) => Query.Focus();
        Closed += (_, _) => _search?.Cancel();
        UpdateButtons();
    }

    private void QueryChanged(object sender, RoutedEventArgs e)
    {
        if (Results is null) return;
        _search?.Cancel();
        Results.ItemsSource = _matches = [];
        Status.Text = "";
        UpdateButtons();
    }

    private async void FindClick(object sender, RoutedEventArgs e) => await FindAsync();
    internal async Task FindAsync()
    {
        _search?.Cancel();
        using var search = new CancellationTokenSource();
        _search = search;
        UpdateButtons();
        Status.Text = "Pesquisando…";
        try
        {
            var pages = new List<PageModel>();
            var indices = CurrentOnly.IsChecked == true ? [_currentPage] : Enumerable.Range(0, _viewer.PageCount).ToArray();
            foreach (var index in indices)
                if (_viewer.GetPageModel(index) is { } page) pages.Add(page);
            var query = Query.Text;
            bool matchCase = MatchCase.IsChecked == true, whole = WholeWords.IsChecked == true;
            var hits = await Task.Run(() => ReplaceTextMatchesCommand.Find(pages, query, matchCase, whole, search.Token), search.Token);
            search.Token.ThrowIfCancellationRequested();
            Results.ItemsSource = _matches = hits;
            if (hits.Count > 0) Results.SelectedIndex = 0;
            Status.Text = hits.Count == 0 ? "Nenhuma ocorrência no texto editável." : $"{hits.Count} ocorrência(s).";
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            if (_search == search) _search = null;
            UpdateButtons();
        }
    }

    private void SelectionChanged(object sender, RoutedEventArgs e)
    {
        UpdateButtons();
        if (Results.SelectedItem is EditableTextMatch hit) _viewer.GoToPage(hit.Row.Page.PageIndex + 1);
    }

    private void UpdateButtons()
    {
        if (All is null) return;
        FindButton.IsEnabled = Query.Text.Length > 0 && _search is null;
        One.IsEnabled = Results.SelectedItems.Count > 0 && _search is null;
        All.IsEnabled = _matches.Count > 0 && _search is null;
    }

    private void ReplaceSelection(object sender, RoutedEventArgs e) => Apply(Results.SelectedItems.Cast<EditableTextMatch>().ToArray());
    private void ReplaceAll(object sender, RoutedEventArgs e) => Apply(_matches);
    private void Apply(IReadOnlyList<EditableTextMatch> hits)
    {
        try
        {
            int count = _viewer.ReplaceTextMatches(hits, Replacement.Text, AllowLayoutChange.IsChecked == true);
            Results.ItemsSource = _matches = [];
            Status.Text = $"{count} ocorrência(s) substituída(s).";
            UpdateButtons();
        }
        catch (InvalidOperationException ex) { Status.Text = ex.Message; }
    }
}
