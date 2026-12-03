using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

public partial class PortfolioFieldsWindow : Window
{
    public sealed class Row
    {
        public string Key { get; init; } = "Campo" + Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "";
        public string Type { get; set; } = "Texto";
        public string Value { get; set; } = "";
    }
    private readonly ObservableCollection<Row> _rows = [];
    private string? _sort;
    public PdfPortfolio.Schema Schema { get; private set; }
    public Dictionary<string, string> Values { get; private set; } = [];

    public PortfolioFieldsWindow(string name, PdfPortfolio.Schema schema, IReadOnlyDictionary<string, string> values)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .9);
        FileTitle.Text = name;
        Schema = schema;
        _sort = schema.SortBy;
        Descending.IsChecked = schema.Descending;
        Types.ItemsSource = new[] { "Texto", "Número", "Data" };
        foreach (var field in schema.Fields) _rows.Add(new Row { Key = field.Key, Title = field.Title,
            Type = field.Type == "N" ? "Número" : field.Type == "D" ? "Data" : "Texto",
            Value = values.GetValueOrDefault(field.Key) ?? "" });
        Fields.ItemsSource = _rows;
        ShowSort();
    }

    private void AddField(object sender, RoutedEventArgs e)
    {
        var row = new Row { Title = $"Campo {_rows.Count + 1}" };
        _rows.Add(row);
        Fields.SelectedItem = row;
        Fields.ScrollIntoView(row);
        Fields.CurrentCell = new DataGridCellInfo(row, Fields.Columns[0]);
        Fields.BeginEdit();
    }

    private void RemoveField(object sender, RoutedEventArgs e)
    {
        if (Fields.SelectedItem is not Row selected) return;
        _rows.Remove(selected);
        if (_sort == selected.Key) _sort = null;
        ShowSort();
    }
    private void ChooseSort(object sender, RoutedEventArgs e)
    {
        if (Fields.SelectedItem is Row selected) _sort = selected.Key;
        ShowSort();
    }
    private void ShowSort()
    {
        var selected = _rows.FirstOrDefault(r => r.Key == _sort);
        SortName.Text = selected is null ? "Ordenação por nome" : $"Ordenar por {selected.Title}";
        Descending.IsEnabled = selected is not null;
    }
    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!Fields.CommitEdit(DataGridEditingUnit.Cell, true) || !Fields.CommitEdit(DataGridEditingUnit.Row, true)) return;
        try
        {
            var fields = _rows.Select(row => new PdfPortfolio.Field(row.Key, row.Title.Trim(),
                row.Type switch { "Data" => "D", "Número" => "N", _ => "S" })).ToArray();
            if (fields.Any(f => f.Title.Length == 0) || fields.Select(f => f.Title).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() != fields.Length)
                throw new ArgumentException("Use um nome diferente para cada campo.");
            foreach (var (row, field) in _rows.Zip(fields))
                if (!string.IsNullOrWhiteSpace(row.Value)) PdfPortfolio.FieldValue(field, row.Value);
            Values = _rows.Where(row => row.Value.Length > 0).ToDictionary(row => row.Key, row => row.Value);
            Schema = new PdfPortfolio.Schema(fields, _sort, Descending.IsChecked == true);
            DialogResult = true;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
