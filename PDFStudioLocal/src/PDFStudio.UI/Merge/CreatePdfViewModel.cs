using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Core.Merge;

namespace PDFStudio.UI.Merge;

/// <summary>Seleção de arquivos para o merge, com múltipla seleção.</summary>
public interface IMergeFileDialog
{
    IReadOnlyList<string>? SelectFiles();

    string? SelectOutputPath();
    string? SelectOutputFolder() => null;
}

/// <summary>Um arquivo na lista da tela CRIAR PDF.</summary>
public sealed class CreatePdfItemViewModel : ObservableObject
{
    private string? _failureReason;
    private string? _warning;
    private string _pageSelection = string.Empty;

    public required string Path { get; init; }
    public string? OriginalPath { get; init; }
    public required MergeItemKind Kind { get; init; }
    public string PageSelection
    {
        get => _pageSelection;
        set => SetProperty(ref _pageSelection, value);
    }

    public string FileName => System.IO.Path.GetFileName(OriginalPath ?? Path);

    public string? FailureReason
    {
        get => _failureReason;
        set => SetProperty(ref _failureReason, value);
    }

    public string? Warning
    {
        get => _warning;
        set => SetProperty(ref _warning, value);
    }

    public bool Failed => FailureReason is not null;

    public override string ToString() => FileName;
}

/// <summary>
/// Tela CRIAR PDF: lista, ordem, progresso e relatório.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 27 da S16.</b> A ordem que conta é a desta coleção, não a
/// ordem dos containers do <c>ItemsControl</c>: com virtualização, um item
/// fora da tela pode não estar realizado, e ler a ordem dos containers daria
/// uma ordem furada.
/// </para>
/// <para>
/// <b>Armadilha nº 19.</b> O progresso é por arquivo e com nome — uma barra
/// decorativa não diz ao usuário o que está travado.
/// </para>
/// </remarks>
public sealed class CreatePdfViewModel : ObservableObject, IDisposable
{
    private readonly IMergePipeline _pipeline;
    private readonly IMergeFileDialog _dialog;

    private bool _isBusy;
    private int _current;
    private int _total;
    private string _currentFile = string.Empty;
    private string _statusText = "Escolha os arquivos e clique em CRIAR PDF.";
    private string _report = string.Empty;
    private CancellationTokenSource? _cancellation;
    private bool _disposed;
    private readonly List<CreatePdfItemViewModel[]> _previousLists = [];

    public CreatePdfViewModel(IMergePipeline pipeline, IMergeFileDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(dialog);

        _pipeline = pipeline;
        _dialog = dialog;

        Items = [];

        AddFilesCommand = new AsyncRelayCommand(AddFilesAsync);
        RemoveCommand = new RelayCommand<CreatePdfItemViewModel>(Remove);
        MoveUpCommand = new RelayCommand<CreatePdfItemViewModel>(MoveUp);
        MoveDownCommand = new RelayCommand<CreatePdfItemViewModel>(MoveDown);
        ClearCommand = new RelayCommand(Clear);
        UndoListCommand = new RelayCommand(UndoList, () => !IsBusy && _previousLists.Count != 0);
        CreateCommand = new AsyncRelayCommand(CreateAsync, () => Items.Count > 0 && !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
    }

    public ObservableCollection<CreatePdfItemViewModel> Items { get; }

    public IAsyncRelayCommand AddFilesCommand { get; }
    public IRelayCommand RemoveCommand { get; }
    public IRelayCommand MoveUpCommand { get; }
    public IRelayCommand MoveDownCommand { get; }
    public IRelayCommand ClearCommand { get; }
    public IRelayCommand UndoListCommand { get; }
    public IAsyncRelayCommand CreateCommand { get; }
    public IRelayCommand CancelCommand { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsIdle));
            UndoListCommand.NotifyCanExecuteChanged();
            CreateCommand.NotifyCanExecuteChanged();
            CancelCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsIdle => !IsBusy;
    public bool Compact { get; set; }
    public bool Archival { get; set; }
    public bool SeparateFiles { get; set; }
    public sealed record EncodingChoice(string Label, int Quality);
    public IReadOnlyList<EncodingChoice> ImageEncodings { get; } =
        [new("Sem perda", 101), new("JPEG · 90%", 90), new("JPEG · 75%", 75), new("JPEG · 50%", 50)];
    private int _imageEncodingQuality = 101;
    public int ImageEncodingQuality
    {
        get => _imageEncodingQuality;
        set => SetProperty(ref _imageEncodingQuality, value);
    }

    internal async Task<string> PreparePreviewAsync(CreatePdfItemViewModel source, string destination, CancellationToken token)
    {
        var input = new MergeItem { Path = source.Path, OriginalPath = source.OriginalPath, Kind = source.Kind };
        var options = MergeOptions.A4 with { ImageEncodingQuality = ImageEncodingQuality };
        var report = await Task.Run(() => _pipeline.RunAsync([input], destination, options, cancellationToken: token), token);
        token.ThrowIfCancellationRequested();
        return report.OutputPath ?? throw new System.IO.InvalidDataException(input.FailureReason ?? report.ToDisplayText());
    }

    public int Current
    {
        get => _current;
        private set => SetProperty(ref _current, value);
    }

    public int Total
    {
        get => _total;
        private set => SetProperty(ref _total, value);
    }

    public string CurrentFile
    {
        get => _currentFile;
        private set => SetProperty(ref _currentFile, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string Report
    {
        get => _report;
        private set => SetProperty(ref _report, value);
    }

    // ==================================================================
    //  Comandos
    // ==================================================================

    private Task AddFilesAsync()
    {
        var escolhidos = _dialog.SelectFiles();
        if (escolhidos is not null)
        {
            AddFiles(escolhidos);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Mesma entrada do diálogo e do arrasto: um só caminho para não haver
    /// duas listas com regras diferentes.
    /// </summary>
    public void AddFiles(IEnumerable<string> paths)
        => AddInputs(paths.Select(path => new CreatePdfItemViewModel { Path = path, Kind = MergeItem.Classify(path) }));

    public void AddInputs(IEnumerable<CreatePdfItemViewModel> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (IsBusy || _disposed) return;

        var added = inputs.Where(item => item.Path.Length != 0).ToArray();
        if (added.Length == 0) return;
        RememberList();
        foreach (var item in added) Items.Add(item);

        ClearResults();
        CreateCommand.NotifyCanExecuteChanged();
        StatusText = $"{Items.Count} arquivo(s) na lista.";
    }

    private void Remove(CreatePdfItemViewModel? item)
    {
        if (IsBusy || item is null)
        {
            return;
        }

        if (!Items.Contains(item)) return;
        RememberList();
        Items.Remove(item);
        CreateCommand.NotifyCanExecuteChanged();
    }

    private void MoveUp(CreatePdfItemViewModel? item) => Move(item, -1);

    private void MoveDown(CreatePdfItemViewModel? item) => Move(item, +1);

    public bool MoveFiles(IReadOnlyList<CreatePdfItemViewModel> files, int gap)
    {
        if (IsBusy || files.Count == 0 || gap < 0 || gap > Items.Count) return false;
        var selected = files.ToHashSet();
        var group = Items.Where(selected.Contains).ToArray();
        if (group.Length != selected.Count) return false;
        int insert = Items.Take(gap).Count(item => !selected.Contains(item));
        var ordered = Items.Where(item => !selected.Contains(item)).ToList();
        ordered.InsertRange(insert, group);
        if (Items.SequenceEqual(ordered)) return false;
        RememberList();
        foreach (var item in group) Items.Remove(item);
        foreach (var item in group) Items.Insert(insert++, item);
        ClearResults();
        return true;
    }

    private void Move(CreatePdfItemViewModel? item, int delta)
    {
        if (IsBusy || item is null)
        {
            return;
        }

        var at = Items.IndexOf(item);
        var para = at + delta;
        if (at < 0 || para < 0 || para >= Items.Count)
        {
            return;
        }

        RememberList();
        Items.Move(at, para);
    }

    private void Clear()
    {
        if (IsBusy || Items.Count == 0) return;
        RememberList();
        Items.Clear();
        ClearResults();
        CreateCommand.NotifyCanExecuteChanged();
        StatusText = "Escolha os arquivos e clique em CRIAR PDF.";
    }

    private void RememberList()
    {
        if (_previousLists.Count == 50) _previousLists.RemoveAt(0);
        _previousLists.Add(Items.ToArray());
        UndoListCommand.NotifyCanExecuteChanged();
    }

    private void UndoList()
    {
        if (IsBusy || _previousLists.Count == 0) return;
        var snapshot = _previousLists[^1];
        _previousLists.RemoveAt(_previousLists.Count - 1);
        Items.Clear();
        foreach (var item in snapshot) Items.Add(item);
        ClearResults();
        CreateCommand.NotifyCanExecuteChanged();
        UndoListCommand.NotifyCanExecuteChanged();
        StatusText = $"{Items.Count} arquivo(s) na lista.";
    }

    private void Cancel()
    {
        _cancellation?.Cancel();
        StatusText = "Cancelando...";
    }

    private async Task CreateAsync()
    {
        bool separate = SeparateFiles;
        var saida = separate ? _dialog.SelectOutputFolder() : _dialog.SelectOutputPath();
        if (saida is null)
        {
            return;
        }

        // O MergeItem e criado aqui, na ordem da colecao — nao na ordem dos
        // containers da tela (armadilha 27).
        var items = Items.Select(i => new MergeItem { Path = i.Path, OriginalPath = i.OriginalPath, Kind = i.Kind, PageSelection = i.PageSelection }).ToList();
        var options = MergeOptions.A4 with { Compact = Compact, Archival = Archival, ImageEncodingQuality = ImageEncodingQuality };

        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var progresso = new Progress<MergeProgress>(p =>
        {
            if (!IsBusy || _disposed) return;
            Current = p.Current;
            Total = p.Total;
            CurrentFile = p.FileName;
            StatusText = $"{p.Current} de {p.Total}: {p.FileName}";
        });

        IsBusy = true;
        ClearResults();
        try
        {
            if (separate)
            {
                var separateResult = await Task.Run(() => SeparatePdfConversion.WriteAsync(
                    _pipeline, items, saida, options, progresso, cancellation.Token));
                var failed = items.Where(i => i.Failed).ToArray();
                Report = string.Join(Environment.NewLine, separateResult.Files
                    .Concat(failed.Select(i => $"{i.FileName}: {i.FailureReason}"))
                    .Concat(items.Where(i => i.Warning != null).Select(i => $"{i.FileName}: {i.Warning}")));
                var status = separateResult.Canceled ? "Cancelado" : "Concluído";
                StatusText = $"{status}. PDFs gravados: {separateResult.Files.Count} de {items.Count}. Falhas: {failed.Length}.";
            }
            else
            {
                var report = await Task.Run(() => _pipeline.RunAsync(
                    items, saida, options, progresso, cancellation.Token), cancellation.Token);
                Report = report.ToDisplayText();
                StatusText = report.Canceled
                    ? "Cancelado. Nenhum arquivo foi gravado."
                    : report.OutputPath is null
                        ? report.Warnings.FirstOrDefault() ?? "Falha ao criar o PDF. Consulte o relatório."
                    : report.HasFailures
                        ? $"Concluído com {report.Failed.Count} falha(s) — veja o relatório."
                        : $"PDF criado com {report.PageCount} página(s).";
            }

            // Devolve o resultado para a linha certa da lista.
            for (var i = 0; i < items.Count && i < Items.Count; i++)
            {
                Items[i].FailureReason = items[i].FailureReason;
                Items[i].Warning = items[i].Warning;
            }

        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelado. Nenhum arquivo foi gravado.";
        }
        catch (Exception ex)
        {
            StatusText = $"Falhou: {ex.Message}";
            Report = ex.ToString();
        }
        finally
        {
            IsBusy = false;
            Current = 0;
            CurrentFile = string.Empty;
            cancellation.Dispose();
            _cancellation = null;
        }
    }

    private void ClearResults()
    {
        Report = string.Empty;
        foreach (var item in Items)
        {
            item.FailureReason = null;
            item.Warning = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation?.Cancel();
        // A operacao ainda pode estar usando o token; ela e dona do Dispose.
    }
}
