using System.Collections.ObjectModel;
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
    public string? AppliedText { get; private set; }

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
/// <b>Afinidade de thread.</b> Tudo roda na thread da UI (o Edit é de
/// região: máscara + fundo + um texto, não a página inteira) — o mesmo
/// padrão da casa: um comando de cada vez, sem reentrância.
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
        PreverCommand = new RelayCommand(Prever, PodePrever);
        AplicarCommand = new RelayCommand(Aplicar, PodeAplicar);
        DesfazerCommand = new RelayCommand(Desfazer, PodeDesfazer);
        FecharCommand = new RelayCommand(() => Visivel = false);
    }

    /// <summary>As linhas da página atual (vazio quando não é escaneada editável).</summary>
    public ObservableCollection<ScannedRegionRow> Rows { get; } = [];

    public IRelayCommand<ScannedRegionRow> SelecionarCommand { get; }

    public IRelayCommand PreverCommand { get; }

    public IRelayCommand AplicarCommand { get; }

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
                PreverCommand.NotifyCanExecuteChanged();
            }
        }
    }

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
        NovoTexto = string.Empty;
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
        OnPropertyChanged(nameof(Titulo));
        OnPropertyChanged(nameof(TemTrabalhoPendente));
    }

    /// <summary>Fecha o painel e descarta a sessão transitória.</summary>
    public void Fechar() => Visivel = false;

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
        AvisoRegiao = row.Region.Warning;

        // Seleção descarta a prévia pendente: a prévia pertence ao par
        // (região, texto) que a gerou — aplicá-la depois de selecionar outra
        // região promoveria uma edição que não é a que está na tela.
        DescartarPrevia();
    }

    private bool PodePrever() =>
        Rows.Any(r => r.IsSelected) && !string.IsNullOrWhiteSpace(NovoTexto);

    /// <summary>
    /// Compõe o preview a 400% da edição pendente — sem mudar o estado da
    /// sessão. O Aplicar só existe depois deste passo (o DoD pede ver antes).
    /// </summary>
    private void Prever()
    {
        var row = Rows.FirstOrDefault(r => r.IsSelected);
        var estado = _store.Estado(_pageIndex);
        if (row is null || estado is null)
        {
            return;
        }

        _sessao ??= CriarSessao(estado);
        if (_sessao is null)
        {
            return;
        }

        try
        {
            var previa = _sessao.Prever(row.Region, NovoTexto);
            PreviewImagem = _converter(previa.Comparacao);
            AvisoRegiao = previa.Report.Warnings.Count > 0
                ? string.Join(" · ", previa.Report.Warnings)
                : row.Region.Warning;
        }
        catch (ObjectDisposedException)
        {
            // A sessão fechou por baixo do painel (documento reaberto).
            FecharSessao();
            return;
        }

        AplicarCommand.NotifyCanExecuteChanged();
        DesfazerCommand.NotifyCanExecuteChanged();
    }

    private bool PodeAplicar() => _sessao is not null && _sessao.TemCandidato;

    /// <summary>
    /// Promove a prévia aprovada: o bitmap a 400% vira o estado corrente da
    /// sessão e a decisão entra no armazém — a fonte única do Save.
    /// </summary>
    private void Aplicar()
    {
        if (_sessao is null || !_sessao.TemCandidato)
        {
            return;
        }

        var row = Rows.FirstOrDefault(r => r.IsSelected);
        var texto = NovoTexto;
        var regiao = row?.Region ?? throw new InvalidOperationException(
            "Nenhuma regiao selecionada para a previa pendente.");

        _sessao.Aplicar();
        _store.AdicionarDecisao(_pageIndex, new ScannedEditDecision(
            regiao, texto, ScannedEditOptions.Default));
        row?.MarcarAplicada(texto);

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

        var row = Rows.FirstOrDefault(r => r.IsSelected);
        row?.MarcarPendente();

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

    /// <summary>Cria a sessão transitória da página (bitmap render na escala do OCR).</summary>
    private ScannedEditSession? CriarSessao(ScannedPageEditState estado)
    {
        try
        {
            var bitmap = _renderPage(_pageIndex, estado.Escala);
            return new ScannedEditSession(
                estado.Ocr,
                estado.Camada,
                estado.Plano,
                bitmap,
                estado.PageWidthPt,
                estado.PageHeightPt,
                estado.SharedReferenceCount);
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
    }

    /// <summary>Descarta a prévia pendente da tela (o candidato morre na sessão).</summary>
    private void DescartarPrevia()
    {
        // Um novo Prever substitui o candidato; para descartar de verdade,
        // a sessão expõe o descarte — aqui basta limpar a tela e o botão.
        PreviewImagem = null;
        _sessao?.DescartarCandidato();
        AplicarCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Descarta a sessão transitória (fechar painel, trocar página, documento novo).</summary>
    private void FecharSessao()
    {
        PreviewImagem = null;
        _sessao?.Dispose();
        _sessao = null;
        AplicarCommand.NotifyCanExecuteChanged();
        DesfazerCommand.NotifyCanExecuteChanged();
    }

    /// <inheritdoc />
    public void Dispose() => FecharSessao();
}
