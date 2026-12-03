using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public partial class FormChoiceEditor : UserControl
{
    private PdfFormField? _field;
    private bool _syncing;
    public event EventHandler<(PdfFormField Field, IReadOnlyList<int> Indices)>? ChoiceChanged;

    public FormChoiceEditor()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => BindField(IsLoaded ? DataContext as PdfFormField : null);
        Loaded += (_, _) => BindField(DataContext as PdfFormField);
        Unloaded += (_, _) => BindField(null);
    }

    public void FocusOptions()
    {
        if (_field?.IsDropDown == true) DropDown.Focus();
        else OptionsList.Focus();
    }

    private void BindField(PdfFormField? field)
    {
        if (_field is not null) _field.PropertyChanged -= OnFieldChanged;
        _field = field;
        if (field is not null) field.PropertyChanged += OnFieldChanged;
        _syncing = true;
        try
        {
            DropDown.Visibility = field?.IsDropDown == true ? Visibility.Visible : Visibility.Collapsed;
            OptionsList.Visibility = field is { IsChoice: true, IsDropDown: false } ? Visibility.Visible : Visibility.Collapsed;
            DropDown.ItemsSource = field?.IsDropDown == true ? field.Choices : null;
            OptionsList.ItemsSource = field is { IsChoice: true, IsDropDown: false } ? field.Choices : null;
            OptionsList.SelectionMode = field?.AllowsMultiple == true ? SelectionMode.Multiple : SelectionMode.Single;
        }
        finally { _syncing = false; }
        SyncSelection();
    }

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PdfFormField.ChoiceIndices)) SyncSelection();
    }

    private void SyncSelection()
    {
        if (_field is not { IsChoice: true } field) return;
        _syncing = true;
        try
        {
            var first = field.ChoiceIndices.FirstOrDefault(-1);
            if (field.IsDropDown) DropDown.SelectedIndex = first;
            else if (!field.AllowsMultiple) OptionsList.SelectedIndex = first;
            else
            {
                if (field.ChoiceIndices.Count == OptionsList.SelectedItems.Count &&
                    field.ChoiceIndices.All(i => OptionsList.SelectedItems.Contains(field.Choices[i]))) return;
                OptionsList.SelectedItems.Clear();
                foreach (var i in field.ChoiceIndices) OptionsList.SelectedItems.Add(field.Choices[i]);
            }
        }
        finally { _syncing = false; }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _field is not { IsChoice: true, CanFill: true } field) return;
        var selected = sender == DropDown ? DropDown.SelectedIndex : OptionsList.SelectedIndex;
        int[] indices;
        if (field.AllowsMultiple)
        {
            var items = OptionsList.SelectedItems.Cast<PdfChoiceOption>().ToHashSet(ReferenceEqualityComparer.Instance);
            indices = Enumerable.Range(0, field.Choices.Count).Where(i => items.Contains(field.Choices[i])).ToArray();
        }
        else indices = selected >= 0 ? [selected] : [];
        ChoiceChanged?.Invoke(this, (field, indices));
        if (!field.ChoiceIndices.SequenceEqual(indices)) SyncSelection();
    }
}
