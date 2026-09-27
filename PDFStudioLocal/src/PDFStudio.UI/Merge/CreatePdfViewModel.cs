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
}

/// <summary>Um arquivo na lista da tela CRIAR PDF.</summary>
public sealed class CreatePdfItemViewModel : ObservableObject
{
    private string? _failureReason;
    private string? _warning;

    public required string Path { get; init; }
    public required MergeItemKind Kind { get; init; }

    public string FileName => System.IO.Path.GetFileName(Path);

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
        CreateCommand = new AsyncRelayCommand(CreateAsync, () => Items.Count > 0 && !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
    }

    public ObservableCollection<CreatePdfItemViewModel> Items { get; }

    public IAsyncRelayCommand AddFilesCommand { get; }
    public IRelayCommand RemoveCommand { get; }
    public IRelayCommand MoveUpCommand { get; }
    public IRelayCommand MoveDownCommand { get; }
    public IRelayCommand ClearCommand { get; }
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
            CreateCommand.NotifyCanExecuteChanged();
            CancelCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsIdle => !IsBusy;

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
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (IsBusy || _disposed) return;

        var quantos = 0;
        foreach (var path in paths)
        {
            if (path.Length == 0)
            {
                continue;
            }

            Items.Add(new CreatePdfItemViewModel
            {
                Path = path,
                Kind = MergeItem.Classify(path),
            });
            quantos++;
        }

        if (quantos == 0)
        {
            return;
        }

        ClearResults();
        CreateCommand.NotifyCanExecuteChanged();
        StatusText = $"{Items.Count} arquivo(s) na lista.";
    }

    private void Remove(CreatePdfItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        Items.Remove(item);
        CreateCommand.NotifyCanExecuteChanged();
    }

    private void MoveUp(CreatePdfItemViewModel? item) => Move(item, -1);

    private void MoveDown(CreatePdfItemViewModel? item) => Move(item, +1);

    private void Move(CreatePdfItemViewModel? item, int delta)
    {
        if (item is null)
        {
            return;
        }

        var at = Items.IndexOf(item);
        var para = at + delta;
        if (at < 0 || para < 0 || para >= Items.Count)
        {
            return;
        }

        Items.Move(at, para);
    }

    private void Clear()
    {
        Items.Clear();
        ClearResults();
        CreateCommand.NotifyCanExecuteChanged();
        StatusText = "Escolha os arquivos e clique em CRIAR PDF.";
    }

    private void Cancel()
    {
        _cancellation?.Cancel();
        StatusText = "Cancelando...";
    }

    private async Task CreateAsync()
    {
        var saida = _dialog.SelectOutputPath();
        if (saida is null)
        {
            return;
        }

        // O MergeItem e criado aqui, na ordem da colecao — nao na ordem dos
        // containers da tela (armadilha 27).
        var items = Items.Select(i => new MergeItem { Path = i.Path, Kind = i.Kind }).ToList();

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
            var report = await Task.Run(() => _pipeline.RunAsync(
                items, saida, MergeOptions.A4, progresso, cancellation.Token), cancellation.Token);

            // Devolve o resultado para a linha certa da lista.
            for (var i = 0; i < items.Count && i < Items.Count; i++)
            {
                Items[i].FailureReason = items[i].FailureReason;
                Items[i].Warning = items[i].Warning;
            }

            Report = report.ToDisplayText();

            StatusText = report.Canceled
                ? "Cancelado. Nenhum arquivo foi gravado."
                : report.HasFailures
                    ? $"Concluído com {report.Failed.Count} falha(s) — veja o relatório."
                    : $"PDF criado com {report.PageCount} página(s).";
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
