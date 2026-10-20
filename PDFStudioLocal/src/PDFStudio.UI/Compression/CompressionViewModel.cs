using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;
using SkiaSharp;

namespace PDFStudio.UI.Compression;

/// <summary>Um perfil de compressão com o rótulo em pt-BR que a tela mostra.</summary>
public sealed record PerfilDeCompressao(CompressionProfile Perfil, string Titulo, string Descricao)
{
    public override string ToString() => Titulo;
}

/// <summary>
/// O motor de compressão visto pela tela.
/// </summary>
/// <remarks>
/// <b>A tela pede; o aplicativo sabe como.</b> Mesma divisão da tela Lote
/// (<c>IBatchOperationFactory</c>): o ViewModel não conhece o
/// <c>CompressionWriter</c>, o <c>PdfAnalyzer</c> nem o PDFium. Ele recebe um
/// <see cref="CompressionPreview"/> pronto (que é a decisão) e um
/// <see cref="CompressionResult"/> medido — os dois tipos do motor, cobertos
/// pela suíte.
/// </remarks>
public interface ICompressionService
{
    /// <summary>
    /// A estimativa dos cinco perfis, ou nula quando o PDF não pode ser lido.
    /// </summary>
    /// <remarks>
    /// Devolve <c>null</c> em vez de lançar: um preview que não sai é um
    /// diálogo que ainda pode funcionar (o usuário escolhe o perfil e comprime
    /// sem número), e uma exceção aqui deixaria a janela em branco.
    /// </remarks>
    CompressionPreview? Estimar(string pdfPath, IReadOnlyList<PageModel> paginas);

    /// <summary>Comprime e devolve o resultado medido.</summary>
    CompressionResult Comprimir(
        string pdfPath,
        IReadOnlyList<PageModel> paginas,
        string destino,
        CompressionProfile perfil,
        CancellationToken cancellationToken);

    /// <summary>Renderiza a página a 100% de zoom, para a amostra.</summary>
    SKBitmap Renderizar(string pdfPath, int pageIndex, CancellationToken cancellationToken);
}

/// <summary>Onde gravar o PDF comprimido.</summary>
public interface ICompressionTargetPicker
{
    /// <summary>
    /// Pede o destino da saída, sugerindo um nome ao lado do original.
    /// Devolve <c>null</c> se o usuário cancelou.
    /// </summary>
    string? EscolherDestino(string filePath);
}

/// <summary>
/// Diálogo de perfil de compressão com o preview "antes → depois".
/// </summary>
/// <remarks>
/// <para>
/// <b>O que NÃO está aqui, de propósito.</b> Nada nesta classe estima tamanho,
/// formata byte, decide se um perfil exige confirmação ou escreve o relatório
/// final. Isso é <see cref="CompressionPreview"/>, <see cref="CompressionSizes"/>,
/// <see cref="CompressionProfiles.ExigeAviso"/> e
/// <see cref="CompressionReport.ToDisplayText"/> — no motor, coberto pela
/// suíte. O ciclo de vida da janela é coberto pela suíte WPF da aplicação.
/// </para>
/// <para>
/// <b>O que sobra para a tela é apresentação:</b> os rótulos em pt-BR (o enum é
/// em inglês, nome de código), qual perfil começa selecionado e a conversão do
/// bitmap renderizado para <c>BitmapSource</c>. Nada disso muda o arquivo.
/// </para>
/// </remarks>
public sealed class CompressionViewModel : ObservableObject, IDisposable
{
    private readonly ICompressionService _servico;
    private readonly ICompressionTargetPicker _destino;

    private string? _sourcePath;
    private string? _filePath;
    private IReadOnlyList<PageModel> _paginas = [];
    private long _tamanho;
    private CompressionPreview? _preview;
    private PerfilDeCompressao _escolhido;
    private bool _avisoAceito;
    private bool _isBusy;
    private string? _aviso;
    private string _relatorio = string.Empty;
    private BitmapSource? _amostra;
    private int _paginaDaAmostra = 1;
    private bool _disposed;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _operations;

    /// <summary>After Dispose, completes when pending workers have released their resources.</summary>
    public Task Completion => _closed.Task;

    public CompressionViewModel(ICompressionService servico, ICompressionTargetPicker destino)
    {
        ArgumentNullException.ThrowIfNull(servico);
        ArgumentNullException.ThrowIfNull(destino);

        _servico = servico;
        _destino = destino;

        // A lista nasce do próprio enum: a ordem é a de agressividade declarada
        // no motor, e nenhum perfil fica de fora — um perfil novo entra na tela
        // sozinho, e sem rótulo o switch lança aqui, na construção, em vez de
        // aparecer como uma linha em branco no combo.
        Perfis = new ObservableCollection<PerfilDeCompressao>(
            Enum.GetValues<CompressionProfile>()
                .Select(p => new PerfilDeCompressao(p, TituloDe(p), DescricaoDe(p))));

        _escolhido = Perfis.First(p => p.Perfil == CompressionProfile.Balanced);

        ConfirmarCommand = new AsyncRelayCommand(ConfirmarAsync, PodeConfirmar);
        VerAmostraCommand = new AsyncRelayCommand(VerAmostraAsync, () => !_disposed && !IsBusy && Paginas > 0);
        FecharCommand = new RelayCommand(() => FecharRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>O usuário pediu para fechar (a janela trata).</summary>
    public event EventHandler? FecharRequested;

    public ObservableCollection<PerfilDeCompressao> Perfis { get; }

    public IAsyncRelayCommand ConfirmarCommand { get; }
    public IAsyncRelayCommand VerAmostraCommand { get; }
    public IRelayCommand FecharCommand { get; }

    /// <summary>Nome do arquivo aberto, só para o cabeçalho.</summary>
    public string NomeDoArquivo =>
        _filePath is null ? "(nenhum documento)" : Path.GetFileName(_filePath);

    /// <summary>O tamanho atual, formatado como no preview.</summary>
    public string TamanhoAtual => CompressionSizes.Formatar(_tamanho);

    /// <summary>
    /// A ressalva que acompanha os números estimados.
    /// </summary>
    /// <remarks>
    /// Vem do motor (<see cref="CompressionPreview.Ressalva"/>) e não é escrita
    /// na tela: o número estimado e o medido não batem por construção, e essa
    /// diferença tem de ser dita em um lugar só.
    /// </remarks>
    public string Ressalva => CompressionPreview.Ressalva;

    public int Paginas => _paginas.Count;

    public PerfilDeCompressao Escolhido
    {
        get => _escolhido;
        set
        {
            if (value is null || !SetProperty(ref _escolhido, value))
            {
                return;
            }

            AtualizarEscolha();
        }
    }

    /// <summary>A linha do perfil escolhido: <c>"45,0 MB → 6,2 MB  (−86 %)"</c>.</summary>
    public string LinhaDoPerfil { get; private set; } = "Abra um documento para estimar.";

    /// <summary>Se o perfil escolhido degrada a ponto de exigir confirmação.</summary>
    public bool ExigeAviso => _escolhido.Perfil.ExigeAviso();

    public bool AvisoAceito
    {
        get => _avisoAceito;
        set
        {
            if (SetProperty(ref _avisoAceito, value))
            {
                AtualizarAviso();
                ConfirmarCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                ConfirmarCommand.NotifyCanExecuteChanged();
                VerAmostraCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>O que impede a confirmação, ao lado do botão que ela bloqueia.</summary>
    public string? Aviso
    {
        get => _aviso;
        private set => SetProperty(ref _aviso, value);
    }

    /// <summary>O relatório <b>medido</b>, depois de gravar.</summary>
    public string Relatorio
    {
        get => _relatorio;
        private set => SetProperty(ref _relatorio, value);
    }

    /// <summary>A página renderizada a 100% de zoom.</summary>
    public BitmapSource? Amostra
    {
        get => _amostra;
        private set => SetProperty(ref _amostra, value);
    }

    /// <summary>Página da amostra, contada a partir de 1 como o usuário conta.</summary>
    public int PaginaDaAmostra
    {
        get => _paginaDaAmostra;
        set
        {
            var limitado = Math.Clamp(value, 1, Math.Max(1, Paginas));
            SetProperty(ref _paginaDaAmostra, limitado);
        }
    }

    /// <summary>
    /// Recebe o documento a comprimir e monta a estimativa.
    /// </summary>
    /// <remarks>
    /// A análise e a medida dos streams abrem o arquivo, então isto é assíncrono:
    /// num PDF grande a leitura leva segundos, e um diálogo que congela ao abrir
    /// é lido como travamento.
    /// </remarks>
    /// <param name="sourcePath">Cópia imutável lida pelo motor.</param>
    /// <param name="filePath">Identidade do documento para cabeçalho e sugestão de destino.</param>
    /// <param name="paginas">Modelo analisado da mesma revisão.</param>
    public async Task InicializarAsync(string sourcePath, string filePath, IReadOnlyList<PageModel> paginas)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(paginas);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsBusy) throw new InvalidOperationException("A compressão já está carregando ou processando.");
        _operations++;
        try
        {

        _sourcePath = sourcePath;
        _filePath = filePath;
        _paginas = paginas;
        _paginaDaAmostra = 1;
        _tamanho = 0;
        Relatorio = string.Empty;

        OnPropertyChanged(nameof(NomeDoArquivo));
        OnPropertyChanged(nameof(Paginas));
        OnPropertyChanged(nameof(PaginaDaAmostra));

        IsBusy = true;
        try
        {
            // O tamanho do arquivo entra no try junto com a estimativa: um
            // arquivo removido entre a abertura e o diálogo derrubaria a janela
            // por uma leitura que é só informativa.
            _tamanho = new FileInfo(sourcePath).Length;
            var preview = await Task.Run(() => _servico.Estimar(sourcePath, paginas)).ConfigureAwait(true);
            if (_disposed) return; // Estimar does not support cancellation.
            _preview = preview;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Falha na estimativa de compressão.");
            if (_disposed) return;
            // A estimativa é um conforto: sem ela o diálogo ainda comprime.
            _preview = null;
            Relatorio = $"Não foi possível estimar o tamanho: {ex.Message}";
        }
        finally
        {
            if (!_disposed) IsBusy = false;
        }

        if (_disposed) return;
        OnPropertyChanged(nameof(TamanhoAtual));

        AtualizarEscolha();
        await VerAmostraAsync().ConfigureAwait(true);
        }
        finally { FinishOperation(); }
    }

    /// <summary>Renderiza a página escolhida a 100% de zoom.</summary>
    public async Task VerAmostraAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _sourcePath is not { } origem || Paginas == 0 || IsBusy)
        {
            return;
        }

        _operations++;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = cancellation.Token;

        var pagina = PaginaDaAmostra - 1;
        IsBusy = true;
        try
        {
            var bitmap = await Task.Run(
                () => _servico.Renderizar(origem, pagina, token), token).ConfigureAwait(true);

            // A amostra é só para olhar: o bitmap nativo é descartado assim que
            // a cópia congelada existe. Segurá-lo manteria memória de imagem
            // viva enquanto a janela estiver aberta.
            using (bitmap)
            {
                if (_disposed || token.IsCancellationRequested) return;
                Amostra = SkiaBitmapConverter.ToBitmapSource(bitmap);
            }
        }
        catch (OperationCanceledException)
        {
            // Outra página foi pedida: é o pedido mais recente vencendo.
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Falha na amostra de compressão.");
            if (!_disposed)
            {
                Amostra = null;
                Aviso = $"Não foi possível mostrar a amostra: {ex.Message}";
            }
        }
        finally
        {
            if (!_disposed) IsBusy = false;
            FinishOperation();
        }
    }

    /// <summary>Comprime para o destino escolhido e mede o resultado.</summary>
    public async Task ConfirmarAsync(CancellationToken cancellationToken = default)
    {
        if (_sourcePath is not { } origem || _filePath is not { } filePath || !PodeConfirmar())
        {
            return;
        }

        var destino = _destino.EscolherDestino(filePath);
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(destino))
        {
            return;
        }

        // Ler um snapshot não torna o documento original um destino permitido.
        if (MesmoCaminho(destino, filePath) || MesmoCaminho(destino, origem))
        {
            Relatorio = "Escolha outro arquivo para a saída. A compressão preserva o documento original.";
            return;
        }

        if (_disposed) return; // A native destination dialog can pump a close event.
        _operations++;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = cancellation.Token;

        var perfil = _escolhido.Perfil;
        IsBusy = true;
        Relatorio = string.Empty;
        try
        {
            var resultado = await Task.Run(
                () => _servico.Comprimir(origem, _paginas, destino, perfil, token), token)
                .ConfigureAwait(true);

            // O texto é do motor: é ele que sabe dizer que o arquivo cresceu e
            // por quê (sem compactação, a atualização incremental só acrescenta).
            if (!_disposed && !token.IsCancellationRequested) Relatorio = resultado.ToDisplayText();
        }
        catch (OperationCanceledException)
        {
            if (!_disposed) Relatorio = "Compressão cancelada. O arquivo de origem não foi tocado.";
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha ao comprimir o documento.");
            if (!_disposed) Relatorio = $"Não foi possível comprimir: {ex.Message}";
        }
        finally
        {
            if (!_disposed) IsBusy = false;
            FinishOperation();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _amostra = null;
        if (_operations == 0) CompleteClose();
    }

    private void FinishOperation()
    {
        if (--_operations == 0 && _disposed) CompleteClose();
    }

    private void CompleteClose()
    {
        _lifetime.Dispose();
        _closed.TrySetResult();
    }

    private bool PodeConfirmar() =>
        !_disposed && !IsBusy &&
        _sourcePath is not null && _filePath is not null &&
        Paginas > 0 &&
        (!ExigeAviso || _avisoAceito);

    private static bool MesmoCaminho(string a, string b) => string.Equals(
        Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private void AtualizarEscolha()
    {
        LinhaDoPerfil = _preview?.For(_escolhido.Perfil)?.ToDisplayText()
            ?? "Sem estimativa: o tamanho real só aparece depois de gravar.";

        OnPropertyChanged(nameof(LinhaDoPerfil));
        OnPropertyChanged(nameof(ExigeAviso));

        AtualizarAviso();
        ConfirmarCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// O impedimento ao lado do botão. O texto vem do <b>motor</b> quando ele
    /// tem o que dizer (o aviso do perfil que degrada é gerado pelo
    /// <c>CompressionAnalyzer</c>); o texto local é só a rede de segurança para
    /// o caso de o aviso não vir.
    /// </summary>
    private void AtualizarAviso()
    {
        if (_sourcePath is null)
        {
            Aviso = "Nenhum documento aberto para comprimir.";
            return;
        }

        if (!ExigeAviso || _avisoAceito)
        {
            Aviso = null;
            return;
        }

        var doMotor = _preview?.For(_escolhido.Perfil)?.Warnings ?? [];
        Aviso = doMotor.Count > 0
            ? string.Join(" ", doMotor)
            : "Este perfil reduz a qualidade das imagens. Confirme para continuar.";
    }

    /// <summary>
    /// O rótulo em pt-BR de um perfil.
    /// </summary>
    /// <remarks>
    /// O descarte existe porque um <c>switch</c> sobre enum <b>não</b> é
    /// exaustivo para o compilador: o tipo admite qualquer inteiro, e sem
    /// <c>_ =&gt;</c> o build acusa CS8524. Ele lança em vez de devolver um
    /// rótulo vazio — e é inalcançável na prática, porque a lista de perfis é
    /// construída por <c>Enum.GetValues</c> e só chega aqui valor nomeado.
    /// </remarks>
    private static string TituloDe(CompressionProfile perfil) => perfil switch
    {
        CompressionProfile.Lossless => "Sem perda",
        CompressionProfile.HighQuality => "Alta qualidade",
        CompressionProfile.Balanced => "Equilibrado",
        CompressionProfile.Compact => "Compacto",
        CompressionProfile.Extreme => "Extremo",
        _ => throw new ArgumentOutOfRangeException(nameof(perfil), perfil, "perfil sem rótulo"),
    };

    /// <summary>
    /// O que o perfil faz, em uma frase.
    /// </summary>
    /// <remarks>
    /// Os alvos de DPI são os que o motor <b>executa</b>
    /// (<c>CompressionProfiles.TargetDpi</c>), não os que a especificação
    /// descreve como faixa: um rótulo que dissesse "150–200 DPI" para o perfil
    /// equilibrado prometeria uma faixa que o código não respeita.
    /// </remarks>
    private static string DescricaoDe(CompressionProfile perfil) => perfil switch
    {
        CompressionProfile.Lossless =>
            "Otimização estrutural: object streams e remoção de objetos não usados. Não toca em um pixel de imagem.",
        CompressionProfile.HighQuality =>
            "Imagens reamostradas até 300 DPI. Qualidade visualmente intacta no papel.",
        CompressionProfile.Balanced =>
            "Imagens reamostradas até 200 DPI. Costuma ser o melhor tamanho sem perda visível.",
        CompressionProfile.Compact =>
            "Imagens reamostradas até 150 DPI. Bom para leitura em tela.",
        CompressionProfile.Extreme =>
            "Imagens reamostradas até 100 DPI. Degrada de forma visível em zoom alto.",
        _ => throw new ArgumentOutOfRangeException(nameof(perfil), perfil, "perfil sem descrição"),
    };
}
