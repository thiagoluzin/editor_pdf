using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PDFStudio.App;

public partial class RedactionCodesWindow : Window
{
    internal static readonly string[] Foia = ["(b)(1)", "(b)(2)", "(b)(3)", "(b)(4)", "(b)(5)", "(b)(6)",
        "(b)(7)(A)", "(b)(7)(B)", "(b)(7)(C)", "(b)(7)(D)", "(b)(7)(E)", "(b)(7)(F)", "(b)(8)", "(b)(9)"];
    private static readonly string[] PrivacyAct = ["(d)(5)", "(j)(1)", "(j)(2)", "(k)(1)", "(k)(2)", "(k)(3)", "(k)(4)", "(k)(5)", "(k)(6)", "(k)(7)"];
    private bool _setting;
    internal string[] Codes { get; private set; } = [];
    internal string[] SelectedCodes => Codes.Where(code => CodeList.SelectedItems.Contains(code)).ToArray();

    internal RedactionCodesWindow(string[] codes, string[] selected)
    {
        InitializeComponent();
        Width = Math.Min(550, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(480, SystemParameters.WorkArea.Height * .92);
        SetCodes(string.Join(Environment.NewLine, codes), selected);
    }

    private void SetCodes(string lines, string[] selected)
    {
        var codes = lines.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        _setting = true;
        try
        {
            if (CodeLines.Text != lines) CodeLines.Text = lines;
            Codes = codes;
            Preset.SelectedIndex = codes.SequenceEqual(Foia) ? 1 : codes.SequenceEqual(PrivacyAct) ? 2 : 0;
            CodeList.ItemsSource = codes;
            foreach (var code in selected.Where(code => codes.Contains(code))) CodeList.SelectedItems.Add(code);
            Feedback.Text = "";
        }
        finally { _setting = false; }
    }

    private void ChangeSet(object sender, SelectionChangedEventArgs e)
    {
        if (_setting || CodeLines is null || Preset.SelectedIndex < 0) return;
        var codes = Preset.SelectedIndex switch { 1 => Foia, 2 => PrivacyAct, _ => Array.Empty<string>() };
        SetCodes(string.Join(Environment.NewLine, codes), []);
    }

    private void EditSet(object sender, TextChangedEventArgs e)
    {
        if (!_setting && CodeList is not null) SetCodes(CodeLines.Text, SelectedCodes);
    }

    private const string Filter = "Conjunto de códigos (texto UTF-8)|*.txt";
    private void Import(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Filter };
        if (dialog.ShowDialog(this) != true) return;
        try { ImportSet(dialog.FileName); }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }
    internal void ImportSet(string path) => SetCodes(File.ReadAllText(path, new System.Text.UTF8Encoding(false, true)), []);

    private void Export(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = Filter, DefaultExt = ".txt", FileName = "Códigos de tarja" };
        if (dialog.ShowDialog(this) != true) return;
        try { ExportSet(dialog.FileName); }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }
    internal void ExportSet(string path)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".codigos-{Guid.NewGuid():N}.tmp");
        try { File.WriteAllLines(temporary, Codes); File.Move(temporary, path, true); }
        finally { File.Delete(temporary); }
    }

    private void Apply(object sender, RoutedEventArgs e) => DialogResult = true;
}
