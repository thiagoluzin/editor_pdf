using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Compliance;

namespace PDFStudio.App;

public partial class StructureRolesWindow : Window
{
    public sealed class Row
    {
        public string Alias { get; set; } = "";
        public string Target { get; set; } = "";
    }
    private readonly ObservableCollection<Row> _rows;
    internal Dictionary<string,string> Values { get; private set; } = new();

    internal StructureRolesWindow(IReadOnlyDictionary<string,string> roles)
    {
        InitializeComponent();
        Width = Math.Min(Width,SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height,SystemParameters.WorkArea.Height * .9);
        _rows = new(roles.OrderBy(p => p.Key,StringComparer.Ordinal).Select(p => new Row { Alias=p.Key,Target=p.Value }));
        Mappings.ItemsSource = _rows;
    }
    private void AddRow(object sender, RoutedEventArgs e)
    {
        var row = new Row();
        _rows.Add(row);
        Mappings.SelectedItem = row;
        Mappings.ScrollIntoView(row,Mappings.Columns[0]);
        Mappings.UpdateLayout();
        Mappings.Focus();
        Mappings.CurrentCell = new DataGridCellInfo(row,Mappings.Columns[0]);
        if (Mappings.Columns[0].GetCellContent(row)?.Parent is DataGridCell cell) cell.Focus();
        Mappings.BeginEdit();
    }
    private void RemoveRow(object sender, RoutedEventArgs e)
    {
        if (Mappings.SelectedItem is Row row) { Mappings.CancelEdit(); _rows.Remove(row); }
    }
    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!Mappings.CommitEdit(DataGridEditingUnit.Cell,true) || !Mappings.CommitEdit(DataGridEditingUnit.Row,true)) return;
        var values = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var row in _rows)
        {
            if (!values.TryAdd(row.Alias,row.Target))
            {
                ErrorMessage.Text = $"A tag {row.Alias} aparece mais de uma vez.";
                return;
            }
        }
        try { StructureRoleMap.Validate(values); }
        catch (InvalidDataException ex) { ErrorMessage.Text=ex.Message; return; }
        Values = values;
        DialogResult = true;
    }
}
