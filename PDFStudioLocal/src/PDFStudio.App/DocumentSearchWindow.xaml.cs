using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PDFStudio.Analysis;
using PDFStudio.App.Services;

namespace PDFStudio.App;

public partial class DocumentSearchWindow : Window
{
    private readonly string _source;
    private CancellationTokenSource? _pending;
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal DocumentContentSearch.Hit? Choice { get; private set; }
    internal DocumentSearchWindow(string source, string query, SearchPreferences? preferences = null)
    {
        InitializeComponent();
        var options = preferences ?? new SearchPreferences();
        Whole.IsChecked = options.WholeWords;
        Sensitive.IsChecked = options.MatchCase;
        Comments.IsChecked = options.Comments;
        Bookmarks.IsChecked = options.Bookmarks;
        _source = source;
        Phrase.Text = query;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Loaded += (_, _) => { Phrase.Focus(); Phrase.SelectAll(); };
        Closed += (_, _) => _pending?.Cancel();
    }
    private async void RunSearch(object sender, RoutedEventArgs e)
    {
        if (_pending is not null) { _pending.Cancel(); return; }
        Completion = SearchAsync();
        await Completion;
    }
    internal async Task SearchAsync()
    {
        if (_pending is not null) return;
        using var cancel = new CancellationTokenSource();
        _pending = cancel;
        var options = new DocumentContentSearch.Options(Phrase.Text, Pages.IsChecked == true, Comments.IsChecked == true,
            Bookmarks.IsChecked == true, Whole.IsChecked == true, Sensitive.IsChecked == true);
        Results.ItemsSource = null;
        Status.Text = "Pesquisando…";
        Find.Content = "Interromper";
        try
        {
            var hits = await Task.Run(() => DocumentContentSearch.Find(_source, options, cancel.Token), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Results.ItemsSource = hits;
            Results.SelectedIndex = hits.Count > 0 ? 0 : -1;
            Status.Text = $"{hits.Sum(h => h.Count)} ocorrência(s).";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { Status.Text = "Pesquisa interrompida."; }
        catch (Exception ex) { if (!cancel.IsCancellationRequested) Status.Text = ex.Message; }
        finally { _pending = null; Find.Content = "Pesquisar"; }
    }
    private void SelectRow(object sender, SelectionChangedEventArgs e) => OpenPage.IsEnabled = Results.SelectedItem is DocumentContentSearch.Hit { Page: > 0 };
    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Results, e.OriginalSource as DependencyObject) is DataGridRow) Open();
    }
    private void ResultsKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { Open(); e.Handled = true; } }
    private void Go(object sender, RoutedEventArgs e) => Open();
    private void Open()
    {
        if (Results.SelectedItem is not DocumentContentSearch.Hit { Page: > 0 } hit) return;
        Choice = hit;
        DialogResult = true;
    }
}
