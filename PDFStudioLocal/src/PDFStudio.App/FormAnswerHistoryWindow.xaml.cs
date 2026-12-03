using System.Windows;
using System.Windows.Controls;
using PDFStudio.App.Services;

namespace PDFStudio.App;

internal partial class FormAnswerHistoryWindow : Window
{
    private readonly DocumentHistory _history;
    private IReadOnlyList<DocumentHistory.FormAnswer> _answers = [];

    internal FormAnswerHistoryWindow(DocumentHistory history)
    {
        _history = history;
        InitializeComponent();
        Reload();
    }

    private void Reload()
    {
        _answers = _history.Read().FormAnswers ?? [];
        FilterEntries();
    }

    private void FilterEntries()
    {
        if (Entries is null) return;
        string query = Filter.Text.Trim();
        Entries.ItemsSource = _answers.Where(a => a is { Name: not null, Value: not null } &&
            (a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             a.Value.Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToArray();
    }

    private void FilterChanged(object sender, TextChangedEventArgs e) => FilterEntries();
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => Forget.IsEnabled = Entries.SelectedItems.Count > 0;

    private void ForgetSelected(object sender, RoutedEventArgs e)
    {
        var selected = Entries.SelectedItems.Cast<DocumentHistory.FormAnswer>().ToHashSet();
        if (selected.Count > 0) _history.ForgetFormAnswers(selected);
        Reload();
    }
}
