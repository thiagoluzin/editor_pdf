using System.Windows;
using System.Windows.Controls;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

internal partial class SignatureFieldLockWindow : Window
{
    internal SignatureFieldLock? Rule { get; private set; }

    internal SignatureFieldLockWindow(PdfFormField field, IEnumerable<PdfFormField> fields)
    {
        InitializeComponent();
        Title = $"Bloqueio após assinar · {field.Name}";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .90);
        var rule = field.SignatureLock;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var f in fields.Where(f => !f.HasGeneratedName))
        {
            names.Add(f.Name);
            for (int at = f.Name.IndexOf('.'); at >= 0; at = f.Name.IndexOf('.', at + 1)) names.Add(f.Name[..at]);
        }
        names.UnionWith(rule?.Names ?? []);
        FieldNames.ItemsSource = names;
        Mode.SelectedIndex = rule?.Action switch { FieldLockAction.All => 1, FieldLockAction.Include => 2, FieldLockAction.Exclude => 3, _ => 0 };
        foreach (var name in rule?.Names ?? []) FieldNames.SelectedItems.Add(name);
        UpdateSelection();
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();
    private void NamesChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();
    private void UpdateSelection()
    {
        if (FieldNames is null || Apply is null) return;
        FieldNames.IsEnabled = Mode.SelectedIndex >= 2;
        Apply.IsEnabled = !FieldNames.IsEnabled || FieldNames.SelectedItems.Count > 0;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        var names = FieldNames.SelectedItems.Cast<string>().Order(StringComparer.Ordinal).ToArray();
        Rule = Mode.SelectedIndex switch
        {
            1 => new(FieldLockAction.All, []), 2 => new(FieldLockAction.Include, names),
            3 => new(FieldLockAction.Exclude, names), _ => null
        };
        DialogResult = true;
    }
}
