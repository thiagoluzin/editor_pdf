using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Batch;
using PDFStudio.Compression;
using PDFStudio.Core.Pdf;

namespace PDFStudio.UI.Batch;

/// <summary>Um arquivo na lista da tela Lote.</summary>
public sealed record BatchFileItem(string Path)
{
    /// <summary>
    /// Só o nome. O caminho inteiro não cabe na linha e não é o que o usuário
    /// procura quando confere a lista.
    /// </summary>
    public string FileName => System.IO.Path.GetFileName(Path);
    public string PageRange { get; set; } = string.Empty;
    public bool IsPdf => string.Equals(System.IO.Path.GetExtension(Path), ".pdf", StringComparison.OrdinalIgnoreCase)
        && !System.IO.Directory.Exists(Path);
}

/// <summary>Escolha de arquivos, de pasta e da pasta de saída.</summary>
/// <remarks>
/// O nome é <c>SelectPdfs</c> e não <c>SelectFiles</c> de propósito: o diálogo
/// do merge (S16) aceita PDF, imagem, texto e Office, e as duas telas não podem
/// compartilhar a mesma caixa com o mesmo filtro — o usuário escolheria um
/// <c>.docx</c> na tela de lote e só descobriria o problema no relatório final.
/// </remarks>
public interface IBatchFileDialog
{
    PdfOptimizationOptions? ChooseOptimization(PdfOptimizationOptions current);
    IReadOnlyList<string>? SelectPdfs();

    string? SelectFolder();
}

/// <summary>
/// Quem transforma um pedido já validado no delegado que o runner consome.
/// </summary>
/// <remarks>
/// <b>A tela decide o QUE rodar; o aplicativo sabe COMO.</b> É esta divisão que
/// mantém <c>PDFStudio.UI</c> sem referência ao motor de proteção: a compressão
/// e a senha chegam aqui como o mesmo tipo, e a tela não tem como proteger um
/// arquivo "por conta própria" com argumentos que ela inventou.
/// </remarks>
public interface IBatchOperationFactory
{
    Func<BatchItem, string, CancellationToken, Task> Criar(BatchRequest pedido);
}

/// <summary>
/// Tela Lote: escolher a operação, juntar arquivos, acompanhar e cancelar.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que NÃO está aqui, de propósito.</b> Nada nesta classe decide o que
/// entra no lote, para onde vai a saída, se o pedido pode começar ou o que o
/// relatório diz. Tudo isso é <see cref="BatchPlanner"/>,
/// <see cref="BatchValidator"/> e <see cref="BatchReport.ToDisplayText"/> — no
/// motor, coberto pela suíte. A razão é prática: <c>PDFStudio.UI</c> é
/// <c>net10.0-windows</c> e a suíte de testes é <c>net10.0</c>, então
/// <b>o que ficasse aqui não teria teste nenhum</b>. Uma tela fina é uma tela
/// que pode estar errada sobre pouca coisa.
/// </para>
/// <para>
/// <b>Armadilha nº 19 (S16), de novo.</b> O progresso diz <i>qual</i> arquivo
/// está em curso, não só quantos faltam: numa fila de cem, "47 de 100" sem nome
/// não permite saber se travou no arquivo grande ou se ainda está andando.
/// </para>
/// </remarks>
public sealed class BatchViewModel : ObservableObject, IDisposable
{
    private readonly IBatchOperationFactory _operacoes;
    private readonly IBatchFileDialog _dialog;
    private readonly BatchOptions? _opcoes;
    private readonly BatchPauseGate _pausa = new();

    private BatchOperationInfo _operacaoEscolhida = BatchCatalog.Todas[0];
    private CompressionProfile _perfil = CompressionProfile.Balanced;
    private bool _usarPastaDeSaida;
    private string? _pastaSaida;
    private bool _avisoDeDegradacaoAceito;
    private string _senha = string.Empty;
    private string _textoParaTarjar = string.Empty;
    public string TextoParaTarjar
    {
        get => _textoParaTarjar;
        set { if (SetProperty(ref _textoParaTarjar, value)) AtualizarBloqueios(); }
    }
    public bool ExigeTexto => OperacaoEscolhida.Operacao == BatchOperation.TarjarTexto;
    public bool Otimizando => OperacaoEscolhida.Operacao == BatchOperation.Otimizar;
    public bool IncluirSubpastas { get; set; }
    private PdfOptimizationOptions _otimizacao = new(false, false, false);
    public bool ExigeFormatoOffice => OperacaoEscolhida.Operacao == BatchOperation.Converter;
    public bool ExigeIdioma => OperacaoEscolhida.Operacao == BatchOperation.Ocr;
    public bool Mesclando => OperacaoEscolhida.Operacao == BatchOperation.Mesclar;
    public IReadOnlyList<PDFStudio.OCR.OcrRecognitionProfile> Idiomas => PDFStudio.OCR.OcrRecognitionProfile.All;
    public PDFStudio.OCR.OcrRecognitionProfile IdiomaOcr { get; set; } = PDFStudio.OCR.OcrRecognitionProfile.Default;
    public IReadOnlyList<PDFStudio.Office.OfficeExportFormat> FormatosOffice { get; } = Enum.GetValues<PDFStudio.Office.OfficeExportFormat>();
    public PDFStudio.Office.OfficeExportFormat FormatoOffice { get; set; } = PDFStudio.Office.OfficeExportFormat.Word;
    private int _paralelismo;
    private bool _isBusy;
    private bool _pausado;
    private int _current;
    private int _total;
    private string _statusText = "Escolha a operação e junte os arquivos.";
    private string _report = string.Empty;
    private IReadOnlyList<string> _bloqueios = [];
    private CancellationTokenSource? _cancellation;
    private bool _disposed;

    public BatchViewModel(
        IBatchOperationFactory operacoes,
        IBatchFileDialog dialog,
        BatchOptions? opcoes = null)
    {
        ArgumentNullException.ThrowIfNull(operacoes);
        ArgumentNullException.ThrowIfNull(dialog);

        _operacoes = operacoes;
        _dialog = dialog;
        _opcoes = opcoes;
        _paralelismo = (opcoes ?? new BatchOptions()).Efetivo;

        Arquivos = [];

        AddFilesCommand = new AsyncRelayCommand(AddFilesAsync);
        AddFolderCommand = new AsyncRelayCommand(AddFolderAsync);
        RemoveCommand = new RelayCommand<BatchFileItem>(Remove);
        MoveUpCommand = new RelayCommand<BatchFileItem>(item => Move(item, -1));
        MoveDownCommand = new RelayCommand<BatchFileItem>(item => Move(item, 1));
        ClearCommand = new RelayCommand(Clear);
        OptimizationCommand = new RelayCommand(() => _otimizacao = _dialog.ChooseOptimization(_otimizacao) ?? _otimizacao);
        BrowseOutputCommand = new RelayCommand(BrowseOutput);
        RunCommand = new AsyncRelayCommand(RunAsync, PodeExecutar);
        CancelCommand = new RelayCommand(Cancelar, () => IsBusy);
        PauseCommand = new RelayCommand(AlternarPausa, () => IsBusy);

        AtualizarBloqueios();
    }

    public ObservableCollection<BatchFileItem> Arquivos { get; }

    public IAsyncRelayCommand AddFilesCommand { get; }
    public IAsyncRelayCommand AddFolderCommand { get; }
    public IRelayCommand RemoveCommand { get; }
    public IRelayCommand MoveUpCommand { get; }
    public IRelayCommand MoveDownCommand { get; }
    public IRelayCommand ClearCommand { get; }
    public IRelayCommand OptimizationCommand { get; }
    public IRelayCommand BrowseOutputCommand { get; }
    public IAsyncRelayCommand RunCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public IRelayCommand PauseCommand { get; }

    // ==================================================================
    //  Configuração
    // ==================================================================

    /// <summary>As operações, com o que está disponível e o que não está.</summary>
    public IReadOnlyList<BatchOperationInfo> Operacoes => BatchCatalog.Todas;

    public IReadOnlyList<CompressionProfile> Perfis { get; } = Enum.GetValues<CompressionProfile>();

    public BatchOperationInfo OperacaoEscolhida
    {
        get => _operacaoEscolhida;
        set
        {
            if (value is null || !SetProperty(ref _operacaoEscolhida, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ExigeSenha));
            OnPropertyChanged(nameof(ExigeTexto));
            OnPropertyChanged(nameof(Otimizando));
            OnPropertyChanged(nameof(ExigeFormatoOffice));
            OnPropertyChanged(nameof(ExigeIdioma));
            OnPropertyChanged(nameof(Mesclando));
            OnPropertyChanged(nameof(ExigePerfil));
            OnPropertyChanged(nameof(ExigeAvisoDeDegradacao));
            AtualizarBloqueios();
        }
    }

    public CompressionProfile Perfil
    {
        get => _perfil;
        set
        {
            if (!SetProperty(ref _perfil, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ExigeAvisoDeDegradacao));
            AtualizarBloqueios();
        }
    }

    public bool UsarPastaDeSaida
    {
        get => _usarPastaDeSaida;
        set
        {
            if (SetProperty(ref _usarPastaDeSaida, value))
            {
                AtualizarBloqueios();
            }
        }
    }

    public string? PastaSaida
    {
        get => _pastaSaida;
        private set
        {
            if (SetProperty(ref _pastaSaida, value))
            {
                AtualizarBloqueios();
            }
        }
    }

    /// <summary>
    /// Confirmação de que o usuário aceita o perfil que degrada as imagens.
    /// </summary>
    public bool AvisoDeDegradacaoAceito
    {
        get => _avisoDeDegradacaoAceito;
        set
        {
            if (SetProperty(ref _avisoDeDegradacaoAceito, value))
            {
                AtualizarBloqueios();
            }
        }
    }

    public string Senha
    {
        get => _senha;
        set
        {
            if (SetProperty(ref _senha, value ?? string.Empty))
            {
                AtualizarBloqueios();
            }
        }
    }

    /// <summary>
    /// Quantos arquivos em paralelo. Zero ou menos volta ao padrão do motor
    /// (metade dos núcleos), então o campo pode ser deixado como está.
    /// </summary>
    public int Paralelismo
    {
        get => _paralelismo;
        set => SetProperty(ref _paralelismo, value);
    }

    /// <summary>Se a operação escolhida precisa de uma senha.</summary>
    public bool ExigeSenha => BatchCatalog.ExigeSenha(OperacaoEscolhida.Operacao);

    /// <summary>Se o perfil de compressão se aplica à operação escolhida.</summary>
    public bool ExigePerfil => OperacaoEscolhida.Operacao == BatchOperation.Comprimir;

    /// <summary>Se o perfil escolhido degrada as imagens a ponto de exigir aviso.</summary>
    public bool ExigeAvisoDeDegradacao => ExigePerfil && Perfil.ExigeAviso();

    // ==================================================================
    //  Estado
    // ==================================================================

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
            RunCommand.NotifyCanExecuteChanged();
            CancelCommand.NotifyCanExecuteChanged();
            PauseCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsIdle => !IsBusy;

    public bool Pausado
    {
        get => _pausado;
        private set
        {
            if (SetProperty(ref _pausado, value))
            {
                OnPropertyChanged(nameof(TextoDoBotaoDePausa));
            }
        }
    }

    public string TextoDoBotaoDePausa => Pausado ? "Continuar" : "Pausar";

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

    /// <summary>
    /// Tudo o que impede o lote de começar, numa linha só.
    /// </summary>
    /// <remarks>
    /// A lista inteira, e não o primeiro item: o usuário corrige tudo de uma
    /// vez em vez de descobrir os problemas um a um, a cada tentativa.
    /// </remarks>
    public string Aviso => _bloqueios.Count == 0
        ? string.Empty
        : string.Join(" ", _bloqueios);

    // ==================================================================
    //  Comandos
    // ==================================================================

    private Task AddFilesAsync()
    {
        var escolhidos = _dialog.SelectPdfs();
        if (escolhidos is not null)
        {
            AddFiles(escolhidos);
        }

        return Task.CompletedTask;
    }

    private Task AddFolderAsync()
    {
        var pasta = _dialog.SelectFolder();
        if (pasta is not null)
        {
            AddFiles([pasta]);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Mesma entrada do diálogo, da pasta e do arrasto: um só caminho, para não
    /// haver três listas com regras diferentes.
    /// </summary>
    public void AddFiles(IEnumerable<string> caminhos)
    {
        ArgumentNullException.ThrowIfNull(caminhos);

        var quantos = 0;
        foreach (var caminho in caminhos)
        {
            if (string.IsNullOrWhiteSpace(caminho))
            {
                continue;
            }

            Arquivos.Add(new BatchFileItem(caminho));
            quantos++;
        }

        if (quantos == 0)
        {
            return;
        }

        LimparResultado();
        AtualizarBloqueios();
        StatusText = $"{Arquivos.Count} item(ns) na lista.";
    }

    private void Move(BatchFileItem? item, int offset)
    {
        if (item is null || IsBusy || !Mesclando) return;
        var index = Arquivos.IndexOf(item);
        if (index < 0 || index + offset < 0 || index + offset >= Arquivos.Count) return;
        Arquivos.Move(index, index + offset);
        LimparResultado();
    }

    private void Remove(BatchFileItem? item)
    {
        if (item is null)
        {
            return;
        }

        Arquivos.Remove(item);
        LimparResultado();
        AtualizarBloqueios();
    }

    private void Clear()
    {
        Arquivos.Clear();
        LimparResultado();
        AtualizarBloqueios();
        StatusText = "Escolha a operação e junte os arquivos.";
    }

    private void BrowseOutput()
    {
        var pasta = _dialog.SelectFolder();
        if (pasta is not null)
        {
            PastaSaida = pasta;
        }
    }

    private void Cancelar()
    {
        _cancellation?.Cancel();

        // Cancelar tem de funcionar PAUSADO. O `WaitAsync(ct)` do portão já
        // observa o token, mas abrir o portão aqui é o que garante que ninguém
        // fica esperando uma liberação que não vem.
        _pausa.Retomar();
        StatusText = "Cancelando...";
    }

    private void AlternarPausa()
    {
        if (_pausa.EstaPausado)
        {
            _pausa.Retomar();
            Pausado = false;
            StatusText = "Continuando...";
            return;
        }

        _pausa.Pausar();
        Pausado = true;
        StatusText = "Pausado: o arquivo em curso termina, os próximos esperam.";
    }

    private async Task RunAsync()
    {
        // O botão já está desabilitado quando há impedimento, mas a tela não é
        // autoridade: o pedido é conferido de novo, com o mesmo validador.
        var pedido = PedidoAtual();
        var bloqueios = BatchValidator.Bloqueios(pedido);
        if (bloqueios.Count > 0)
        {
            _bloqueios = bloqueios;
            OnPropertyChanged(nameof(Aviso));
            StatusText = "Não dá para começar: veja o que falta acima.";
            return;
        }

        _cancellation = new CancellationTokenSource();
        var run = _cancellation;

        // Um lote novo nunca começa pausado, mesmo que o anterior tenha ficado.
        _pausa.Retomar();
        Pausado = false;
        IsBusy = true;
        LimparResultado();

        try
        {
            StatusText = "Preparando a lista de arquivos...";
            var plano = await Task.Run(() => BatchPlanner.Plan(pedido.Arquivos, pedido.Operacao,
                pedido.PastaSaida, pedido.FormatoOffice, run.Token, pedido.IncluirSubpastas), run.Token);
            if (plano.Items.Count == 0)
            {
                Report = plano.ToDisplayText();
                StatusText = "Nenhum arquivo entrou no lote.";
                return;
            }
            var executar = ComPausa(_operacoes.Criar(pedido));

            var progresso = new Progress<BatchProgress>(p =>
            {
                if (_cancellation != run || !IsBusy || Pausado || run.IsCancellationRequested) return;
                Current = p.Concluidas;
                Total = p.Total;
                StatusText = p.Atual is null
                    ? $"{p.Concluidas} de {p.Total}"
                    : $"{p.Concluidas} de {p.Total}: {System.IO.Path.GetFileName(p.Atual)}";
            });

            var relatorio = await BatchRunner.RunAsync(
                plano.Items, executar, Paralelismo > 0 ? new BatchOptions(Paralelismo) : _opcoes, progresso, _cancellation.Token);

            Report = Juntar(plano.ToDisplayText(), relatorio.ToDisplayText());
            StatusText = relatorio.Cancelado
                ? "Cancelado."
                : relatorio.Ok
                    ? $"Pronto: {relatorio.Concluidos} arquivo(s)."
                    : $"Concluído com {relatorio.Falhas.Count} falha(s) — veja o relatório.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelado.";
        }
        catch (Exception ex)
        {
            StatusText = $"Falhou: {ex.Message}";
            Report = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Pausado = false;
            Current = 0;
            _cancellation.Dispose();
            _cancellation = null;
        }
    }

    private BatchRequest PedidoAtual() => new(
        OperacaoEscolhida.Operacao,
        Arquivos.Select(a => a.Path).ToList(),
        UsarPastaDeSaida ? PastaSaida : null,
        Perfil,
        Senha,
        AvisoDeDegradacaoAceito,
        TextoParaTarjar,
        FormatoOffice,
        IdiomaOcr,
        Mesclando ? Arquivos.Where(a => !string.IsNullOrWhiteSpace(a.PageRange))
            .GroupBy(a => System.IO.Path.GetFullPath(a.Path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().PageRange, StringComparer.OrdinalIgnoreCase) : null)
        { Otimizacao = _otimizacao, IncluirSubpastas = Otimizando && IncluirSubpastas };

    private bool PodeExecutar() => !IsBusy && _bloqueios.Count == 0;

    private void AtualizarBloqueios()
    {
        _bloqueios = BatchValidator.Bloqueios(PedidoAtual());
        OnPropertyChanged(nameof(Aviso));
        RunCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// O portão da pausa em volta da operação de verdade.
    /// </summary>
    /// <remarks>
    /// A pausa é verificada <b>antes</b> de cada arquivo, nunca no meio: é o
    /// mesmo lugar onde o cancelamento é verificado, e pelo mesmo motivo — parar
    /// no meio de uma compressão deixaria o temporário e a sessão de PDFium num
    /// estado que ninguém sabe prever.
    /// </remarks>
    private Func<BatchItem, string, CancellationToken, Task> ComPausa(
        Func<BatchItem, string, CancellationToken, Task> executar) =>
        async (item, temporario, ct) =>
        {
            await _pausa.EsperarAsync(ct).ConfigureAwait(false);
            await executar(item, temporario, ct).ConfigureAwait(false);
        };

    private static string Juntar(string primeiro, string segundo)
    {
        if (string.IsNullOrEmpty(primeiro))
        {
            return segundo;
        }

        return string.IsNullOrEmpty(segundo)
            ? primeiro
            : primeiro + Environment.NewLine + Environment.NewLine + segundo;
    }

    private void LimparResultado()
    {
        Report = string.Empty;
        Current = 0;
        Total = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation?.Cancel();
        _pausa.Retomar();
    }
}
