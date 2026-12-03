using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using Serilog;

namespace PDFStudio.UI.Split;

/// <summary>
/// View-model da janela de divisão de PDF (<see cref="SplitPipeline"/>).
/// Mantém prévia ao vivo do plano calculado pelo <see cref="SplitPlanner"/>,
/// suporta os 4 modos (faixas, N páginas, 1 por página e marcadores) e executa
/// a divisão assíncrona com progresso e cancelamento.
/// </summary>
public sealed class SplitViewModel : ObservableObject, IDisposable
{
    private readonly ISplitPipeline _pipeline;
    private readonly IQpdfTool _qpdf;
    private readonly ISplitFileDialog _dialog;
    private readonly List<PdfBookmark> _bookmarks = [];

    private CancellationTokenSource? _cts;
    private string? _sourcePath;
    private string? _displayPath;
    private bool _hasUnsavedEdits;
    private int _pageCount;
    private int _bookmarkCount;
    private SplitMode _selectedMode = SplitMode.Range;
    private string _megabytes = "10";
    private long[]? _pageBytes;
    private CancellationTokenSource? _measurement;
    private string? _measurementError;
    private bool _initializing;
    private string _rangeSpec = "1";
    private string _pagesPerFileText = "2";
    private string _bookmarkLevelText = "1";
    private string _outputDirectory = string.Empty;
    private string _namePattern = "documento_parte_{n}.pdf";
    private bool _overwrite;
    private bool _isBusy;
    private int _progressCurrent;
    private int _progressTotal = 1;
    private string _statusText = "Escolha um PDF e configure como dividir.";
    private SplitPlan? _currentPlan;

    public SplitViewModel(ISplitPipeline pipeline, IQpdfTool qpdf, ISplitFileDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(qpdf);
        ArgumentNullException.ThrowIfNull(dialog);

        _pipeline = pipeline;
        _qpdf = qpdf;
        _dialog = dialog;

        BrowseSourceCommand = new RelayCommand(BrowseSource, () => !IsBusy);
        BrowseOutputFolderCommand = new RelayCommand(BrowseOutputFolder, () => !IsBusy);
        SplitCommand = new AsyncRelayCommand(SplitAsync, CanSplit);
        SplitSeveralCommand = new AsyncRelayCommand(SplitSeveralAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
    }

    public ObservableCollection<SplitPart> PreviewParts { get; } = [];
    public ObservableCollection<string> ValidationMessages { get; } = [];
    public ObservableCollection<SplitPartReport> ReportItems { get; } = [];

    public IRelayCommand BrowseSourceCommand { get; }
    public IRelayCommand BrowseOutputFolderCommand { get; }
    public IAsyncRelayCommand SplitCommand { get; }
    public IAsyncRelayCommand SplitSeveralCommand { get; }
    public IRelayCommand CancelCommand { get; }

    public string? SourcePath
    {
        get => _sourcePath;
        private set => SetProperty(ref _sourcePath, value);
    }

    public string? DisplayPath
    {
        get => _displayPath;
        private set
        {
            if (SetProperty(ref _displayPath, value))
            {
                OnPropertyChanged(nameof(SourceSummary));
            }
        }
    }

    public bool HasUnsavedEdits
    {
        get => _hasUnsavedEdits;
        private set
        {
            if (SetProperty(ref _hasUnsavedEdits, value))
            {
                OnPropertyChanged(nameof(HasUnsavedWarning));
            }
        }
    }

    public bool HasUnsavedWarning => HasUnsavedEdits;

    public int PageCount
    {
        get => _pageCount;
        private set
        {
            if (SetProperty(ref _pageCount, value))
            {
                OnPropertyChanged(nameof(SourceSummary));
            }
        }
    }

    public int BookmarkCount
    {
        get => _bookmarkCount;
        private set
        {
            if (SetProperty(ref _bookmarkCount, value))
            {
                OnPropertyChanged(nameof(SourceSummary));
            }
        }
    }

    public string SourceSummary => string.IsNullOrWhiteSpace(DisplayPath)
        ? "Nenhum PDF selecionado."
        : $"{Path.GetFileName(DisplayPath)} ({PageCount} página(s), {BookmarkCount} marcador(es))";

    public SplitMode SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (SetProperty(ref _selectedMode, value))
            {
                OnPropertyChanged(nameof(IsRangeMode));
                OnPropertyChanged(nameof(IsFixedSizeMode));
                OnPropertyChanged(nameof(IsOnePerPageMode));
                OnPropertyChanged(nameof(IsBookmarkMode));
                OnPropertyChanged(nameof(IsFileSizeMode));
                RebuildPlan();
            }
        }
    }

    public bool IsRangeMode
    {
        get => SelectedMode == SplitMode.Range;
        set { if (value) SelectedMode = SplitMode.Range; }
    }

    public bool IsFixedSizeMode
    {
        get => SelectedMode == SplitMode.FixedSize;
        set { if (value) SelectedMode = SplitMode.FixedSize; }
    }

    public bool IsOnePerPageMode
    {
        get => SelectedMode == SplitMode.OnePerPage;
        set { if (value) SelectedMode = SplitMode.OnePerPage; }
    }

    public bool IsBookmarkMode
    {
        get => SelectedMode == SplitMode.Bookmark;
        set { if (value) SelectedMode = SplitMode.Bookmark; }
    }

    public string RangeSpec
    {
        get => _rangeSpec;
        set { if (SetProperty(ref _rangeSpec, value)) RebuildPlan(); }
    }

    public bool IsFileSizeMode
    {
        get => SelectedMode == SplitMode.FileSize;
        set { if (value) SelectedMode = SplitMode.FileSize; }
    }
    public string Megabytes
    {
        get => _megabytes;
        set { if (SetProperty(ref _megabytes, value)) RebuildPlan(); }
    }

    private async Task MeasureAsync(string source, int count, CancellationTokenSource measurement)
    {
        try
        {
            var values = await Task.Run(() => SplitPipeline.MeasurePageFiles(_qpdf, source, count, measurement.Token));
            if (_measurement == measurement) _pageBytes = values;
        }
        catch (OperationCanceledException) when (measurement.IsCancellationRequested) { }
        catch (Exception ex) { if (_measurement == measurement) _measurementError = ex.Message; }
        finally
        {
            if (_measurement == measurement) { _measurement = null; RebuildPlan(); }
            measurement.Dispose();
        }
    }

    private void ResetMeasurement()
    {
        var previous = _measurement;
        _measurement = null;
        previous?.Cancel();
        _pageBytes = null;
        _measurementError = null;
    }

    public string PagesPerFileText
    {
        get => _pagesPerFileText;
        set { if (SetProperty(ref _pagesPerFileText, value)) RebuildPlan(); }
    }

    public string BookmarkLevelText
    {
        get => _bookmarkLevelText;
        set { if (SetProperty(ref _bookmarkLevelText, value)) RebuildPlan(); }
    }

    public string OutputDirectory
    {
        get => _outputDirectory;
        set { if (SetProperty(ref _outputDirectory, value)) RebuildPlan(); }
    }

    public string NamePattern
    {
        get => _namePattern;
        set { if (SetProperty(ref _namePattern, value)) RebuildPlan(); }
    }

    public bool Overwrite
    {
        get => _overwrite;
        set { if (SetProperty(ref _overwrite, value)) RebuildPlan(); }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                BrowseSourceCommand.NotifyCanExecuteChanged();
                BrowseOutputFolderCommand.NotifyCanExecuteChanged();
                SplitCommand.NotifyCanExecuteChanged();
                SplitSeveralCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public int ProgressCurrent
    {
        get => _progressCurrent;
        private set => SetProperty(ref _progressCurrent, value);
    }

    public int ProgressTotal
    {
        get => _progressTotal;
        private set => SetProperty(ref _progressTotal, Math.Max(1, value));
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public SplitPlan? CurrentPlan
    {
        get => _currentPlan;
        private set
        {
            if (SetProperty(ref _currentPlan, value))
            {
                SplitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// Inicializa o painel com um PDF já aberto (ou selecionado manualmente).
    /// </summary>
    public void Initialize(string? sourcePath, string? displayPath = null, bool hasUnsavedEdits = false)
    {
        _initializing = true;
        ResetMeasurement();
        ReportItems.Clear();
        _bookmarks.Clear();

        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            SourcePath = null;
            DisplayPath = null;
            HasUnsavedEdits = false;
            PageCount = 0;
            BookmarkCount = 0;
            CurrentPlan = null;
            PreviewParts.Clear();
            ValidationMessages.Clear();
            StatusText = "Selecione um arquivo PDF para dividir.";
            _initializing = false;
            return;
        }

        SourcePath = sourcePath;
        DisplayPath = string.IsNullOrWhiteSpace(displayPath) ? sourcePath : displayPath;
        HasUnsavedEdits = hasUnsavedEdits;

        try
        {
            PageCount = _qpdf.PageCount(sourcePath);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao contar páginas para divisão em {Arquivo}", sourcePath);
            PageCount = 0;
            StatusText = $"Não foi possível ler as páginas: {ex.Message}";
        }

        try
        {
            var outline = PdfOutlineReader.ReadFile(sourcePath);
            _bookmarks.AddRange(outline.Items);
            BookmarkCount = _bookmarks.Count;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Falha ao ler marcadores para divisão em {Arquivo}", sourcePath);
            BookmarkCount = 0;
        }

        var referencePath = DisplayPath ?? sourcePath;
        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            OutputDirectory = Path.GetDirectoryName(referencePath)
                ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        var baseName = Path.GetFileNameWithoutExtension(referencePath);
        if (!string.IsNullOrWhiteSpace(baseName))
        {
            NamePattern = $"{baseName}_parte_{{n}}.pdf";
        }

        RangeSpec = PageCount > 1 ? $"1-{PageCount}" : "1";
        _initializing = false;
        RebuildPlan();
    }

    public void RebuildPlan()
    {
        if (_initializing) return;
        PreviewParts.Clear();
        ValidationMessages.Clear();

        if (string.IsNullOrWhiteSpace(SourcePath) || PageCount <= 0)
        {
            CurrentPlan = null;
            SplitCommand.NotifyCanExecuteChanged();
            return;
        }

        if (IsFileSizeMode && _pageBytes is null)
        {
            CurrentPlan = null;
            StatusText = _measurementError ?? "Medindo o tamanho das páginas…";
            if (_measurement is null && _measurementError is null)
            {
                _measurement = new CancellationTokenSource();
                _ = MeasureAsync(SourcePath, PageCount, _measurement);
            }
            return;
        }
        var plan = SplitPlanner.Plan(ReadOptions(), PageCount, _bookmarks, _pageBytes);
        CurrentPlan = plan;

        foreach (var part in plan.Parts)
        {
            PreviewParts.Add(part);
        }

        foreach (var err in plan.Errors)
        {
            ValidationMessages.Add($"Erro: {err}");
        }

        foreach (var warn in plan.Warnings)
        {
            ValidationMessages.Add($"Aviso: {warn}");
        }

        StatusText = plan.HasErrors
            ? $"Corrija os erros acima antes de dividir ({plan.Errors.Count} erro(s))."
            : $"{plan.PartCount} arquivo(s) pronto(s) para gerar.";

        SplitCommand.NotifyCanExecuteChanged();
    }

    private SplitOptions ReadOptions()
    {
        bool valid = decimal.TryParse(Megabytes.Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out decimal mb) && mb > 0 && mb <= long.MaxValue / 1000000m;
        return new SplitOptions(SelectedMode, OutputDirectory, NamePattern, RangeSpec,
            int.TryParse(PagesPerFileText, out int pages) ? pages : 0, int.TryParse(BookmarkLevelText, out int level) ? level : 1,
            Overwrite, HasUnsavedEdits, valid ? (long)(mb * 1000000m) : 0);
    }

    private async Task SplitSeveralAsync()
    {
        if (_dialog.SelectPdfs() is not { Count: > 0 } files || _dialog.SelectOutputFolder() is not { Length: > 0 } folder) return;
        var options = ReadOptions() with { OutputDirectory = folder };
        var inputs = files.Distinct(StringComparer.OrdinalIgnoreCase).Select(file => (Name: Path.GetFileNameWithoutExtension(file),
            Source: string.Equals(file, DisplayPath, StringComparison.OrdinalIgnoreCase) ? SourcePath ?? file : file)).ToArray();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsBusy = true;
        ReportItems.Clear();
        ProgressCurrent = 0;
        ProgressTotal = inputs.Length;
        var progress = new Progress<SplitProgress>(p => { ProgressCurrent = p.Current; StatusText = $"Dividindo {p.FileName} ({p.Current}/{p.Total})…"; });
        try
        {
            var result = await Task.Run(() => SplitBatch.WriteAsync(inputs, options, _pipeline, _qpdf, progress, token), token);
            foreach (var part in result.Parts) ReportItems.Add(part);
            StatusText = $"{inputs.Length} PDF(s) dividido(s). {result.WrittenCount} arquivo(s) em {result.OutputDirectory}.";
        }
        catch (OperationCanceledException) { StatusText = "Divisão de vários arquivos cancelada."; }
        catch (Exception ex) { StatusText = $"Falha ao dividir os arquivos: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    private void BrowseSource()
    {
        var chosen = _dialog.OpenSourcePdf();
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            Initialize(chosen, chosen, hasUnsavedEdits: false);
        }
    }

    private void BrowseOutputFolder()
    {
        var folder = _dialog.SelectOutputFolder();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            OutputDirectory = folder;
        }
    }

    private bool CanSplit() =>
        !IsBusy &&
        !string.IsNullOrWhiteSpace(SourcePath) &&
        CurrentPlan is { HasErrors: false, PartCount: > 0 };

    private async Task SplitAsync()
    {
        if (!CanSplit() || CurrentPlan is null || string.IsNullOrWhiteSpace(SourcePath))
        {
            return;
        }

        var plan = CurrentPlan;
        if (DisplayPath is { } identity && plan.Parts.Any(part => string.Equals(Path.GetFullPath(identity),
            Path.GetFullPath(Path.Combine(plan.Options.OutputDirectory, part.FileName)), StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = "Escolha nomes de saída diferentes do documento aberto.";
            return;
        }
        ReportItems.Clear();
        ProgressCurrent = 0;
        ProgressTotal = Math.Max(1, plan.PartCount);

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = $"Dividindo em {plan.PartCount} arquivo(s)...";

        var progress = new Progress<SplitProgress>(p =>
        {
            ProgressCurrent = p.Current;
            ProgressTotal = Math.Max(1, p.Total);
            StatusText = $"Gerando ({p.Current}/{p.Total}): {p.FileName}";
        });

        try
        {
            var report = await Task.Run(
                () => _pipeline.RunAsync(SourcePath, plan, progress, _cts.Token),
                _cts.Token).ConfigureAwait(true);

            foreach (var part in report.Parts)
            {
                ReportItems.Add(part);
            }

            if (report.Canceled)
            {
                StatusText = $"Divisão cancelada ({report.WrittenCount} arquivo(s) gravado(s)).";
            }
            else if (report.Success)
            {
                StatusText = $"Concluído: {report.WrittenCount} arquivo(s) gravado(s) em \"{report.OutputDirectory}\".";
            }
            else
            {
                var firstError = report.Errors.FirstOrDefault() ?? "algumas partes falharam";
                StatusText = $"Concluído com falhas ({report.WrittenCount}/{report.Parts.Count}): {firstError}";
            }

            // Atualiza prévia para refletir arquivos agora existentes em disco.
            RebuildPlan();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Divisão cancelada pelo usuário.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Erro inesperado ao dividir {Arquivo}", SourcePath);
            StatusText = $"Erro ao dividir: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Cancel() => _cts?.Cancel();

    public void Dispose()
    {
        ResetMeasurement();
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
