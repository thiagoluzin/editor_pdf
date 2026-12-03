using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Core.JavaScript;

namespace PDFStudio.App;

public partial class AllJavaScriptsWindow : Window
{
    internal sealed class ScriptRow
    {
        public ScriptRow(PdfScriptEntry entry)
        {
            Entry = entry;
            Code = entry.Code;
        }

        public PdfScriptEntry Entry { get; }
        public string Code { get; set; }
        public string Header => Entry.Header;
    }

    private readonly string _source;
    private readonly Func<string, string?>? _chooseDestination;
    private ScriptRow[] _rows = [];
    private bool _syncing;

    internal AllJavaScriptsWindow(string source, Func<string, string?>? chooseDestination = null)
    {
        InitializeComponent();
        _source = Path.GetFullPath(source);
        _chooseDestination = chooseDestination;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);

        LoadScripts();
    }

    private void LoadScripts()
    {
        _rows = PdfActionsEngine.ReadAllScripts(_source, includeEmptySlots: true)
            .Select(e => new ScriptRow(e))
            .ToArray();
        ScriptsList.ItemsSource = _rows;
        if (_rows.Length > 0) ScriptsList.SelectedIndex = 0;
        StatusText.Text = $"{_rows.Length} ponto(s) de ação JavaScript carregado(s).";
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _syncing = true;
        try
        {
            if (ScriptsList.SelectedItem is ScriptRow row)
            {
                SelectedLabel.Text = row.Header;
                CodeEditor.IsEnabled = true;
                CodeEditor.Text = row.Code;
            }
            else
            {
                SelectedLabel.Text = "Selecione um gatilho à esquerda";
                CodeEditor.IsEnabled = false;
                CodeEditor.Text = string.Empty;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void CodeChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing || ScriptsList.SelectedItem is not ScriptRow row) return;
        row.Code = CodeEditor.Text ?? string.Empty;
    }

    private void SaveCopyClick(object sender, RoutedEventArgs e)
    {
        var suggested = Path.Combine(
            Path.GetDirectoryName(_source) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(_source) + "-scripts.pdf");
        string? destination = _chooseDestination is not null
            ? _chooseDestination(suggested)
            : AskDestination(suggested);
        if (string.IsNullOrWhiteSpace(destination)) return;

        var updated = _rows.Select(r => r.Entry with { Code = r.Code }).ToArray();
        PdfActionsEngine.SaveAllScripts(_source, destination, updated);
        StatusText.Text = $"Cópia salva em {Path.GetFileName(destination)}.";
    }

    private string? AskDestination(string suggested)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar cópia com ações JavaScript",
            Filter = "Documento PDF|*.pdf",
            FileName = Path.GetFileName(suggested),
            InitialDirectory = Path.GetDirectoryName(suggested)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
