using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public partial class FormDateEditor : UserControl
{
    private PdfFormField? _field;
    private bool _syncing;
    public event EventHandler<string>? DatePicked;

    public FormDateEditor()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SwitchField(IsLoaded ? DataContext as PdfFormField : null);
        Loaded += (_, _) => SwitchField(DataContext as PdfFormField);
        Unloaded += (_, _) => SwitchField(null);
    }

    private void SwitchField(PdfFormField? field)
    {
        if (_field == field) return;
        if (_field is not null) _field.PropertyChanged -= OnFieldChanged;
        _field = field;
        Picker.IsExpanded = false;
        if (_field is not null) _field.PropertyChanged += OnFieldChanged;
    }

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Picker.IsExpanded && e.PropertyName == nameof(PdfFormField.Value)) SyncDay(false);
    }

    private void OpenCalendar(object sender, RoutedEventArgs e) => SyncDay(true);

    private bool TryRead(out DateTime date, out CultureInfo culture)
    {
        culture = CultureInfo.CurrentCulture;
        date = default;
        if (_field?.DatePattern is not { } pattern) return false;
        if (DateTime.TryParseExact(_field.Value, pattern, culture, DateTimeStyles.AllowWhiteSpaces, out date)) return true;
        if (!DateTime.TryParseExact(_field.Value, pattern, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date)) return false;
        culture = CultureInfo.InvariantCulture;
        return true;
    }

    private void SyncDay(bool opening)
    {
        _syncing = true;
        try
        {
            bool complete = TryRead(out var date, out _);
            Month.SelectedDate = complete ? date.Date : null;
            if (complete || opening) Month.DisplayDate = complete ? date.Date : DateTime.Today;
        }
        finally { _syncing = false; }
    }

    private void PickDay(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && Month.SelectedDate is { } day) ApplyDay(day);
    }
    private void PickToday(object sender, RoutedEventArgs e) => ApplyDay(DateTime.Today);

    private void ApplyDay(DateTime day)
    {
        if (_field is not { CanFill: true, DatePattern: { } pattern }) return;
        bool complete = TryRead(out var prior, out var culture);
        DatePicked?.Invoke(this, (day.Date + (complete ? prior.TimeOfDay : TimeSpan.Zero)).ToString(pattern, culture));
        SyncDay(true);
    }
}
