using System.Windows;
using System.Windows.Controls;

namespace PDFStudio.UI.Viewing;

public partial class PersonalDictionaryWindow : Window
{
    private readonly SpellingLanguage _language;
    private readonly string? _folder;

    public PersonalDictionaryWindow(SpellingLanguage language) : this(language, null) { }
    internal PersonalDictionaryWindow(SpellingLanguage language, string? folder)
    {
        InitializeComponent();
        _language = language;
        _folder = folder;
        Title += " · " + language.Title;
        Width = Math.Min(440, SystemParameters.WorkArea.Width * .92);
        Height = Math.Min(380, SystemParameters.WorkArea.Height * .88);
        RemoveButton.IsEnabled = false;
        Refresh(null);
    }

    private void Refresh(string? selected)
    {
        try
        {
            Entries.ItemsSource = SpellingDictionary.ListPersonal(_language, _folder);
            Entries.SelectedItem = selected;
            if (Entries.SelectedItem != null) Entries.ScrollIntoView(Entries.SelectedItem);
            Status.Text = Entries.Items.Count == 0 ? "Nenhuma palavra adicionada." : "";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void Add(object sender, RoutedEventArgs e)
    {
        try
        {
            var word = Word.Text.Trim();
            SpellingDictionary.Add(_language, word, _folder);
            Refresh(word.Normalize());
            Word.Clear();
            Word.Focus();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void SelectWord(object sender, SelectionChangedEventArgs e) => RemoveButton.IsEnabled = Entries.SelectedItem != null;
    private void Remove(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is not string word) return;
        try { SpellingDictionary.Remove(_language, word, _folder); Refresh(null); }
        catch (Exception error) { Status.Text = error.Message; }
    }
}
