using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;

namespace PDFStudio.UI.Viewing;

public partial class SpellingWindow : Window
{
    private readonly TextBoxBase _editor;
    private CancellationTokenSource? _pending;
    private SpellingIssue? _issue;
    private SpellingBuffer? _buffer;

    internal SpellingWindow(TextBoxBase editor)
    {
        _editor = editor;
        InitializeComponent();
        Width = Math.Min(560, SystemParameters.WorkArea.Width * .92);
        Height = Math.Min(370, SystemParameters.WorkArea.Height * .88);
        var languages = SpellingLanguage.Available();
        LanguageBox.ItemsSource = languages;
        LanguageBox.SelectedItem = languages.FirstOrDefault(l => l.Code == SpellingReview.GetPreferences(editor).Language) ?? languages.FirstOrDefault();
        if (LanguageBox.SelectedItem is null) { SetIssue(null); Status.Text = "Os dicionários de ortografia não foram encontrados na instalação."; }
        Closed += (_, _) => { _pending?.Cancel(); _pending = null; };
    }

    private async void ChangeLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageBox.SelectedItem is SpellingLanguage) await FindNext(0);
    }

    private async Task FindNext(int start)
    {
        _pending?.Cancel();
        using var pending = new CancellationTokenSource();
        _pending = pending;
        SetIssue(null);
        Status.Text = "Verificando ortografia…";
        try
        {
            var language = (SpellingLanguage)LanguageBox.SelectedItem;
            var buffer = new SpellingBuffer(_editor);
            var issue = await Task.Run(() => SpellingDictionary.Next(language, buffer.Text, start, pending.Token));
            if (pending.IsCancellationRequested) return;
            _buffer = buffer;
            SetIssue(issue);
            Status.Text = issue is null ? "Revisão concluída." : $"Palavra a conferir: {issue.Word}";
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex) { if (!pending.IsCancellationRequested) Status.Text = ex.Message; }
        finally { if (ReferenceEquals(_pending, pending)) _pending = null; }
    }

    private void SetIssue(SpellingIssue? issue)
    {
        _issue = issue;
        ContextText.Inlines.Clear();
        ContextText.Visibility = issue is null ? Visibility.Collapsed : Visibility.Visible;
        if (issue is not null && _buffer is not null)
        {
            var content = _buffer.Text;
            var start = Math.Max(0, issue.Start - 60);
            var end = Math.Min(content.Length, issue.Start + issue.Word.Length + 60);
            if (start > 0 && char.IsLowSurrogate(content[start])) start--;
            if (end < content.Length && char.IsLowSurrogate(content[end])) end++;
            ContextText.Inlines.Add(new Run((start > 0 ? "…" : "") + content[start..issue.Start]));
            ContextText.Inlines.Add(new Bold(new Run(issue.Word)));
            ContextText.Inlines.Add(new Run(content[(issue.Start + issue.Word.Length)..end] + (end < content.Length ? "…" : "")));
        }
        Suggestions.ItemsSource = issue?.Suggestions;
        Suggestions.SelectedIndex = issue?.Suggestions.Length > 0 ? 0 : -1;
        Correction.Text = Suggestions.SelectedItem as string ?? issue?.Word ?? "";
        IgnoreButton.IsEnabled = LearnButton.IsEnabled = Correction.IsEnabled = issue is not null;
        ReplaceButton.IsEnabled = issue is not null && Correction.Text.Length > 0 && Correction.Text != issue.Word;
    }

    private void ChooseSuggestion(object sender, SelectionChangedEventArgs e)
    {
        if (Suggestions.SelectedItem is string replacement) Correction.Text = replacement;
    }
    private void CorrectionChanged(object sender, TextChangedEventArgs e)
    {
        if (ReplaceButton is not null) ReplaceButton.IsEnabled = _issue is not null && Correction.Text.Length > 0 && Correction.Text != _issue.Word;
    }
    private async void IgnoreWord(object sender, RoutedEventArgs e)
    {
        if (_issue is { } issue) await FindNext(issue.Start + issue.Word.Length);
    }
    private async void LearnWord(object sender, RoutedEventArgs e)
    {
        if (_issue is not { } issue) return;
        try { SpellingDictionary.Add((SpellingLanguage)LanguageBox.SelectedItem, issue.Word); await FindNext(issue.Start + issue.Word.Length); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    private async void ReplaceWord(object sender, RoutedEventArgs e)
    {
        if (_issue is not { } issue || _buffer is null || !ReplaceButton.IsEnabled) return;
        var replacement = Correction.Text;
        try
        {
            var buffer = new SpellingBuffer(_editor);
            if (buffer.Text != _buffer.Text) { await FindNext(0); return; }
            buffer.Replace(issue, replacement);
            await FindNext(issue.Start + replacement.Length);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}

public static class SpellingReview
{
    public static readonly DependencyProperty PreferencesProperty = DependencyProperty.RegisterAttached(
        "Preferences", typeof(SpellingPreferences), typeof(SpellingReview),
        new FrameworkPropertyMetadata(new SpellingPreferences(), FrameworkPropertyMetadataOptions.Inherits,
            (element, _) => (element.GetValue(LiveProperty) as LiveSpelling)?.Refresh()));
    public static SpellingPreferences GetPreferences(DependencyObject element) =>
        element.GetValue(PreferencesProperty) as SpellingPreferences ?? (SpellingPreferences)PreferencesProperty.DefaultMetadata.DefaultValue;
    public static void SetPreferences(DependencyObject element, SpellingPreferences value) => element.SetValue(PreferencesProperty, value);
    private static readonly DependencyProperty LiveProperty = DependencyProperty.RegisterAttached("Live", typeof(LiveSpelling), typeof(SpellingReview));
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SpellingReview), new PropertyMetadata(false, Changed));
    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);
    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBoxBase editor) return;
        if ((bool)e.NewValue)
        {
            editor.PreviewKeyDown += OnKey;
            editor.SetValue(LiveProperty, new LiveSpelling(editor));
        }
        else
        {
            editor.PreviewKeyDown -= OnKey;
            (editor.GetValue(LiveProperty) as LiveSpelling)?.Dispose();
            editor.ClearValue(LiveProperty);
        }
    }
    private static void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F7 || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        Open((TextBoxBase)sender);
    }
    public static void Open(TextBoxBase editor)
    {
        if (!editor.IsEnabled || editor.IsReadOnly) return;
        new SpellingWindow(editor) { Owner = Window.GetWindow(editor) }.ShowDialog();
        (editor.GetValue(LiveProperty) as LiveSpelling)?.Refresh();
        editor.Focus();
    }
}
