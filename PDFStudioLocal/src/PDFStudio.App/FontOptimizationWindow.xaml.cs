using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

public partial class FontOptimizationWindow : Window
{
    internal sealed class FontRow : INotifyPropertyChanged
    {
        private bool _removeEmbedding;

        public FontRow(EmbeddedFontInfo info)
        {
            FontName = info.FontName;
            Subtype = info.Subtype;
            StatusLabel = info.StatusLabel;
            SizeLabel = info.SizeLabel;
            IsEmbedded = info.IsEmbedded;
            EmbeddedBytes = info.EmbeddedBytes;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string FontName { get; }
        public string Subtype { get; }
        public string StatusLabel { get; }
        public string SizeLabel { get; }
        public bool IsEmbedded { get; }
        public long EmbeddedBytes { get; }

        public bool RemoveEmbedding
        {
            get => _removeEmbedding;
            set
            {
                if (_removeEmbedding == value) return;
                _removeEmbedding = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RemoveEmbedding)));
            }
        }
    }

    private readonly string _source;
    private readonly Func<string, string?>? _chooseDestination;
    private readonly CancellationTokenSource _cancel = new();
    private FontRow[] _rows = [];
    private Task _work = Task.CompletedTask;
    private bool _closing;

    internal Task CurrentWork => _work;

    internal FontOptimizationWindow(string source, Func<string, string?>? chooseDestination = null)
    {
        InitializeComponent();
        _source = source;
        _chooseDestination = chooseDestination;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);
        Loaded += (_, _) => _work = LoadFontsAsync();
        Closing += OnClosing;
        Closed += (_, _) => _cancel.Dispose();
    }

    private async Task LoadFontsAsync()
    {
        SummaryText.Text = "Analisando fontes incorporadas no PDF…";
        UnembedButton.IsEnabled = SelectAllEmbeddedButton.IsEnabled = false;
        try
        {
            var inspected = await Task.Run(() => FontOptimizer.InspectFonts(_source, _cancel.Token), _cancel.Token);
            if (_closing) return;
            _rows = inspected.Select(f => new FontRow(f)).ToArray();
            FontsList.ItemsSource = _rows;
            int embeddedCount = _rows.Count(r => r.IsEmbedded);
            SummaryText.Text = embeddedCount > 0
                ? $"Foram encontradas {_rows.Length} fonte(s), sendo {embeddedCount} incorporada(s)."
                : $"Foram encontradas {_rows.Length} fonte(s); nenhuma incorporada para remover.";
            UnembedButton.IsEnabled = SelectAllEmbeddedButton.IsEnabled = embeddedCount > 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SummaryText.Text = ex.Message; }
    }

    private void SelectAllEmbeddedClick(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows)
        {
            if (row.IsEmbedded)
                row.RemoveEmbedding = true;
        }
    }

    private void UnembedClick(object sender, RoutedEventArgs e)
    {
        var selected = _rows.Where(r => r.IsEmbedded && r.RemoveEmbedding)
            .Select(r => r.FontName)
            .ToHashSet(StringComparer.Ordinal);
        if (selected.Count == 0)
        {
            StatusText.Text = "Selecione ao menos uma fonte incorporada para remover.";
            return;
        }

        var suggested = Path.Combine(
            Path.GetDirectoryName(_source) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(_source) + "-fontes-otimizadas.pdf");
        string? destination = _chooseDestination is not null
            ? _chooseDestination(suggested)
            : AskDestination(suggested);
        if (string.IsNullOrWhiteSpace(destination)) return;

        _work = SaveUnembeddedCopyAsync(destination, selected);
    }

    private async Task SaveUnembeddedCopyAsync(string destination, HashSet<string> selected)
    {
        UnembedButton.IsEnabled = SelectAllEmbeddedButton.IsEnabled = false;
        StatusText.Text = "Removendo incorporação de fontes e compactando PDF…";
        try
        {
            var report = await Task.Run(
                () => FontOptimizer.UnembedFonts(_source, destination, selected, _cancel.Token),
                _cancel.Token);
            if (_closing) return;
            StatusText.Text =
                $"{report.UnembeddedCount} fonte(s) desincorporada(s). Tamanho: {report.BytesBefore} -> {report.BytesAfter} bytes ({report.BytesSaved} bytes economizados).";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally
        {
            if (!_closing)
                UnembedButton.IsEnabled = SelectAllEmbeddedButton.IsEnabled = _rows.Any(r => r.IsEmbedded);
        }
    }

    private string? AskDestination(string suggested)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar cópia com fontes otimizadas",
            Filter = "Documento PDF|*.pdf",
            FileName = Path.GetFileName(suggested),
            InitialDirectory = Path.GetDirectoryName(suggested)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        _closing = true;
        if (_work.IsCompleted) return;
        e.Cancel = true;
        if (!_cancel.IsCancellationRequested) _cancel.Cancel();
        await _work;
        Close();
    }
}
