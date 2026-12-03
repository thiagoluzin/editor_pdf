using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

public partial class InkManagerWindow : Window
{
    internal sealed class InkRow : INotifyPropertyChanged
    {
        private bool _convertToProcess;
        private string _selectedAlias;
        private bool _convertAllActive;

        public InkRow(InkEntry entry, IReadOnlyList<string> aliasChoices)
        {
            Name = entry.Name;
            IsSpot = entry.IsSpot;
            KindLabel = entry.KindLabel;
            AliasChoices = aliasChoices;
            _convertToProcess = entry.ConvertToProcess;
            _selectedAlias = aliasChoices[0];
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Name { get; }
        public bool IsSpot { get; }
        public string KindLabel { get; }
        public IReadOnlyList<string> AliasChoices { get; }
        public bool CanEditSpotOptions => IsSpot && !_convertAllActive;
        public bool CanEditAlias => IsSpot && !_convertAllActive && !_convertToProcess;

        public bool ConvertToProcess
        {
            get => _convertToProcess;
            set
            {
                if (_convertToProcess == value) return;
                _convertToProcess = value;
                Notify(nameof(ConvertToProcess));
                Notify(nameof(CanEditAlias));
            }
        }

        public string SelectedAlias
        {
            get => _selectedAlias;
            set
            {
                if (_selectedAlias == value) return;
                _selectedAlias = value;
                Notify(nameof(SelectedAlias));
            }
        }

        public void SetConvertAll(bool active)
        {
            if (_convertAllActive == active) return;
            _convertAllActive = active;
            Notify(nameof(CanEditSpotOptions));
            Notify(nameof(CanEditAlias));
        }

        private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private const string NoAlias = "(Sem alias)";
    private readonly string _source;
    private readonly Func<string, string?>? _chooseDestination;
    private readonly CancellationTokenSource _cancel = new();
    private InkRow[] _rows = [];
    private Task _work = Task.CompletedTask;

    internal string? UpdatedPreviewPath { get; private set; }
    internal Task CurrentWork => _work;

    internal InkManagerWindow(string source, Func<string, string?>? chooseDestination = null)
    {
        InitializeComponent();
        _source = source;
        _chooseDestination = chooseDestination;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);
        Loaded += (_, _) => LoadInks();
        Closed += (_, _) =>
        {
            _cancel.Cancel();
            _cancel.Dispose();
        };
    }

    private void LoadInks()
    {
        var entries = InkManagerEngine.ReadInks(_source, _cancel.Token);
        var spotNames = entries.Where(e => e.IsSpot).Select(e => e.Name).ToArray();
        var processTargets = entries.Where(e => !e.IsSpot).Select(e => e.Name).ToArray();
        _rows = entries.Select(entry =>
        {
            var choices = new List<string> { NoAlias };
            choices.AddRange(spotNames.Where(s => !string.Equals(s, entry.Name, StringComparison.Ordinal)));
            choices.AddRange(processTargets);
            return new InkRow(entry, choices);
        }).ToArray();
        InksList.ItemsSource = _rows;
        StatusText.Text = spotNames.Length == 0
            ? "Nenhuma tinta especial (spot) encontrada neste documento."
            : $"{spotNames.Length} tinta(s) especial(is) encontrada(s).";
    }

    private void OnConvertAllChanged(object sender, RoutedEventArgs e)
    {
        bool all = ConvertAllSpots.IsChecked == true;
        foreach (var row in _rows)
            row.SetConvertAll(all);
    }

    internal InkManagerOptions BuildOptions()
    {
        bool convertAll = ConvertAllSpots.IsChecked == true;
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var convertedSpots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in _rows)
        {
            if (!row.IsSpot)
                continue;
            if (!convertAll && row.ConvertToProcess)
                convertedSpots.Add(row.Name);
            else if (!string.IsNullOrEmpty(row.SelectedAlias) && row.SelectedAlias != NoAlias)
                aliases[row.Name] = row.SelectedAlias;
        }
        return new InkManagerOptions(convertAll, aliases, convertedSpots);
    }

    private void ApplyClick(object sender, RoutedEventArgs e) => _work = ApplyAndCloseAsync();

    internal async Task ApplyAndCloseAsync()
    {
        var previewOut = Path.Combine(Path.GetTempPath(), $"pdfstudio-ink-preview-{Guid.NewGuid():N}.pdf");
        if (!await RunExportAsync(previewOut))
        {
            if (File.Exists(previewOut))
                File.Delete(previewOut);
            return;
        }
        UpdatedPreviewPath = previewOut;
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
            DialogResult = true;
        Close();
    }

    private void SaveCopyClick(object sender, RoutedEventArgs e)
    {
        var suggested = Path.Combine(
            Path.GetDirectoryName(_source) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(_source) + "-tintas.pdf");
        string? destination = _chooseDestination is not null
            ? _chooseDestination(suggested)
            : AskDestination(suggested);
        if (!string.IsNullOrWhiteSpace(destination))
            _work = RunExportAsync(destination);
    }

    private async Task<bool> RunExportAsync(string destination)
    {
        ApplyButton.IsEnabled = SaveCopyButton.IsEnabled = ConvertAllSpots.IsEnabled = false;
        StatusText.Text = "Aplicando mapeamento de tintas…";
        try
        {
            var options = BuildOptions();
            await Task.Run(() => InkManagerEngine.ApplyAsync(_source, destination, options, _cancel.Token), _cancel.Token);
            StatusText.Text = $"Concluído: {Path.GetFileName(destination)}";
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            return false;
        }
        finally
        {
            ApplyButton.IsEnabled = SaveCopyButton.IsEnabled = ConvertAllSpots.IsEnabled = true;
        }
    }

    private string? AskDestination(string suggested)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar cópia com gerenciador de tintas",
            Filter = "Documento PDF|*.pdf",
            FileName = Path.GetFileName(suggested),
            InitialDirectory = Path.GetDirectoryName(suggested)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
