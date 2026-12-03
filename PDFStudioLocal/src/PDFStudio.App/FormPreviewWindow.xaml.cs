using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using PDFStudio.App.ViewModels;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

internal partial class FormPreviewWindow : Window
{
    private readonly MainViewModel _trial;
    private bool _closeWhenIdle;

    internal FormPreviewWindow(MainViewModel trial)
    {
        _trial = trial;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .90);
        Fields.ItemsSource = new ListCollectionView(trial.FormFields) { Filter = f => f is PdfFormField { IsVisibleOnPage: true, IsFlattened: false } };
        DataContext = trial;
        trial.FocusFormValueRequested += FocusAnswer;
        trial.PropertyChanged += OnTrialChanged;
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsVisible && !_trial.IsBusy && Fields.SelectedItem is PdfFormField field)
        {
            _trial.SelectedFormField = field;
            _trial.Viewer?.GoToPage(field.PageIndex + 1);
        }
    }
    private void FocusAnswer(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (!IsVisible) return;
        if (Answer.IsVisible) Answer.Focus();
        else if (Toggle.IsVisible) Toggle.Focus();
        else if (Action.IsVisible) Action.Focus();
        else if (Choices.IsVisible) Choices.FocusOptions();
        else if (Password.IsVisible && Password.Content is PasswordBox password) password.Focus();
    });
    private void CycleFields(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift &&
            _trial.Viewer?.NavigateFormFields(Keyboard.Modifiers == ModifierKeys.Shift, _trial.SelectedFormField) == true)
        { e.Handled = true; FocusAnswer(this, EventArgs.Empty); }
    }
    private void ChoiceChanged(object? sender, (PdfFormField Field, IReadOnlyList<int> Indices) e)
    {
        if (e.Field == _trial.SelectedFormField) _trial.Viewer?.UpdateFormField(e.Field, "", false, choiceIndices: e.Indices);
    }
    private void DatePicked(object? sender, string value) => _trial.FormFieldEditValue = value;
    private void EditRichAnswer(object sender, RoutedEventArgs e) => RichFieldWindow.EditSelectedField(this, _trial);
    private async void Activate(object sender, RoutedEventArgs e)
    {
        if (_trial.SelectedFormField is { } field) await _trial.ActivateFormButtonAsync(field);
    }
    private void Finish(object sender, RoutedEventArgs e) => Close();
    private void OnTrialChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closeWhenIdle && e.PropertyName == nameof(_trial.IsBusy) && !_trial.IsBusy) Dispatcher.BeginInvoke(Close);
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_trial.IsBusy) { _closeWhenIdle = true; e.Cancel = true; }
    }
    protected override void OnClosed(EventArgs e)
    {
        _trial.FocusFormValueRequested -= FocusAnswer;
        _trial.PropertyChanged -= OnTrialChanged;
        base.OnClosed(e);
    }
}
