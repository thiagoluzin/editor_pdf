using System.Collections.ObjectModel;
using System.Threading;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.ScannedEdit;
using SkiaSharp;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Uma linha do painel de regiões (S20c): o que o OCR leu na página e o
/// estado da decisão do usuário sobre ela.
/// </summary>
public sealed class ScannedRegionRow : ObservableObject
{
    private bool _isSelected;

    public ScannedRegionRow(ScannedEditRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        Region = region;
        CurrentText = region.CurrentText;
        ConfidenceLabel = $"{region.Confidence * 100:0}%";
    }

    public ScannedEditRegion Region { get; }

    /// <summary>Texto que o OCR leu — o rótulo pelo qual o usuário escolhe.</summary>
    public string CurrentText { get; }

    public string ConfidenceLabel { get; }

    /// <summary>Texto novo já confirmado, ou <c>null</c> enquanto pendente.</summary>
    private string? _appliedText;
    public string? AppliedText { get => _appliedText; private set => SetProperty(ref _appliedText, value); }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    /// <summary>Marca a linha como editada (o painel mostra o antes → depois).</summary>
    public void MarcarAplicada(string novoTexto) => AppliedText = novoTexto;

    /// <summary>Volta a pendente (desfazer).</summary>
    public void MarcarPendente() => AppliedText = null;
}

/// <summary>
/// O painel de regiões da página escaneada (S20c): o usuário escolhe uma
/// região que o OCR leu, digita o texto novo, vê o preview a 400%, aplica —
/// acumulando regiões — e o Salvar grava tudo (imagem + camada no mesmo
/// patch incremental).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que mora no UI e não no App.</b> O painel é <i>ligar e notificar</i>:
/// toda decisão mora no <see cref="ScannedEditStore"/> (testado) e na sessão
/// transitória (<see cref="ScannedEditSession"/>, testada). Aqui não há
/// regra — há apenas a conversão de eventos da tela em chamadas do motor.
/// </para>
/// <para>
/// <b>Uma sessão por página, de propósito.</b> A sessão vive enquanto o
/// painel está aberto, para o usuário ver previews e desfazer. O estado
/// persistente é só o par pequeno no armazém + decisões — nenhum bitmap
/// mora em campo de VM entre cliques (armadilha 4 da spec: o bitmap ~33 MB
/// existe apenas dentro da sessão, que se dispensa ao fechar).
/// </para>
/// <para>
/// <b>O fluxo é Prever → Aplicar, sem re-execução.</b> <c>Prever</c> mostra o
/// antes/depois a 400%; <c>Aplicar</c> <i>promove</i> o bitmap aprovado
/// (nunca recalcula — o que o usuário viu é o que fica) e registra a decisão
/// no armazém, a fonte única do Save. Reexecutar o Edit após aplicar
/// mascararia o texto <i>novо</i> e redesenharia por cima — por isso o
/// preview é descartado no Aplicar, e um novo ciclo começa do estado novo.
/// </para>
/// <para>
    /// <b>Afinidade de thread.</b> Campos e comandos pertencem ao Dispatcher
    /// WPF. O motor calcula em uma cópia na pool e protege a adoção com seu
    /// gate; a continuação da UI só apresenta o pedido ainda vigente.
/// </para>
/// </remarks>
public sealed partial class ScannedRegionPanelViewModel : ObservableObject, IDisposable
{
    private readonly ScannedEditStore _store;
    private readonly Func<int, double, SKBitmap> _renderPage;

    private int _pageIndex = -1;
    private ScannedEditSession? _sessao;

    /// <summary>Converte um recorte Skia em imagem WPF congelada (thread-safe).</summary>
    private readonly Func<SKBitmap, ImageSource> _converter;

    public ScannedRegionPanelViewModel(
        ScannedEditStore store,
        Func<int, double, SKBitmap> renderPage,
        Func<SKBitmap, ImageSource> converter)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _renderPage = renderPage ?? throw new ArgumentNullException(nameof(renderPage));
        _converter = converter ?? throw new ArgumentNullException(nameof(converter));

        SelecionarCommand = new RelayCommand<ScannedRegionRow>(Selecionar);
        PreverCommand = new AsyncRelayCommand(PreverAsync, PodePrever);
        AplicarCommand = new RelayCommand(Aplicar, PodeAplicar);
        DesfazerCommand = new RelayCommand(Desfazer, PodeDesfazer);
        FecharCommand = new RelayCommand(() => Visivel = false);
    }

    /// <summary>As linhas da página atual (vazio quando não é escaneada editável).</summary>
    public ObservableCollection<ScannedRegionRow> Rows { get; } = [];

    public IRelayCommand<ScannedRegionRow> SelecionarCommand { get; }

    public IAsyncRelayCommand PreverCommand { get; }

    public IRelayCommand AplicarCommand { get; }
    public event EventHandler? DecisionsChanged;

    public IRelayCommand DesfazerCommand { get; }

    public IRelayCommand FecharCommand { get; }

    private bool _visivel;

    /// <summary>O painel está aberto (F9).</summary>
    public bool Visivel
    {
        get => _visivel;
        private set
        {
            if (SetProperty(ref _visivel, value) && !value)
            {
                FecharSessao();
            }
        }
    }

    /// <summary>Título do painel: página aberta ou convite ao OCR.</summary>
    public string Titulo =>
        _pageIndex < 0
            ? "Regiões da página escaneada"
            : $"Regiões da página {_pageIndex + 1} — {Rows.Count} região(ões)";

    private string _motivoVazio = string.Empty;

    /// <summary>Por que o painel está vazio (página não escaneada, OCR não rodou...).</summary>
    public string MotivoVazio
    {
        get => _motivoVazio;
        private set => SetProperty(ref _motivoVazio, value);
    }

    private string _novoTexto = string.Empty;

    /// <summary>O texto novo digitado para a região selecionada.</summary>
    public string NovoTexto
    {
        get => _novoTexto;
        set
        {
            if (SetProperty(ref _novoTexto, value))
            {
                DescartarPrevia();
                PreverCommand.NotifyCanExecuteChanged();
            }
        }
    }

    // S20d: os quatro ajustes manuais — TEXTOS de propósito. A fronteira
    // texto → número (armadilha 10) mora no parser do motor, com cultura
    // invariante; a VM nunca converte número por conta própria.
    private string _tamanhoFonte = string.Empty;
    private string _fontFamily = string.Empty;
    public string FontFamily
    {
        get => _fontFamily;
        set { if (SetProperty(ref _fontFamily, value)) DescartarPrevia(); }
    }
    private static readonly Lazy<string[]> FontList = new(() => SKFontManager.Default.FontFamilies.Order(StringComparer.CurrentCultureIgnoreCase).ToArray());
    public IReadOnlyList<string> InstalledFonts => FontList.Value;

    /// <summary>Corpo em pixels digitado ("12.5"); vazio usa o estimado.</summary>
    public string TamanhoFonte
    {
        get => _tamanhoFonte;
        set { if (SetProperty(ref _tamanhoFonte, value)) DescartarPrevia(); }
    }

    private string _corHex = string.Empty;

    /// <summary>Cor em hex "#RRGGBB"; vazia usa a estimada.</summary>
    public string CorHex
    {
        get => _corHex;
        set { if (SetProperty(ref _corHex, value)) DescartarPrevia(); }
    }

    private string _deslocamentoX = string.Empty;

    /// <summary>Offset horizontal em pixels; vazio = 0.</summary>
    public string DeslocamentoX
    {
        get => _deslocamentoX;
        set { if (SetProperty(ref _deslocamentoX, value)) DescartarPrevia(); }
    }

    private string _deslocamentoY = string.Empty;

    /// <summary>Offset vertical em pixels; vazio = 0.</summary>
    public string DeslocamentoY
    {
        get => _deslocamentoY;
        set { if (SetProperty(ref _deslocamentoY, value)) DescartarPrevia(); }
    }

    private string? _errosParse;

    /// <summary>Erros dos ajustes manuais (um por campo); nulo quando parseiam.</summary>
    public string? ErrosParse
    {
        get => _errosParse;
        private set => SetProperty(ref _errosParse, value);
    }

    /// <summary>As opções do preview pendente (parseadas no Prever). O Aplicar
    /// promove a MESMA coisa que o usuário viu — nunca re-parseia, porque o
    /// parse dos campos poderia divergir do que foi visto a 400%.</summary>
    private sealed record PreviewRequest(ScannedEditSession Session, ScannedPageEditState DocumentPage,
        int PageIndex, ScannedEditDecision Decision, int Revision);
    private PreviewRequest? _pedidoPrevisto;

    private ImageSource? _previewImagem;

    /// <summary>O antes/depois a 400% da região selecionada.</summary>
    public ImageSource? PreviewImagem
    {
        get => _previewImagem;
        private set => SetProperty(ref _previewImagem, value);
    }

    private string? _avisoRegiao;

    /// <summary>O aviso da edição (baixa confiança, escala no limite...), ou nulo.</summary>
    public string? AvisoRegiao
    {
        get => _avisoRegiao;
        private set => SetProperty(ref _avisoRegiao, value);
    }

    private string? _aplicadoResumo;

    /// <summary>O que já está pendente de salvar nesta sessão do painel.</summary>
    public string? AplicadoResumo
    {
        get => _aplicadoResumo;
        private set => SetProperty(ref _aplicadoResumo, value);
    }

    /// <summary>Verdadeiro quando alguma página tem decisão pendente de salvar.</summary>
    public bool TemTrabalhoPendente => _store.TemDecisoes;

    /// <summary>
    /// Abre o painel sobre uma página. Lê o plano do armazém (armadilha 9:
    /// sem OCR registrado, o painel explica e não inventa lista).
    /// </summary>
    public void Abrir(int pageIndex)
    {
        FecharSessao();
        _pageIndex = pageIndex;
        Rows.Clear();
        OnPropertyChanged(nameof(HasSelectedRegion));
        NovoTexto = string.Empty;
        TamanhoFonte = string.Empty;
        FontFamily = string.Empty;
        CorHex = string.Empty;
        DeslocamentoX = string.Empty;
        DeslocamentoY = string.Empty;
        ErrosParse = null;
        _pedidoPrevisto = null;
        AvisoRegiao = null;
        AplicadoResumo = null;

        var estado = _store.Estado(pageIndex);
        if (estado is null)
        {
            MotivoVazio =
                "Esta página ainda não rodou OCR (ou não é escaneada editável). " +
                "Rode o OCR da página (botão OCR) para listar as regiões.";
            PreviewImagem = null;
            Visivel = true;
            OnPropertyChanged(nameof(Titulo));
            OnPropertyChanged(nameof(TemTrabalhoPendente));
            return;
        }

        if (!estado.Plano.SupportsRegionEditing)
        {
            MotivoVazio = $"O plano recusa edição de região nesta página: {estado.Plano.Reason}";
            PreviewImagem = null;
            Visivel = true;
            OnPropertyChanged(nameof(Titulo));
            OnPropertyChanged(nameof(TemTrabalhoPendente));
            return;
        }

        foreach (var regiao in estado.Plano.Regions)
        {
            Rows.Add(new ScannedRegionRow(regiao));
        }

        MotivoVazio = string.Empty;
        Visivel = true;
        if (estado.Decisoes.Count > 0) _sessao = CriarSessao(estado);
        AtualizarLinhas();
        AplicadoResumo = ResumoDecisoes();
        DesfazerCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Titulo));
        OnPropertyChanged(nameof(TemTrabalhoPendente));
    }

    /// <summary>Fecha o painel e descarta a sessão transitória.</summary>
    public void Fechar() => Visivel = false;

    /// <summary>
    /// Abre o painel na página informada (se necessário) e seleciona a região OCR
    /// atingida pelo clique normalizado (<c>0..1</c>) sobre a imagem da página.
    /// </summary>
    public bool SelecionarPorPontoNormalizado(int pageIndex, double normalizedX, double normalizedY)
        => PickRegion(pageIndex, normalizedX, normalizedY) != null;

    public bool HasSelectedRegion => Visivel && Rows.Any(row => row.IsSelected);

    internal ScannedEditRegion? PickRegion(int pageIndex, double normalizedX, double normalizedY)
    {
        var estado = _store.Estado(pageIndex);
        if (estado is null || !estado.Plano.SupportsRegionEditing)
        {
            return null;
        }

        bool open = !Visivel || _pageIndex != pageIndex;
        if (open && estado.Decisoes.Count != 0)
        {
            Abrir(pageIndex);
        }

        var region = ScannedRegionHitTester.HitTestNormalized(
            (_pageIndex == pageIndex ? _sessao?.CurrentPlan() : null) ?? estado.Plano,
            estado.Ocr.BitmapWidth,
            estado.Ocr.BitmapHeight,
            normalizedX,
            normalizedY);

        if (region is null)
        {
            return null;
        }

        if (!Visivel || _pageIndex != pageIndex) Abrir(pageIndex);
        var row = Rows.FirstOrDefault(r => ReferenceEquals(r.Region, region) || r.Region.Text.Id == region.Text.Id);
        if (row is null)
        {
            return null;
        }

        if (!row.IsSelected) Selecionar(row);
        return region;
    }

    internal async Task MovePickedRegionAsync(ScannedEditRegion region, int dx, int dy)
    {
        if (!Visivel || region.Text.PageIndex != _pageIndex || dx == 0 && dy == 0 ||
            !Rows.Any(row => row.IsSelected && row.Region.Text.Id == region.Text.Id)) return;
        DeslocamentoX = dx.ToString(System.Globalization.CultureInfo.InvariantCulture);
        DeslocamentoY = dy.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var preview = PreverAsync();
        int sequence = _previsaoSeq;
        await preview;
        if (sequence == _previsaoSeq && _pedidoPrevisto?.Decision.Region.Text.Id == region.Text.Id && PodeAplicar()) Aplicar();
    }

    private void Selecionar(ScannedRegionRow? row)
    {
        if (row is null || !Visivel)
        {
            return;
        }

        foreach (var linha in Rows)
        {
            linha.IsSelected = ReferenceEquals(linha, row);
        }

        // O texto novo começa do que o OCR leu — editar um valor costuma ser
        // trocar dois dígitos, não redigitar a linha inteira.
        NovoTexto = row.AppliedText ?? row.CurrentText;
        OnPropertyChanged(nameof(HasSelectedRegion));
        AvisoRegiao = row.Region.Warning;
        ErrosParse = null;

        // Seleção descarta a prévia pendente: a prévia pertence ao par
        // (região, texto) que a gerou — aplicá-la depois de selecionar outra
        // região promoveria uma edição que não é a que está na tela.
        DescartarPrevia();
    }

    private bool PodePrever() =>
        Visivel && Rows.Any(r => r.IsSelected);

    /// <summary>O Edit pesado (máscara + inpaint) roda fora da UI (S20e). O
    /// token é cancelado quando a prévia fica obsoleta: novo Prever, seleção
    /// outra, texto alterado, painel fechado ou sessão trocada.</summary>
    private CancellationTokenSource? _previsaoAtual;

    /// <summary>Sequencial de adoção: só a última previsão pedida instala
    /// preview e candidato (um Prever lento não sobrescreve um novo).</summary>
    private int _previsaoSeq;

    /// <summary>Verdadeiro enquanto um Prever roda em segundo plano (a tela
    /// pode desabilitar botões ou mostrar ocupado).</summary>
    public bool EstaPrevisando => PreverCommand.IsRunning;

    /// <summary>
    /// Compõe o preview a 400% FORA da thread da UI (S20e): o Edit pesado
    /// (máscara morfológica + inpaint de página inteira) congelaria a janela
    /// por segundos. Só a última previsão pedida é adotada; as antigas são
    /// canceladas e descartadas sem tocar na tela.
    /// </summary>
    private async Task PreverAsync()
    {
        var row = Rows.FirstOrDefault(r => r.IsSelected);
        var estado = _store.Estado(_pageIndex);
        if (row is null || estado is null)
        {
            return;
        }

        // S20d: o parse vem ANTES de criar sessão — erro de campo e recusa de
        // edição identidade não precisam do bitmap de ~33 MB para dizer não.
        var ajustes = ScannedEditOptionsParser.Parse(TamanhoFonte, CorHex, DeslocamentoX, DeslocamentoY, FontFamily);
        ErrosParse = ajustes.Erros.Count == 0 ? null : string.Join(" · ", ajustes.Erros);
        if (!ajustes.Valida)
        {
            return;
        }

        // Nota da revisão da S20c: edição identidade recusada na porta — mesmo
        // texto e nenhum ajuste manual não tem o que mostrar, e gravaria uma
        // decisão sem efeito no armazém (a evidência UIA da S20c esbarrou nisso).
        var textoVigente = row.AppliedText ?? row.CurrentText;
        if (NovoTexto == textoVigente && !ScannedEditOptionsParser.TemAjustes(ajustes.Options))
        {
            ErrosParse = "O texto novo é igual ao da região e não há ajuste manual — nada para aplicar.";
            return;
        }

        _sessao ??= CriarSessao(estado);
        if (_sessao is null)
        {
            return;
        }

        // Cancela a previsão anterior (se veio a terminar depois, o seq dela
        // já não é o atual e a adoção dela é descartada).
        var seq = ++_previsaoSeq;
        _previsaoAtual?.Cancel();
        _previsaoAtual?.Dispose();
        _previsaoAtual = new CancellationTokenSource();
        var ct = _previsaoAtual.Token;
        var sessao = _sessao;
        var pedido = new PreviewRequest(sessao, estado, _pageIndex,
            new ScannedEditDecision(row.Region, NovoTexto, ajustes.Options), seq);

        ScannedEditPreview? previa = null;
        string? failure = null;
        try
        {
            previa = await sessao.PreverAsync(pedido.Decision.Region, pedido.Decision.NewText, pedido.Decision.Options, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // Previsão antiga cancelada: nada a mostrar.
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            failure = "A página mudou enquanto a prévia era composta. Ajuste e preveja de novo.";
        }
        catch (ArgumentOutOfRangeException ex) { failure = ex.Message; }

        if (seq != _previsaoSeq || !ReferenceEquals(sessao, _sessao)
            || !ReferenceEquals(estado, _store.Estado(pedido.PageIndex)) || !Visivel) return;

        if (failure != null)
        {
            AvisoRegiao = failure;
            return;
        }

        // Adoção exclusiva: só a ÚLTIMA previsão pedida toca na tela. A
        // anterior (se ganhou a corrida do await) é descartada aqui, na
        // thread da UI, depois de nunca ter sido exibida.
        if (seq != _previsaoSeq)
        {
            // Prévia vencida: os bitmaps são da SESSÃO (candidato adotado antes
            // do cancelamento ser observado) — não se descartam daqui; o
            // próximo Prever/Aplicar/Desfazer deles cuida.
            return;
        }

        if (previa is null)
        {
            return;
        }

        _pedidoPrevisto = pedido;
        PreviewImagem = sessao.LerComparacao(_converter);
        AvisoRegiao = previa.Report.Warnings.Count > 0
            ? string.Join(" · ", previa.Report.Warnings)
            : row.Region.Warning;

        AplicarCommand.NotifyCanExecuteChanged();
        DesfazerCommand.NotifyCanExecuteChanged();
    }

    private bool PodeAplicar() => Visivel && _pedidoPrevisto is { } pedido
        && pedido.Revision == _previsaoSeq && ReferenceEquals(pedido.Session, _sessao)
        && ReferenceEquals(pedido.DocumentPage, _store.Estado(pedido.PageIndex)) && pedido.Session.TemCandidato;

    /// <summary>
    /// Promove a prévia aprovada: o bitmap a 400% vira o estado corrente da
    /// sessão e a decisão entra no armazém — a fonte única do Save.
    /// </summary>
    private void Aplicar()
    {
        if (!PodeAplicar())
        {
            return;
        }

        var pedido = _pedidoPrevisto!;
        pedido.Session.Aplicar();
        _store.AdicionarDecisao(pedido.PageIndex, pedido.Decision);
        DeslocamentoX = DeslocamentoY = string.Empty;
        TamanhoFonte = CorHex = FontFamily = string.Empty;
        DecisionsChanged?.Invoke(this, EventArgs.Empty);
        AtualizarLinhas();

        // A prévia foi promovida — ela não é mais preview, é estado. Um novo
        // ciclo de edição começa do bitmap novo (reexecutar aqui mascararia
        // o texto que acabou de ser desenhado).
        DescartarPrevia();
        AplicadoResumo = ResumoDecisoes();
        OnPropertyChanged(nameof(TemTrabalhoPendente));
        AplicarCommand.NotifyCanExecuteChanged();
        DesfazerCommand.NotifyCanExecuteChanged();
    }

    private bool PodeDesfazer() => _sessao is not null && _sessao.Decisoes.Count > 0;

    private void Desfazer()
    {
        if (_sessao is null || !_sessao.Desfazer())
        {
            return;
        }

        // O armazém acompanha a sessão — a decisão removida sai da fonte do
        // save (a sessão é a dona do bitmap, o armazém é a dona do registro).
        _store.RemoverUltimaDecisao(_pageIndex);
        DecisionsChanged?.Invoke(this, EventArgs.Empty);

        AtualizarLinhas();

        DescartarPrevia();
        AplicadoResumo = ResumoDecisoes();
        OnPropertyChanged(nameof(TemTrabalhoPendente));
        DesfazerCommand.NotifyCanExecuteChanged();
    }

    private string? ResumoDecisoes()
    {
        var decisoes = _sessao?.Decisoes.Count ?? 0;
        return decisoes == 0
            ? null
            : $"{decisoes} região(ões) pendente(s) de salvar nesta página.";
    }

    private void AtualizarLinhas()
    {
        var decisoes = _store.Estado(_pageIndex)?.Decisoes ?? [];
        foreach (var row in Rows)
        {
            var ultima = decisoes.LastOrDefault(d => d.Region.Text.Id == row.Region.Text.Id);
            if (ultima is null) row.MarcarPendente();
            else row.MarcarAplicada(ultima.NewText);
        }
        var selecionada = Rows.FirstOrDefault(r => r.IsSelected);
        if (selecionada is not null) NovoTexto = selecionada.AppliedText ?? selecionada.CurrentText;
    }

    /// <summary>Cria a sessão transitória da página (bitmap render na escala do OCR).</summary>
    private ScannedEditSession? CriarSessao(ScannedPageEditState estado)
    {
        SKBitmap? bitmap = null;
        try
        {
            bitmap = _renderPage(_pageIndex, estado.Escala);
            var sessao = new ScannedEditSession(
                estado.Ocr,
                estado.Camada,
                estado.Plano,
                bitmap,
                estado.PageWidthPt,
                estado.PageHeightPt,
                estado.SharedReferenceCount);
            bitmap = null; // Ownership transferred only after successful construction.
            try
            {
                foreach (var decisao in estado.Decisoes)
                {
                    sessao.Prever(decisao.Region, decisao.NewText, decisao.Options);
                    sessao.Aplicar();
                }
                return sessao;
            }
            catch { sessao.Dispose(); throw; }
        }
        catch (ArgumentException)
        {
            // A sessão recusa bitmap fora da grade do OCR (armadilha 2): o
            // motivo volta legível para a tela, sem derrubar nada.
            AvisoRegiao =
                "Não foi possível abrir a edição desta página: o render não fecha na " +
                "resolução do OCR. Feche e reabra o documento.";
            return null;
        }
        finally { bitmap?.Dispose(); }
    }

    /// <summary>Descarta a prévia pendente da tela (o candidato morre na sessão).</summary>
    private void DescartarPrevia()
    {
        ++_previsaoSeq;
        _previsaoAtual?.Cancel();
        // Um novo Prever substitui o candidato; para descartar de verdade,
        // a sessão expõe o descarte — aqui basta limpar a tela e o botão.
        PreviewImagem = null;
        _pedidoPrevisto = null;
        _sessao?.DescartarCandidato();
        AplicarCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Descarta a sessão transitória (fechar painel, trocar página, documento novo).</summary>
    private void FecharSessao()
    {
        DescartarPrevia();
        _previsaoAtual?.Dispose();
        _previsaoAtual = null;
        PreviewImagem = null;
        _sessao?.Dispose();
        _sessao = null;
        AplicarCommand.NotifyCanExecuteChanged();
        DesfazerCommand.NotifyCanExecuteChanged();
    }

    /// <inheritdoc />
    public void Dispose() => FecharSessao();
}
