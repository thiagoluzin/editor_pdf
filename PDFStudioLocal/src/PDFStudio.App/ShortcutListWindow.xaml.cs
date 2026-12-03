using System.Windows;
using System.Windows.Controls;

namespace PDFStudio.App;

public partial class ShortcutListWindow : Window
{
    public sealed record Row(string Keys, string Action, string Section);
    private readonly IReadOnlyList<Row> _rows;
    internal ShortcutListWindow(IReadOnlyList<Row> rows)
    {
        _rows = rows;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .90);
        Shortcuts.ItemsSource = rows;
        Loaded += (_, _) => Filter.Focus();
    }
    private void FilterRows(object sender, TextChangedEventArgs e)
    {
        if (Shortcuts is null) return;
        string text = Filter.Text.Trim();
        Shortcuts.ItemsSource = _rows.Where(row => row.Action.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
            row.Keys.Contains(text, StringComparison.OrdinalIgnoreCase) || row.Section.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
    }
}
