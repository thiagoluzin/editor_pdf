using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Analysis;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Redaction;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.Storage;
using Serilog;

namespace PDFStudio.UI.Viewing;

/// <summary>Como o zoom foi escolhido.</summary>
public enum PdfZoomMode
{
    /// <summary>Valor fixo escolhido pelo usuario.</summary>
    Free,

    /// <summary>Cabe a largura da janela.</summary>
    FitWidth,

    /// <summary>Cabe a pagina inteira na janela.</summary>
    FitPage,
}

/// <summary>
/// Viewer de paginas: layout, zoom e render sob demanda.
/// </summary>
/// <remarks>
/// <para>
/// Nenhuma pagina e renderizada adiante. A cada mudanca de viewport o viewModel
/// calcula quais paginas estao visiveis (mais uma margem) e pede so essas.
/// Pedidos obsoletos sao descartados na saida da fila — rolar rapido nao
/// enfileira trabalho inutil.
/// </para>
/// <para>
/// O render nativo nao e interrompivel. "Cancelar" aqui significa: (1) nao
/// comecar o que ninguem quer mais, (2) jogar fora o resultado de uma geracao
/// de zoom que ja passou. Quem garante que a pagina certa vai para o lugar
/// certo e o numero de <c>_generation</c> comparado antes de aplicar.
/// </para>
/// </remarks>
public sealed class PdfViewerViewModel : ObservableObject, IDisposable
{
    /// <summary>Paginas renderizadas alem das visiveis, de cada lado.</summary>
    public const int DefaultPreRenderMargin = 2;

    /// <summary>Debounce do zoom: evita re-render a cada passo da roda do mouse.</summary>
    public static readonly TimeSpan ZoomDebounce = TimeSpan.FromMilliseconds(150);

    private const int MaxConcurrentRenders = 4;

    private RenderTarget _renderTarget;
    private long _renderRevision;
    private readonly PageBitmapCache _cache;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _zoomTimer;
    private readonly PriorityQueue<int, double> _queue = new();
    private readonly HashSet<int> _queued = new();
    private readonly HashSet<int> _desired = new();
    private readonly object _gate = new();

    private CancellationTokenSource _cancellation = new();
    private long _generation;
    private int _activeRenders;
    private bool _disposed;

    private PageLayout? _layout;
    private PdfZoomMode _zoomMode = PdfZoomMode.FitWidth;
    private double _zoom = 1.0;
    private double _dpiScale = 1.0;
    private double _viewportTop;
    private double _viewportHeight;
    private double _viewportWidth;
    private int _currentPageIndex;
    private bool _viewportKnown;

    // --- S06: texto, selecao e destaque de busca ---
    private IPageTextProvider? _textProvider;
    private IReadOnlyList<SearchHit> _searchHits = Array.Empty<SearchHit>();
    private int _currentMatchIndex = -1;
    private bool _hasSelection;
    private TextAnchor? _selectionStart;
    private TextAnchor? _selectionEnd;
    private SelectionResult? _selection;
    private readonly HashSet<int> _pagesNeedingOverlay = new();
    private readonly HashSet<int> _pagesWithOverlays = new();

    // --- S09: modo edicao, overlay de objetos e inspetor ---
    private IPageObjectProvider? _objectProvider;
    private bool _isEditMode;
    private string? _selectedObjectId;
    private string? _hoveredObjectId;
    private string? _hoveredTooltip;
    private readonly HashSet<int> _pagesWithObjectOverlays = new();

    // --- S11: edicao no lugar ---
    private ITextEngine _textEngine = new TextEngine();
    private InlineTextEdit? _activeEdit;
    private int _activeEditPage = -1;
    private string? _editMessage;

    // --- S11c: painel de estilo ---
    private IFontCatalog _fontCatalog = new WindowsFontCatalog();

    // --- S11d: modo inserir texto ---
    private bool _isInsertMode;
    private InlineTextEdit? _insertEdit;
    private int _insertEditPage = -1;
    private int _insertDragPage = -1;
    private int _insertPage = -1;
    private ModelBounds _insertBox;
    private double _insertAnchorX;
    private double _insertAnchorY;
    private bool _isInsertDragging;

    // --- S14c: imagem no overlay ---
    private ImageObject? _selectedImage;
    private string? _selectedImageId;
    private bool _isImageDragging;
    private ImageObject? _imageDragTarget;
    private ModelBounds _imageDragOriginal;
    private ImageResizeHandle? _imageDragHandle;
    private double _imageDragAnchorX;
    private double _imageDragAnchorY;
    private int _imageDragPage = -1;
    private string? _imageMessage;
    private readonly HashSet<int> _pagesWithImageOverlays = new();

    // --- S14d: imagem pelos dialogos de arquivo ---
    private bool _isImageInsertMode;
    private bool _isImageInsertDragging;
    private int _imageInsertDragPage = -1;
    private double _imageInsertAnchorX;
    private double _imageInsertAnchorY;
    private bool _preserveImageAspectRatio = true;
    private bool _allowSharedImageReplacement;

    public PdfViewerViewModel(IPdfDocument document, IPageRenderService renderService)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(renderService);

        _renderTarget = new RenderTarget(document, renderService);
        _cache = new PageBitmapCache();
        _dispatcher = Dispatcher.CurrentDispatcher;
        TextStyle = new TextStylePanelViewModel(_fontCatalog);
        Insertion = new TextInsertionPanelViewModel(_fontCatalog);
        Insertion.PropertyChanged += (_, _) => OnPropertyChanged(nameof(HasUnsavedEdits));

        // S14d — os dois botoes de arquivo do inspetor de imagem. O
        // `CanExecute` le as propriedades publicas, entao nao ha estado
        // duplicado aqui: o que o botao pergunta e o que a operacao obedece.
        ReplaceSelectedImageCommand = new RelayCommand(
            () => ReplaceSelectedImage(), () => CanReplaceSelectedImage);
        ExtractSelectedImageCommand = new RelayCommand(
            () => ExtractSelectedImage(), () => CanExtractSelectedImage);

        // Edicao do texto selecionado: a porta VISIVEL do gesto que existia so
        // como duplo clique (ver o remarks da propriedade).
        EditSelectedTextCommand = new RelayCommand(
            () => EditSelectedText(), () => CanEditSelectedText);
        DeleteSelectedTextCommand = new RelayCommand(
            () => DeleteSelectedText(), () => CanDeleteSelectedText);
        MergeSelectedWithNextLineCommand = new RelayCommand(
            () => MergeSelectedWithNextLine(), () => CanMergeSelectedWithNextLine);
        SplitSelectedBlockLinesCommand = new RelayCommand(
            () => SplitSelectedBlockLines(), () => CanSplitSelectedBlockLines);

        PageSizes = Array.Empty<PdfSize>();
        Pages = new ObservableCollection<PdfPageViewModel>();

        _zoomTimer = new DispatcherTimer(ZoomDebounce, DispatcherPriority.Normal, OnZoomDebounceElapsed, _dispatcher);
        _zoomTimer.Stop();
    }

    // ------------------------------------------------------------- estado ----

    public ObservableCollection<PdfPageViewModel> Pages { get; }

    /// <summary>Tamanhos em pontos PDF (ja com rotacao aplicada).</summary>
    public IReadOnlyList<PdfSize> PageSizes { get; private set; }

    public int PageCount => CurrentRenderDocument.PageCount;

    public string FilePath => CurrentRenderDocument.FilePath;
    public string SourcePath => CurrentRenderDocument.SourcePath;
    public string SourceSha256 => CurrentRenderDocument.SourceSha256;

    /// <summary>Incrementado toda vez que um bitmap renderizado é aplicado em uma página.</summary>
    public long RenderRevision => Interlocked.Read(ref _renderRevision);

    private IPdfDocument CurrentRenderDocument
    {
        get
        {
            lock (_gate)
            {
                return _renderTarget.Document;
            }
        }
    }

    /// <summary>Geometria atual; <c>null</c> antes do layout ser montado.</summary>
    public PageLayout? Layout => _layout;

    /// <summary>Zoom (1.0 = 100%: 1 ponto PDF = 1 DIP).</summary>
    public double Zoom
    {
        get => _zoom;
        private set
        {
            var clamped = Math.Clamp(value, MinZoom, MaxZoom);
            if (SetProperty(ref _zoom, clamped))
            {
                OnPropertyChanged(nameof(ZoomPercent));
                ScheduleLayoutRebuild();
            }
        }
    }

    public const double MinZoom = 0.10;
    public const double MaxZoom = 8.00;

    public int ZoomPercent => (int)Math.Round(_zoom * 100);

    public PdfZoomMode ZoomMode
    {
        get => _zoomMode;
        private set => SetProperty(ref _zoomMode, value);
    }

    /// <summary>Escala do monitor (1.0 = 96 DPI). Vem do controle.</summary>
    public double DpiScale
    {
        get => _dpiScale;
        set
        {
            if (value <= 0 || Math.Abs(value - _dpiScale) < 0.001)
            {
                return;
            }

            _dpiScale = value;
            ScheduleLayoutRebuild();
        }
    }

    /// <summary>Pagina atual (1-based) para a barra de status.</summary>
    public int CurrentPage => _currentPageIndex + 1;

    public Thickness PageMargin => new(0, 0, 0, PageLayout.DefaultPageMargin);

    private bool _isSmartDarkMode;

    /// <summary>Margem efetiva de pré-renderização (0 em zoom >= 300% para preservar memória).</summary>
    public int EffectivePreRenderMargin => _zoom >= 3.0 ? 0 : DefaultPreRenderMargin;

    /// <summary>Inverte inteligentemente páginas claras para leitura confortável em modo escuro.</summary>
    public bool IsSmartDarkMode
    {
        get => _isSmartDarkMode;
        set
        {
            if (SetProperty(ref _isSmartDarkMode, value))
            {
                CancelPending();
                _cache.Clear();
                foreach (var page in Pages)
                {
                    page.Image = null;
                }
                RequestVisibleRange();
            }
        }
    }

    /// <summary>
    /// Escala entregue ao PDFium: o zoom do usuario multiplicado pela escala
    /// do monitor, para que a pagina saia nítida em telas de alta densidade.
    /// </summary>
    private double RenderScale => _zoom * _dpiScale;

    /// <summary>Pedido para a view rolar ate um offset vertical (em DIPs).</summary>
    public event EventHandler<double>? ScrollToOffsetRequested;

    // ------------------------------------------------- S06: texto e busca ----

    /// <summary>
    /// Fonte de texto por pagina (S06). Enquanto for <c>null</c> nao ha selecao
    /// nem destaque — so visualizacao.
    /// </summary>
    public IPageTextProvider? TextProvider
    {
        get => _textProvider;
        set
        {
            if (SetProperty(ref _textProvider, value))
            {
                OnPropertyChanged(nameof(CanSelectText));
            }
        }
    }

    public bool CanSelectText => _textProvider is not null;

    /// <summary>Ocorrencias da busca atual, em ordem de leitura.</summary>
    public IReadOnlyList<SearchHit> SearchHits => _searchHits;

    /// <summary>Total de ocorrencias da busca atual.</summary>
    public int MatchCount => _searchHits.Count;

    /// <summary>
    /// Indice (1-based) da ocorrencia em foco, ou 0 quando nao ha busca.
    /// </summary>
    public int CurrentMatchNumber => _currentMatchIndex < 0 ? 0 : _currentMatchIndex + 1;

    public bool HasSelection
    {
        get => _hasSelection;
        private set => SetProperty(ref _hasSelection, value);
    }

    /// <summary>Texto selecionado, pronto para a area de transferencia.</summary>
    public string SelectedText => _selection?.Text ?? string.Empty;

    /// <summary>
    /// Geometria de uma pagina: o unico caminho entre pontos PDF e o controle.
    /// A escala e o <b>zoom</b> (nao zoom x DPI) porque os retangulos de
    /// destaque vivem no espaco do controle, em DIPs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As caixas de texto vem no <b>MediaBox sem rotacao</b> (o extrator
    /// desfaz a rotacao do PdfPig), e o tamanho em <see cref="PageSizes"/>
    /// vem do PDFium <b>ja rotacionado</b}. Este metodo e a costura dos dois:
    /// pega o MediaBox e a rotacao que o proprio texto declara e monta a
    /// geometria, que aplica a rotacao uma unica vez.
    /// </para>
    /// <para>
    /// Quando nao ha provedor de texto (documento aberto antes da busca
    /// existir, ou pagina ainda nao extraida) cai no tamanho exibido com
    /// rotacao zero — suficiente para medir a pagina, e o destaque nao
    /// acontece sem texto de qualquer forma.
    /// </para>
    /// </remarks>
    public PageGeometry GetGeometry(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= PageSizes.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageIndex), pageIndex, $"O documento tem {PageSizes.Count} pagina(s).");
        }

        var text = _textProvider?.GetPageText(pageIndex);
        if (text is not null && text.HasGeometry)
        {
            return new PageGeometry(text.PageWidthPt, text.PageHeightPt, text.Rotation, _zoom);
        }

        var displayed = PageSizes[pageIndex];
        return new PageGeometry(displayed.Width, displayed.Height, 0, _zoom);
    }

    /// <summary>
    /// Publica o resultado de uma busca e pinta os destaques.
    /// </summary>
    public void SetSearchResults(IReadOnlyList<SearchHit> hits)
    {
        _searchHits = hits ?? Array.Empty<SearchHit>();
        _currentMatchIndex = _searchHits.Count > 0 ? 0 : -1;

        OnPropertyChanged(nameof(MatchCount));
        OnPropertyChanged(nameof(CurrentMatchNumber));
        OnPropertyChanged(nameof(SearchHits));

        MarkAllSearchPagesDirty();
        RefreshOverlays();

        if (_currentMatchIndex >= 0)
        {
            RevealCurrentMatch();
        }
    }

    /// <summary>Limpa a busca e os destaques dela.</summary>
    public void ClearSearchResults()
    {
        if (_searchHits.Count == 0 && _currentMatchIndex < 0)
        {
            return;
        }

        MarkAllSearchPagesDirty();
        _searchHits = Array.Empty<SearchHit>();
        _currentMatchIndex = -1;

        OnPropertyChanged(nameof(MatchCount));
        OnPropertyChanged(nameof(CurrentMatchNumber));
        OnPropertyChanged(nameof(SearchHits));
        RefreshOverlays();
    }

    /// <summary>Vai para a proxima ocorrencia (Enter).</summary>
    public void GoToNextMatch() => MoveMatch(+1);

    /// <summary>Vai para a ocorrencia anterior (Shift+Enter).</summary>
    public void GoToPreviousMatch() => MoveMatch(-1);

    private void MoveMatch(int delta)
    {
        if (_searchHits.Count == 0)
        {
            return;
        }

        var next = _currentMatchIndex < 0
            ? 0
            : (_currentMatchIndex + delta + _searchHits.Count) % _searchHits.Count;

        SetCurrentMatch(next);
    }

    private void SetCurrentMatch(int index)
    {
        var previous = _currentMatchIndex;
        _currentMatchIndex = index;
        OnPropertyChanged(nameof(CurrentMatchNumber));

        MarkSearchHitDirty(previous);
        MarkSearchHitDirty(index);
        RefreshOverlays();
        RevealCurrentMatch();
    }

    /// <summary>Rola ate a pagina da ocorrencia em foco.</summary>
    private void RevealCurrentMatch()
    {
        if (_currentMatchIndex < 0 || _currentMatchIndex >= _searchHits.Count)
        {
            return;
        }

        ScrollToPage(_searchHits[_currentMatchIndex].PageIndex);
    }

    // ----------------------------------------------------- S06: selecao ----

    /// <summary>Começa uma selecao a partir do ponto clicado (DIPs na pagina).</summary>
    public void BeginSelection(int pageIndex, double x, double y)
    {
        var anchor = AnchorAt(pageIndex, x, y);
        if (anchor is null)
        {
            ClearSelection();
            return;
        }

        _selectionStart = anchor;
        _selectionEnd = anchor;
        UpdateSelection();
    }

    /// <summary>Arrasta a selecao ate o ponto (mouse move com botao pressionado).</summary>
    public void ExtendSelection(int pageIndex, double x, double y)
    {
        if (_selectionStart is null)
        {
            return;
        }

        var anchor = AnchorAt(pageIndex, x, y);
        if (anchor is null)
        {
            return;
        }

        if (anchor == _selectionEnd)
        {
            return;
        }

        _selectionEnd = anchor;
        UpdateSelection();
    }

    /// <summary>Solta o mouse: mantem a selecao (para Ctrl+C).</summary>
    public void EndSelection()
    {
        // Nada a fazer: a selecao ja foi calculada no ultimo Extend.
        // O metodo existe para o controle ter um ponto de fim explicito.
    }

    public void ClearSelection()
    {
        if (_selectionStart is null && _selectionEnd is null)
        {
            return;
        }

        MarkSelectionPagesDirty();
        _selectionStart = null;
        _selectionEnd = null;
        _selection = null;
        HasSelection = false;
        OnPropertyChanged(nameof(SelectedText));
        RefreshOverlays();
    }

    private TextAnchor? AnchorAt(int pageIndex, double x, double y)
    {
        if (_textProvider is null || pageIndex < 0 || pageIndex >= PageSizes.Count)
        {
            return null;
        }

        var pageText = _textProvider.GetPageText(pageIndex);
        if (pageText.Words.Count == 0)
        {
            return null;
        }

        var geometry = GetGeometry(pageIndex);

        // O ponto pode vir de fora do bitmap (margem, borda): limita ao
        // tamanho da pagina para o "mais proximo" nao escolher uma palavra
        // da pagina vizinha.
        var clampedX = Math.Clamp(x, 0, Math.Max(1, geometry.PixelWidth));
        var clampedY = Math.Clamp(y, 0, Math.Max(1, geometry.PixelHeight));

        var word = SelectionResolver.FindWordAt(pageText, geometry, clampedX, clampedY);
        return word < 0 ? null : new TextAnchor(pageIndex, word);
    }

    private void UpdateSelection()
    {
        if (_textProvider is null || _selectionStart is null || _selectionEnd is null)
        {
            return;
        }

        MarkSelectionPagesDirty();

        _selection = SelectionResolver.Resolve(
            _textProvider,
            GetGeometry,
            _selectionStart.Value,
            _selectionEnd.Value);

        HasSelection = !_selection.IsEmpty;
        OnPropertyChanged(nameof(SelectedText));

        MarkSelectionPagesDirty();
        RefreshOverlays();
    }

    // ---------------------------------------- S09: modo edicao e overlay ----

    /// <summary>
    /// Fonte dos objetos por pagina (S09). Enquanto for <c>null</c> o modo
    /// edicao nao tem o que desenhar.
    /// </summary>
    public IPageObjectProvider? ObjectProvider
    {
        get => _objectProvider;
        set
        {
            if (SetProperty(ref _objectProvider, value))
            {
                OnPropertyChanged(nameof(CanInspectObjects));
                _pagesNeedingOverlay.UnionWith(_pagesWithObjectOverlays);
                MarkVisiblePagesDirty();
                RefreshOverlays();

                // A analise acabou de chegar. Se o usuario JA tinha ligado o modo
                // edicao (e recebido o "aguarde um instante"), a mensagem sai
                // agora — senao ela ficaria na barra descrevendo um passado.
                if (_isEditMode)
                {
                    AvisarSobreEdicaoDoObjeto();
                }
            }
        }
    }

    public bool CanInspectObjects => _objectProvider is not null;

    /// <summary>
    /// Modo "Editar PDF": desenha o quadrilatero de cada objeto de texto.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 6.</b> Ligar o modo marca para reconstrucao apenas as
    /// paginas <b>realizadas</b> (as visiveis e a margem de pre-render), nao as
    /// 500. Sem isso, um documento de 500 paginas com 200 objetos cada criaria
    /// 100 mil elementos WPF de uma vez.
    /// </para>
    /// <para>
    /// <b>Armadilha nº 7.</b> Alternar o modo nao pede render nenhum ao PDFium:
    /// mexe so nas colecoes de overlay.
    /// </para>
    /// </remarks>
    public bool IsEditMode
    {
        get => _isEditMode;
        set
        {
            if (!SetProperty(ref _isEditMode, value))
            {
                return;
            }

            if (!value)
            {
                // Desligar tambem precisa limpar o que ja foi construido.
                _hoveredObjectId = null;
                _hoveredTooltip = null;
                OnPropertyChanged(nameof(HoverTooltip));

                // S14c — a imagem selecionada tambem sai. Um gesto interrompido
                // no meio tem de devolver a caixa, senao a imagem fica na posicao
                // do arrasto sem nenhum comando para desfazer.
                CancelImageDrag();

                // S14d — o modo de insercao de imagem cai junto, e pelo mesmo
                // motivo: sem o modo de edicao nao ha overlay, nem alcas, nem
                // inspetor. Deixar o modo armado faria o proximo arrasto criar um
                // bloco invisivel.
                IsImageInsertMode = false;

                SetSelection(null, null);
            }

            _pagesNeedingOverlay.UnionWith(_pagesWithObjectOverlays);
            MarkVisiblePagesDirty();
            RefreshOverlays();

            if (value)
            {
                AvisarSobreEdicaoDoObjeto();
            }
        }
    }

    /// <summary>
    /// Explica, na barra de status, por que um clique pode nao abrir nada.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O silencio era o defeito.</b> Num PDF escaneado nao existe objeto de
    /// texto no conteudo: o modo "Editar PDF" liga, o usuario clica num campo e
    /// <i>nada</i> acontece — sem uma linha de explicacao em lugar nenhum. A
    /// pagina escaneada se edita pelo painel de regioes (<c>F9</c>) ou pelo OCR,
    /// e o usuario nao tem como adivinhar isso pela tela.
    /// </para>
    /// <para>
    /// A mesma cortesia vale para a analise em andamento: ela roda em segundo
    /// plano, e ate ela chegar o clique tambem nao responde. Dizer "aguarde um
    /// instante" e melhor que deixar concluir que o programa esta quebrado.
    /// </para>
    /// </remarks>
    private void AvisarSobreEdicaoDoObjeto()
    {
        var pagina = CurrentPage - 1;

        if (_objectProvider?.GetPageModel(pagina) is not { } modelo)
        {
            EditMessage =
                "A analise desta pagina ainda nao chegou — aguarde um instante e clique de novo.";
            return;
        }

        // O que decide e o texto VISIVEL, nao a existencia de blocos: uma pagina
        // escaneada depois do OCR tem a camada invisivel (Tr 3) e `HasText` seria
        // verdadeiro — mas nada aqui pode ser editado no lugar, porque o que esta
        // na folha e tinta, nao texto. Quem edita scan e o painel de regioes.
        EditMessage = modelo.VisibleTextCount == 0
            ? modelo.InvisibleTextCount > 0
                ? "Esta pagina e uma imagem escaneada: o texto que o OCR gravou e invisivel e " +
                  "nao se edita no lugar. Use Regioes da pagina escaneada (F9)."
                : "Esta pagina nao tem texto vetorial para editar (pagina escaneada). " +
                  "Rode o OCR (Documento > Reconhecer texto da pagina) ou use " +
                  "Regioes da pagina escaneada (F9)."
            : null;
    }

    /// <summary>Objeto selecionado no inspetor, ou <c>null</c>.</summary>
    public TextObject? SelectedObject { get; private set; }

    /// <summary>Id do objeto selecionado (<c>p0/t3</c>), ou <c>null</c>.</summary>
    public string? SelectedObjectId => _selectedObjectId;

    public bool HasObjectSelection => _selectedObjectId is not null;

    /// <summary>
    /// Verdadeiro quando ha <b>qualquer</b> objeto selecionado — texto ou imagem.
    /// </summary>
    /// <remarks>
    /// <b>E o que decide o estado vazio do inspetor.</b> <see cref="HasObjectSelection"/>
    /// continua sendo "ha texto selecionado", porque e o que o painel de estilo
    /// pergunta; usar aquela propriedade para esconder o texto de "nada
    /// selecionado" deixaria a mensagem na tela junto da secao de imagem (S14c).
    /// </remarks>
    public bool HasAnySelection => _selectedObjectId is not null || _selectedImageId is not null;

    /// <summary>
    /// Campos do painel de propriedades, prontos para exibir.
    /// </summary>
    /// <remarks>
    /// A projecao mora em <see cref="TextObjectDescription"/>, no modelo, e nao
    /// aqui: e o que permite testar as regras das armadilhas nº 10 e nº 11 sem
    /// subir WPF (o projeto de teste de unidade nao referencia <c>PDFStudio.UI</c>).
    /// </remarks>
    public TextObjectDescription Description => SelectedObject is null
        ? TextObjectDescription.None
        : TextObjectDescription.From(SelectedObject);

    /// <summary>
    /// Tooltip do objeto sob o cursor, ou <c>null</c> quando nao ha nenhum.
    /// </summary>
    /// <remarks>
    /// <b>Por que um tooltip so, no <c>Image</c>, e nao um por poligono:</b> a
    /// camada de quadrilateros precisa de <c>IsHitTestVisible=False</c> para o
    /// clique chegar ao bitmap e ser medido com a mesma geometria que desenhou
    /// (armadilha nº 1). Um <c>ToolTip</c> por poligono exigiria hit-test nos
    /// poligonos, o que quebraria essa identidade. Entao o tooltip vem do
    /// objeto que o <b>hit-test do modelo</b> apontou.
    /// </remarks>
    public string? HoverTooltip => _hoveredTooltip;

    /// <summary>
    /// Objeto sob um ponto, em pixels de dispositivo relativos a pagina.
    /// </summary>
    /// <remarks>
    /// O hit-test e <b>por quadrilatero</b> (<c>point-in-quad</c>), nao por AABB:
    /// em texto de angulo quebrado o AABB seleciona o vizinho (armadilha nº 2).
    /// A geometria sai de <c>DisplayGeometry</c>, que usa rotacao <b>zero</b>
    /// sobre o tamanho exibido — os quadrilateros do modelo ja vem no espaco
    /// exibido (armadilha nº 1: nenhuma conta de rotacao aqui).
    /// </remarks>
    public TextObject? HitTestObject(int pageIndex, double xPx, double yPx)
    {
        var page = _objectProvider?.GetPageModel(pageIndex);
        return page is null
            ? null
            : TextObjectHitTester.HitTest(page, TextObjectHitTester.DisplayGeometry(page, _zoom), xPx, yPx);
    }

    /// <summary>
    /// Objeto sob um ponto, <b>texto ou imagem</b>, escolhido pelo que esta
    /// desenhado por cima (S14c).
    /// </summary>
    /// <remarks>
    /// <b>E o picker mesclado, e nao os dois hit-tests em sequencia.</b> Em
    /// <c>hard-15</c> as cinco caixas de texto caem <i>dentro</i> da caixa da
    /// imagem: perguntar "tem imagem?" antes de "tem texto?" selecionaria a
    /// imagem num clique sobre o texto. Quem decide e
    /// <see cref="PageObjectHitTester"/>, comparando a ordem de desenho — e essa
    /// decisao tem teste de unidade, porque mora no Core.
    /// </remarks>
    public PageObjectHit HitTestPageObject(int pageIndex, double xPx, double yPx)
    {
        var page = _objectProvider?.GetPageModel(pageIndex);
        return page is null
            ? PageObjectHit.Empty
            : PageObjectHitTester.Pick(page, TextObjectHitTester.DisplayGeometry(page, _zoom), xPx, yPx);
    }

    public event EventHandler<(int PageIndex, double NormalizedX, double NormalizedY)>? ScannedPagePointClicked;

    /// <summary>Seleciona o objeto sob o ponto, ou limpa a selecao se nao houver.</summary>
    public void SelectObjectAt(int pageIndex, double xPx, double yPx)
    {
        var achado = HitTestPageObject(pageIndex, xPx, yPx);
        SetSelection(achado.Text, achado.Image);
        if (achado.Text is null)
        {
            RaiseScannedPagePointClicked(pageIndex, xPx, yPx);
        }
    }

    /// <summary>Limpa a selecao de objeto (<c>Esc</c> e clique no vazio).</summary>
    public void ClearObjectSelection() => SetSelection(null, null);

    /// <summary>
    /// Trata o clique do botao esquerdo no modo edicao: escolhe o objeto sob o
    /// ponto e, quando e imagem, ja arma o gesto (S14c).
    /// </summary>
    /// <returns>
    /// <c>true</c> quando um gesto de imagem comecou — o controle deve capturar o
    /// mouse para receber os movimentos fora da pagina.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>A alca da imagem JA selecionada vem antes do picker.</b> A alca fica
    /// metade para fora do quadrilatero: pegando pelo lado de fora, o picker nao
    /// encontra imagem nenhuma e a selecao seria perdida no exato instante em que
    /// o usuario ia redimensionar. Pior: o clique cairia no texto que estiver
    /// embaixo e o gesto comecaria no objeto errado.
    /// </para>
    /// <para>
    /// <b>Fora da alca, quem decide e <see cref="PageObjectHitTester"/>.</b> Nao
    /// sao dois hit-tests em sequencia: em <c>hard-15</c> a caixa da imagem contem
    /// as cinco caixas de texto, e so a ordem de desenho diz quem esta por cima.
    /// </para>
    /// <para>
    /// <b>Toda a geometria fica aqui, e nao no code-behind.</b> O controle so
    /// entrega pixel de dispositivo; o projeto de teste de unidade nao referencia
    /// <c>PDFStudio.UI</c>, entao uma conta escrita la nasceria sem teste
    /// (armadilha nº 8 da S09).
    /// </para>
    /// </remarks>
    public bool BeginObjectGesture(int pageIndex, double xPx, double yPx)
    {
        var page = _objectProvider?.GetPageModel(pageIndex);
        if (page is null)
        {
            return false;
        }

        var geometry = TextObjectHitTester.DisplayGeometry(page, _zoom);
        var ponto = geometry.ToPoints(xPx, yPx);

        if (_selectedImage is { } atual && atual.PageIndex == pageIndex && CanDragSelectedImage)
        {
            var alca = ImageDragPlanner.HandleAt(
                ImageObjectHitTester.DisplayQuad(atual), ponto.X, ponto.Y, HandleHitPx / _zoom);

            if (alca is not null)
            {
                // Mantem a selecao: o gesto e a continuacao dela, nao uma troca.
                return BeginImageDrag(pageIndex, xPx, yPx);
            }
        }

        var achado = PageObjectHitTester.Pick(page, geometry, xPx, yPx);
        SetSelection(achado.Text, achado.Image);
        if (achado.Text is null)
        {
            RaiseScannedPagePointClicked(pageIndex, xPx, yPx);
        }

        // Comecar o gesto ja no clique e o que faz "clicar e arrastar" mover a
        // imagem num so movimento. Sem movimento, o fim do gesto nao empilha
        // comando nenhum e a mensagem explica como mover.
        return achado.Image is not null && BeginImageDrag(pageIndex, xPx, yPx);
    }

    // ------------------------------------------- S14c: imagem no overlay ----

    /// <summary>Imagem selecionada, ou <c>null</c>.</summary>
    public ImageObject? SelectedImage => _selectedImage;

    /// <summary>Id da imagem selecionada (<c>p0/i0</c>), ou <c>null</c>.</summary>
    public string? SelectedImageId => _selectedImageId;

    /// <summary>Verdadeiro quando a selecao atual e uma imagem.</summary>
    public bool HasImageSelection => _selectedImageId is not null;

    /// <summary>
    /// Verdadeiro quando a imagem selecionada aceita ser movida ou
    /// redimensionada.
    /// </summary>
    /// <remarks>
    /// <b>Quem responde e o modelo, nao a interface.</b>
    /// <see cref="ImageObject.CanTransform"/> e a unica regra de "esta imagem
    /// aceita gesto" — uma segunda regra aqui e o defeito que a S09 fechou
    /// (armadilha nº 8). A imagem inline do <c>hard-08</c> e selecionavel e
    /// devolve <c>false</c>.
    /// </remarks>
    public bool CanDragSelectedImage => _selectedImage is { IsDeleted: false, CanTransform: true };

    /// <summary>
    /// Verdadeiro quando o selo de "nao aceita mover nem redimensionar" deve
    /// aparecer.
    /// </summary>
    /// <remarks>
    /// <b>Uma imagem apagada nao entra aqui.</b> Depois do <c>Delete</c> a
    /// selecao fica (para a mensagem nao sumir junto), e o selo diria "nao aceita
    /// mover nem redimensionar" sobre uma imagem que <i>nao existe mais</i> — o
    /// motivo errado para o usuario. O estado dela e outro, e ele aparece em
    /// <see cref="ImageStateText"/>.
    /// </remarks>
    public bool ShowsImageTransformWarning =>
        _selectedImage is { IsDeleted: false, CanTransform: false };

    /// <summary>Verdadeiro enquanto um gesto de imagem esta em andamento.</summary>
    public bool IsImageDragging => _isImageDragging;

    /// <summary>Alca que o gesto atual esta puxando, ou <c>null</c> quando move.</summary>
    public ImageResizeHandle? ImageDragHandle => _imageDragHandle;

    /// <summary>
    /// Ultima mensagem sobre a imagem: motivo da recusa, aviso de resolucao ou
    /// confirmacao do gesto.
    /// </summary>
    /// <remarks>
    /// <b>O aviso de resolucao e do motor.</b> Quem calcula o dpi efetivo e
    /// <c>ImageEngine.LowResolutionWarning</c>, sobre a caixa <b>de destino</b> —
    /// redimensionar nao reamostra, entao esticar a imagem derruba o dpi e
    /// encolher aumenta. Uma conta de dpi aqui daria um segundo numero para a
    /// mesma coisa.
    /// </remarks>
    public string? ImageMessage
    {
        get => _imageMessage;
        private set
        {
            _imageMessage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasImageMessage));
        }
    }

    /// <summary>Verdadeiro quando ha uma mensagem de imagem para mostrar.</summary>
    /// <remarks>
    /// <b>Booleano, e nao um conversor de string para visibilidade.</b> E o mesmo
    /// padrao de <c>IsRefused</c>/<c>ShowsWarning</c> dos paineis da S11c/S11d:
    /// um conversor a mais seria um lugar a mais para errar a regra, e a regra
    /// ("tem mensagem?") e uma linha.
    /// </remarks>
    public bool HasImageMessage => !string.IsNullOrEmpty(_imageMessage);

    /// <summary>Descricao da imagem selecionada, para o inspetor.</summary>
    public string ImageSamplesText => _selectedImage is null
        ? "-"
        : string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{_selectedImage.WidthInSamples} x {_selectedImage.HeightInSamples} px " +
            $"({_selectedImage.BitsPerComponent} bpc)");

    /// <summary>Dpi efetivo da imagem selecionada, ja com a caixa corrente.</summary>
    public string ImageDpiText => _selectedImage is null
        ? "-"
        : string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{_selectedImage.EffectiveDpi:0.#} dpi");

    /// <summary>Espaco de cor declarado, ou o que a imagem inline nao declara.</summary>
    public string ImageColorSpaceText => _selectedImage?.ColorSpace ?? "nao declarado";

    /// <summary>Filtros declarados, na ordem do PDF.</summary>
    public string ImageFiltersText => _selectedImage is null || _selectedImage.Filters.Count == 0
        ? "sem filtro (bytes crus)"
        : string.Join(", ", _selectedImage.Filters);

    /// <summary>Caixa corrente da imagem, em pontos.</summary>
    public string ImageBoundsText => _selectedImage is null
        ? "-"
        : string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{_selectedImage.CurrentBounds.Width:0.#} x {_selectedImage.CurrentBounds.Height:0.#} pt " +
            $"em ({_selectedImage.CurrentBounds.Left:0.#}, {_selectedImage.CurrentBounds.Bottom:0.#})");

    /// <summary>
    /// O que esta pendente na imagem selecionada (mover, redimensionar, apagar,
    /// trocar).
    /// </summary>
    public string ImageStateText
    {
        get
        {
            if (_selectedImage is null)
            {
                return "-";
            }

            var partes = new List<string>(5);
            if (_selectedImage.IsDeleted)
            {
                partes.Add("apagada");
            }

            // S14d — o bloco novo E uma alteracao pendente por si so: ele nao
            // esta no arquivo e so entra nele no Save. Sem esta linha o inspetor
            // diria "sem alteracao pendente" logo depois de inserir, que e o
            // oposto do que esta acontecendo.
            if (_selectedImage.IsInserted && !_selectedImage.IsDeleted)
            {
                partes.Add("bloco novo: entra no arquivo ao salvar");
            }

            if (_selectedImage.IsMovedOrResized)
            {
                partes.Add("movida ou redimensionada");
            }

            if (_selectedImage.Replacement is not null)
            {
                partes.Add("troca pedida");
            }

            if (!_selectedImage.CanTransform && !_selectedImage.IsDeleted)
            {
                partes.Add(_selectedImage.IsInline
                    ? "inline: nao aceita mover nem redimensionar"
                    : "sem cm proprio: nao aceita mover nem redimensionar");
            }

            return partes.Count == 0 ? "sem alteracao pendente" : string.Join("; ", partes);
        }
    }

    /// <summary>
    /// Aviso de resolucao baixa para a caixa <b>corrente</b> da imagem
    /// selecionada, ou <c>null</c>.
    /// </summary>
    public string? ImageWarning => _selectedImage is null || _selectedImage.IsDeleted
        ? null
        : ImageEngine.LowResolutionWarning(_selectedImage);

    /// <summary>Verdadeiro quando a caixa corrente da imagem merece aviso de dpi.</summary>
    public bool HasImageWarning => ImageWarning is not null;

    /// <summary>Seleciona a imagem sob o ponto, se houver.</summary>
    public ImageObject? SelectImageAt(int pageIndex, double xPx, double yPx)
    {
        var page = _objectProvider?.GetPageModel(pageIndex);
        if (page is null)
        {
            return null;
        }

        var imagem = ImageObjectHitTester.HitTest(
            page, TextObjectHitTester.DisplayGeometry(page, _zoom), xPx, yPx);

        SetSelection(null, imagem);
        return imagem;
    }

    /// <summary>
    /// Comeca um gesto de imagem no ponto informado (em pixels de dispositivo).
    /// </summary>
    /// <returns>
    /// <c>true</c> quando o gesto comecou; <c>false</c> quando nao ha imagem
    /// selecionada, quando ela nao aceita gesto, ou quando o ponto nao esta nela.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>Mover e redimensionar comecam no mesmo lugar e divergem na alca.</b> Se
    /// o ponto esta a menos de <c>HandleHitPx</c> de um canto, o gesto
    /// redimensiona; se esta dentro da imagem, move. Quem decide isso e
    /// <see cref="ImageDragPlanner.HandleAt"/>, no Core, com a tolerancia ja
    /// convertida de pixels para pontos.
    /// </para>
    /// <para>
    /// <b>A caixa de origem e guardada aqui e nao lida do modelo no fim.</b> O
    /// arrasto escreve <c>CurrentBounds</c> a cada movimento para a moldura
    /// seguir o ponteiro, e o construtor de <c>ImageBoundsCommand</c> captura a
    /// caixa de origem <b>na construcao</b> — montar o comando no fim do arrasto
    /// com o modelo ja movido gravaria a origem errada e o <c>Ctrl+Z</c> nao
    /// desfaria nada.
    /// </para>
    /// </remarks>
    public bool BeginImageDrag(int pageIndex, double xPx, double yPx)
    {
        var page = _objectProvider?.GetPageModel(pageIndex);
        if (page is null || _selectedImage is null || _selectedImage.PageIndex != pageIndex)
        {
            return false;
        }

        if (_selectedImage.IsDeleted)
        {
            // Apagada e ainda nao salva: o gesto nao tem o que mover. A mensagem
            // diz a saida, em vez de cair no motivo de "sem cm proprio", que
            // seria falso.
            ImageMessage = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{_selectedImage.Id} foi apagada: use Ctrl+Z para traze-la de volta antes de mover.");
            return false;
        }

        if (!_selectedImage.CanTransform)
        {
            // Recusa com o motivo do MOTOR, nao um gesto que nao faz nada.
            ImageMessage = ImageEngine.PlanTransform(_selectedImage, _selectedImage.CurrentBounds).Warning
                ?? "Esta imagem nao aceita mover nem redimensionar.";
            return false;
        }

        var geometry = TextObjectHitTester.DisplayGeometry(page, _zoom);
        var ponto = geometry.ToPoints(xPx, yPx);

        // O quadrilatero EXIBIDO, o mesmo que o overlay desenha as alcas em cima
        // (S14c). Pegar pela caixa alinhada poria a zona de pega fora da alca
        // visivel assim que o cm da imagem tivesse rotacao.
        var alca = ImageDragPlanner.HandleAt(
            ImageObjectHitTester.DisplayQuad(_selectedImage), ponto.X, ponto.Y, HandleHitPx / _zoom);

        _isImageDragging = true;
        _imageDragTarget = _selectedImage;
        _imageDragOriginal = _selectedImage.CurrentBounds;
        _imageDragHandle = alca;
        _imageDragAnchorX = ponto.X;
        _imageDragAnchorY = ponto.Y;
        _imageDragPage = pageIndex;
        ImageMessage = null;

        OnPropertyChanged(nameof(IsImageDragging));
        OnPropertyChanged(nameof(ImageDragHandle));
        return true;
    }

    /// <summary>
    /// Atualiza o gesto: a caixa da imagem acompanha o ponteiro.
    /// </summary>
    /// <remarks>
    /// <b>Aqui nao se empilha comando nenhum.</b> Um comando por
    /// <c>MouseMove</c> encheria a pilha de undo com dezenas de entradas — a
    /// janela de coalescing de 200 ms so junta o que chega dentro dela, e um
    /// arrasto lento gera varias. O comando unico do gesto e montado no fim.
    /// </remarks>
    public void UpdateImageDrag(int pageIndex, double xPx, double yPx)
    {
        if (!_isImageDragging || _imageDragTarget is null || pageIndex != _imageDragPage)
        {
            return;
        }

        var page = _objectProvider?.GetPageModel(pageIndex);
        if (page is null)
        {
            return;
        }

        var geometry = TextObjectHitTester.DisplayGeometry(page, _zoom);
        var ponto = geometry.ToPoints(xPx, yPx);

        var nova = ImageDragPlanner.BoundsFromDrag(
            _imageDragOriginal, _imageDragHandle, ponto.X - _imageDragAnchorX, ponto.Y - _imageDragAnchorY);

        // A caixa anda mesmo abaixo do piso: o usuario ve o que esta fazendo e a
        // recusa aparece no fim. Travar a caixa no piso daria a impressao de que
        // a imagem parou de seguir o ponteiro.
        _imageDragTarget.CurrentBounds = nova;

        // So o motivo do GESTO aqui. O aviso de dpi tem caixa propria
        // (`ImageWarning`): repetir o mesmo texto nas duas deixa o painel com
        // duas mensagens iguais, que foi o que a captura da S14c mostrou.
        ImageMessage = ImageDragPlanner.Problem(_imageDragOriginal, nova);

        MarkVisiblePagesDirty();
        RefreshOverlays();
        OnPropertyChanged(nameof(ImageBoundsText));
        OnPropertyChanged(nameof(ImageDpiText));
        OnPropertyChanged(nameof(ImageStateText));
        OnPropertyChanged(nameof(ImageWarning));
    }

    /// <summary>
    /// Termina o gesto e empilha <b>um</b> comando.
    /// </summary>
    /// <returns>O comando empilhado, ou <c>null</c> quando nada mudou.</returns>
    /// <remarks>
    /// <para>
    /// <b>A caixa volta para a origem antes de montar o comando.</b> O arrasto
    /// escreveu <c>CurrentBounds</c> a cada movimento, e o construtor de
    /// <c>ImageBoundsCommand</c> guarda <c>image.CurrentBounds</c> como memento
    /// de origem. Montar com o modelo ja movido faria o <c>Undo</c> restaurar a
    /// caixa <i>final</i> — um <c>Ctrl+Z</c> que nao desfaz nada, sem erro
    /// nenhum aparecendo.
    /// </para>
    /// <para>
    /// <b>Sem movimento, nenhum comando.</b> O construtor <b>lanca</b> quando a
    /// caixa de destino e a de origem; a interface descobre isso por
    /// <see cref="ImageDragPlanner.Problem"/>, antes, e nao por excecao.
    /// </para>
    /// </remarks>
    public ICommand? EndImageDrag()
    {
        if (!_isImageDragging || _imageDragTarget is null)
        {
            return null;
        }

        var alvo = _imageDragTarget;
        var destino = alvo.CurrentBounds;
        var alca = _imageDragHandle;

        _isImageDragging = false;
        _imageDragTarget = null;
        _imageDragHandle = null;
        _imageDragPage = -1;
        OnPropertyChanged(nameof(IsImageDragging));
        OnPropertyChanged(nameof(ImageDragHandle));

        // Devolve o modelo ao estado do inicio do gesto para o comando capturar a
        // origem certa; `Push` executa e leva de volta ao destino.
        alvo.CurrentBounds = _imageDragOriginal;

        if (ImageDragPlanner.Problem(_imageDragOriginal, destino) is { } motivo)
        {
            ImageMessage = motivo;
            MarkVisiblePagesDirty();
            RefreshOverlays();
            return null;
        }

        ICommand comando;
        try
        {
            comando = alca is null
                ? new MoveImageCommand(alvo, destino)
                : new ResizeImageCommand(alvo, destino);
        }
        catch (InvalidOperationException ex)
        {
            // O motor recusou (imagem sem cm, CTM degenerada, caixa sem area). A
            // mensagem dele e o motivo legivel.
            alvo.CurrentBounds = _imageDragOriginal;
            ImageMessage = ex.Message;
            MarkVisiblePagesDirty();
            RefreshOverlays();
            return null;
        }

        Stack?.Push(comando);

        // A confirmacao do gesto, sempre — e nao o aviso de dpi no lugar dela.
        // O aviso ja tem caixa propria (`ImageWarning`); trocar a confirmacao por
        // ele escondia "o que foi gravado" justo quando a imagem ficou com dpi
        // baixo, que e quando o usuario mais precisa saber a caixa nova.
        ImageMessage = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{alvo.Id}: {destino.Width:0.#} x {destino.Height:0.#} pt em " +
            $"({destino.Left:0.#}, {destino.Bottom:0.#}). Use Salvar para gravar no arquivo.");

        MarkVisiblePagesDirty();
        RefreshOverlays();
        OnPropertyChanged(nameof(ImageBoundsText));
        OnPropertyChanged(nameof(ImageDpiText));
        OnPropertyChanged(nameof(ImageStateText));
        OnPropertyChanged(nameof(ImageWarning));
        return comando;
    }

    /// <summary>Aborta o gesto e devolve a imagem a caixa do inicio.</summary>
    /// <remarks>
    /// <b>E o caminho do <c>Esc</c> e do botao solto fora da pagina.</b> Sem
    /// devolver a caixa, o modelo ficaria com a posicao do meio do arrasto e
    /// nenhum comando na pilha para desfazer — a imagem teria "andado sozinha".
    /// </remarks>
    public void CancelImageDrag()
    {
        if (!_isImageDragging)
        {
            return;
        }

        if (_imageDragTarget is not null)
        {
            _imageDragTarget.CurrentBounds = _imageDragOriginal;
        }

        _isImageDragging = false;
        _imageDragTarget = null;
        _imageDragHandle = null;
        _imageDragPage = -1;
        ImageMessage = null;

        OnPropertyChanged(nameof(IsImageDragging));
        OnPropertyChanged(nameof(ImageDragHandle));
        OnPropertyChanged(nameof(ImageBoundsText));
        OnPropertyChanged(nameof(ImageDpiText));
        OnPropertyChanged(nameof(ImageStateText));
        OnPropertyChanged(nameof(ImageWarning));

        MarkVisiblePagesDirty();
        RefreshOverlays();
    }

    // --------------------- S14d: imagem pelos dialogos de arquivo ----

    /// <summary>
    /// Diálogos de arquivo de imagem (abrir imagem, extrair imagem).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Injetado pelo shell, como a <see cref="Stack"/>.</b> O ViewModel opera
    /// a imagem (tem o modelo, a seleção e a pilha); quem conhece
    /// <c>Microsoft.Win32</c> é o App. Sem a injeção as três operações recusam
    /// com motivo legível, em vez de derrubar a janela com
    /// <c>NullReferenceException</c>.
    /// </para>
    /// <para>
    /// <b>Por que não é o <c>IFileDialogService</c> do App.</b> Este projeto não
    /// referencia o App (é o contrário), então o contrato mora aqui e a
    /// implementação lá.
    /// </para>
    /// </remarks>
    public IImageFileDialogs? ImageDialogs { get; set; }

    /// <summary>
    /// Modo "Inserir imagem": o arrasto define a caixa e o diálogo traz o
    /// arquivo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Mesmo desenho do "Inserir texto" (S11d), e não um paralelo.</b> Os dois
    /// são um <i>arrasto</i> que cria um objeto que ainda não existe, e é por
    /// isso que a borracha e a conversão da caixa são reaproveitadas
    /// (<see cref="PdfPageViewModel.InsertBox"/> e
    /// <c>TextInsertionPlanner.BoxFromDrag</c> — geometria pura, apesar do nome).
    /// </para>
    /// <para>
    /// <b>Armar um modo desarma o outro.</b> Os dois usam o botão esquerdo e a
    /// mesma borracha; dois modos armados ao mesmo tempo não têm significado, e
    /// deixar os dois ligados faria o arrasto pertencer a um modo que o usuário
    /// esqueceu que estava ligado.
    /// </para>
    /// </remarks>
    public bool IsImageInsertMode
    {
        get => _isImageInsertMode;
        set
        {
            if (!SetProperty(ref _isImageInsertMode, value))
            {
                return;
            }

            if (value)
            {
                // Liga o modo de edicao junto. O bloco novo so existe para a
                // interface dentro dele: o overlay de imagem, as alcas e a
                // mensagem de confirmacao vivem todos no inspetor do modo de
                // edicao. Armar "Inserir imagem" com o modo desligado gravaria o
                // bloco e nao mostraria nada — "inserir no escuro", que e o
                // defeito que esta sessao existe para fechar.
                IsEditMode = true;

                IsInsertMode = false;
                ClearObjectSelection();
                return;
            }

            CancelImageInsertDrag();
        }
    }

    /// <summary>O botão esquerdo está desenhando a caixa da imagem a inserir.</summary>
    public bool IsImageInsertDragging => _isImageInsertDragging;

    /// <summary>O modo de inserção de imagem está armado e há onde inserir.</summary>
    public bool CanInsertImage => _isImageInsertMode && CanInspectObjects;

    /// <summary>Preservar a proporção ao trocar a imagem. Marcado por padrão.</summary>
    /// <remarks>
    /// <para>
    /// <b>Marcado, e não desmarcado como no Core.</b> O padrão do motor é
    /// "estica de propósito"; o da tela é "não distorce". Quem quiser esticar
    /// desmarca — e a recusa por proporção incompatível diz exatamente isso, em
    /// vez de aplicar uma distorção que o usuário não pediu.
    /// </para>
    /// <para>
    /// <b>Observável, e não auto-propriedade.</b> É estado de tela lido pelo
    /// pedido no clique; uma auto-propriedade sem notificação deixaria o
    /// checkbox e o campo de estado divergirem em silêncio (armadilha nº 4 da
    /// S14c).
    /// </para>
    /// </remarks>
    public bool PreserveImageAspectRatio
    {
        get => _preserveImageAspectRatio;
        set => SetProperty(ref _preserveImageAspectRatio, value);
    }

    /// <summary>
    /// Trocar também nas outras páginas que desenham o mesmo XObject.
    /// </summary>
    /// <remarks>
    /// <b>É a confirmação de uma operação global, e é um controle explícito.</b>
    /// Redefinir o XObject atinge toda página que o desenha — é a semântica do
    /// formato. A recusa do motor já pede a confirmação com o número de
    /// ocorrências; este campo é como o usuário a dá.
    /// </remarks>
    public bool AllowSharedImageReplacement
    {
        get => _allowSharedImageReplacement;
        set => SetProperty(ref _allowSharedImageReplacement, value);
    }

    /// <summary>Troca os bytes da imagem selecionada (botão "Trocar imagem…").</summary>
    /// <remarks>
    /// <b>O <c>CanExecute</c> é a regra do Core, não uma segunda regra.</b>
    /// <see cref="CanReplaceSelectedImage"/> lê <c>ImageObject.CanReplaceInPlace</c>;
    /// o botão desabilitado e a recusa do motor contam a mesma história.
    /// </remarks>
    public IRelayCommand ReplaceSelectedImageCommand { get; }

    /// <summary>Extrai a imagem selecionada (botão "Extrair imagem…").</summary>
    public IRelayCommand ExtractSelectedImageCommand { get; }

    /// <summary>
    /// Abre a edicao no lugar para o <b>objeto de texto ja selecionado</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Existe porque o gesto de edicao era um duplo clique e nada mais.</b>
    /// Medido no laudo real que o usuario trouxe (345 objetos de texto, todos
    /// <c>Nativo</c> — ou seja, editaveis): um clique simples so seleciona e
    /// mostra o inspetor, o duplo clique abre a caixa de edicao, e <b>nenhum
    /// texto na tela dizia isso</b> — nem o tooltip do botao, nem o painel. Quem
    /// clica e comeca a digitar conclui, com razao, que o programa nao edita.
    /// </para>
    /// <para>
    /// <b>Nao cria um segundo caminho de edicao.</b> Chama o mesmo
    /// <see cref="BeginInlineEdit"/> do duplo clique, com as coordenadas do
    /// centro do objeto — o botao e uma porta, nao uma regra nova.
    /// </para>
    /// </remarks>
    public IRelayCommand EditSelectedTextCommand { get; }

    /// <summary>Remove o objeto de texto selecionado (ou apaga seu conteudo).</summary>
    public IRelayCommand DeleteSelectedTextCommand { get; }

    public IRelayCommand MergeSelectedWithNextLineCommand { get; }

    public IRelayCommand SplitSelectedBlockLinesCommand { get; }

    public bool CanMergeSelectedWithNextLine
    {
        get
        {
            if (SelectedObject is not { } texto || IsInsertingText || _objectProvider?.GetPageModel(texto.PageIndex) is not { } page)
            {
                return false;
            }

            return ParagraphClusterer.FindNextMergeableLine(page, texto) is not null;
        }
    }

    public bool CanSplitSelectedBlockLines =>
        SelectedObject is { IsInserted: true, IsDeleted: false } texto
        && !IsInsertingText
        && (texto.CurrentText ?? string.Empty).Contains('\n', StringComparison.Ordinal);

    public ICommand? MergeSelectedWithNextLine()
    {
        if (SelectedObject is not { } primary
            || _objectProvider?.GetPageModel(primary.PageIndex) is not { } page
            || ParagraphClusterer.FindNextMergeableLine(page, primary) is not { } nextLine)
        {
            return null;
        }

        CancelInlineEdit();
        var cmd = new MergeWithNextLineCommand(page, primary, nextLine);
        Stack?.Push(cmd);
        EditMessage = $"Linha '{primary.Id}' unida com '{nextLine.Id}' — use Salvar (Ctrl+S) para gravar.";
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        RefreshOverlays();
        return cmd;
    }

    public ICommand? SplitSelectedBlockLines()
    {
        if (SelectedObject is not { IsInserted: true } multilineBlock
            || _objectProvider?.GetPageModel(multilineBlock.PageIndex) is not { } page)
        {
            return null;
        }

        var raw = (multilineBlock.CurrentText ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (raw.Length < 2)
        {
            return null;
        }

        CancelInlineEdit();
        var cmd = new SplitInsertedBlockCommand(page, multilineBlock);
        Stack?.Push(cmd);
        if (cmd.CreatedBlocks.Count > 0)
        {
            SetSelection(cmd.CreatedBlocks[0], null);
        }

        EditMessage = $"Bloco dividido em {cmd.CreatedBlocks.Count} linhas independentes.";
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        RefreshOverlays();
        return cmd;
    }

    private void RaiseScannedPagePointClicked(int pageIndex, double xPx, double yPx)
    {
        if (pageIndex < 0 || pageIndex >= Pages.Count)
        {
            return;
        }

        var pageVm = Pages[pageIndex];
        var width = pageVm.Width > 0 ? pageVm.Width : Math.Max(1.0, pageIndex < PageSizes.Count ? PageSizes[pageIndex].Width * _zoom : 1.0);
        var height = pageVm.Height > 0 ? pageVm.Height : Math.Max(1.0, pageIndex < PageSizes.Count ? PageSizes[pageIndex].Height * _zoom : 1.0);
        var normX = Math.Clamp(xPx / width, 0.0, 1.0);
        var normY = Math.Clamp(yPx / height, 0.0, 1.0);
        ScannedPagePointClicked?.Invoke(this, (pageIndex, normX, normY));
    }

    /// <summary>Ha texto selecionado que a edicao nativa aceita abrir.</summary>
    private bool CanEditSelectedText =>
        SelectedObject is { IsNativelyEditable: true } && !IsInsertingText;

    private bool CanDeleteSelectedText =>
        SelectedObject is not null && !IsInsertingText &&
        (SelectedObject.IsInserted || SelectedObject.IsNativelyEditable);

    /// <summary>
    /// Remove o bloco de texto selecionado: blocos recem-inseridos saem da lista
    /// de insercao; blocos existentes do PDF recebem texto vazio no operador.
    /// </summary>
    public ICommand? DeleteSelectedText()
    {
        if (SelectedObject is not { } texto ||
            _objectProvider?.GetPageModel(texto.PageIndex) is not { } page)
        {
            return null;
        }

        CancelInlineEdit();

        if (texto.IsInserted)
        {
            var deleteInserted = new DeleteInsertedTextCommand(page, texto);
            Stack?.Push(deleteInserted);
            ClearObjectSelection();
            EditMessage = $"Bloco {texto.Id} removido. Use Salvar (Ctrl+S) para gravar no arquivo.";
            return deleteInserted;
        }

        var plan = _textEngine.Edit(texto, string.Empty);
        if (!plan.CanApply)
        {
            EditMessage = $"Nao foi possivel remover o texto: {plan.Warning}";
            return null;
        }

        var cmd = new EditTextCommand(texto, string.Empty, committal: true);
        Stack?.Push(cmd);
        EditMessage = $"Texto '{texto.Id}' removido — use Salvar (Ctrl+S) para gravar no arquivo";
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return cmd;
    }

    /// <summary>
    /// Abre a edicao no lugar do objeto selecionado, como o duplo clique faria.
    /// </summary>
    private void EditSelectedText()
    {
        if (SelectedObject is not { } texto ||
            _objectProvider?.GetPageModel(texto.PageIndex) is not { } page)
        {
            return;
        }

        // O centro do quadrilatero, na MESMA geometria que o overlay usa: e o
        // ponto que cai dentro do proprio objeto que o usuario selecionou.
        var geometry = TextObjectHitTester.DisplayGeometry(page, _zoom);
        var cantos = TextObjectHitTester.DeviceCorners(geometry, texto.Quad);
        var x = (cantos.Min(c => c.X) + cantos.Max(c => c.X)) / 2.0;
        var y = (cantos.Min(c => c.Y) + cantos.Max(c => c.Y)) / 2.0;

        BeginInlineEdit(texto.PageIndex, x, y);
    }

    /// <summary>Dá para trocar a imagem selecionada.</summary>
    /// <remarks>
    /// <b>A regra é <see cref="ImageObject.CanReplaceInPlace"/>, e não uma
    /// segunda.</b> O painel usa esta propriedade para habilitar o botão; a
    /// decisão de aceitar ou recusar continua sendo do motor.
    /// </remarks>
    public bool CanReplaceSelectedImage =>
        _selectedImage is { IsDeleted: false, CanReplaceInPlace: true };

    /// <summary>Dá para extrair a imagem selecionada.</summary>
    /// <remarks>
    /// Bloco novo fica de fora: os bytes dele estão na imagem de origem, não no
    /// PDF — o <see cref="ImageExtractor"/> também recusa, com o motivo legível.
    /// </remarks>
    public bool CanExtractSelectedImage =>
        _selectedImage is { IsDeleted: false, IsInserted: false };

    /// <summary>
    /// Começa o arrasto da caixa da imagem a inserir.
    /// </summary>
    /// <returns>Verdadeiro quando o arrasto começou.</returns>
    /// <remarks>
    /// <b>O arrasto fica preso à página em que começou</b>, como o do texto: a
    /// caixa é um retângulo no espaço de <b>uma</b> página, e deixar o gesto
    /// atravessar produziria uma caixa sem dono.
    /// </remarks>
    public bool BeginImageInsertDrag(int pageIndex, double xPx, double yPx)
    {
        if (!CanInsertImage || _objectProvider?.GetPageModel(pageIndex) is null)
        {
            return false;
        }

        _imageInsertDragPage = pageIndex;
        _imageInsertAnchorX = xPx;
        _imageInsertAnchorY = yPx;
        _isImageInsertDragging = true;
        ImageMessage = null;

        InsertBoxOn(pageIndex).Set(xPx, yPx, 0, 0);
        return true;
    }

    /// <summary>Atualiza a borracha enquanto o mouse anda.</summary>
    public void UpdateImageInsertDrag(int pageIndex, double xPx, double yPx)
    {
        if (!_isImageInsertDragging || pageIndex != _imageInsertDragPage)
        {
            return;
        }

        InsertBoxOn(pageIndex).FromCorners(_imageInsertAnchorX, _imageInsertAnchorY, xPx, yPx);
    }

    /// <summary>
    /// Fecha o arrasto, abre o diálogo e empilha <b>um</b> comando.
    /// </summary>
    /// <returns>Verdadeiro quando a imagem entrou.</returns>
    /// <remarks>
    /// <para>
    /// <b>A conversão é a mesma do texto</b> (<c>TextInsertionPlanner.BoxFromDrag</c>):
    /// dois cantos de dispositivo → caixa no espaço do <b>modelo</b>. Escrever
    /// outra aqui criaria duas fórmulas para a mesma coordenada — a armadilha
    /// nº 1 da S09.
    /// </para>
    /// <para>
    /// <b>Um comando por gesto</b>, empilhado aqui e não a cada <c>MouseMove</c>.
    /// </para>
    /// <para>
    /// <b>Cancelar o diálogo não empilha nada e não gera mensagem de erro:</b>
    /// desistir não é falhar.
    /// </para>
    /// </remarks>
    public bool EndImageInsertDrag(int pageIndex, double xPx, double yPx)
    {
        if (!_isImageInsertDragging)
        {
            return false;
        }

        _isImageInsertDragging = false;
        var dragPage = _imageInsertDragPage;
        _imageInsertDragPage = -1;

        if (pageIndex != dragPage || _objectProvider?.GetPageModel(dragPage) is not { } page)
        {
            ClearInsertBox(dragPage);
            return false;
        }

        // O último pixel pode não ter disparado MouseMove: repetir aqui garante
        // que a caixa é a do ponto em que o botão subiu.
        InsertBoxOn(dragPage).FromCorners(_imageInsertAnchorX, _imageInsertAnchorY, xPx, yPx);

        var geometry = TextObjectHitTester.DisplayGeometry(page, _zoom);
        var box = TextInsertionPlanner.BoxFromDrag(
            geometry, _imageInsertAnchorX, _imageInsertAnchorY, xPx, yPx);

        ClearInsertBox(dragPage);

        if (box.IsEmpty)
        {
            ImageMessage = "Arraste uma caixa com area para inserir a imagem.";
            return false;
        }

        return InsertImageFromDialog(page, box);
    }

    /// <summary>Cancela o arrasto em andamento (<c>Esc</c>, ou botão fora da página).</summary>
    public void CancelImageInsertDrag()
    {
        var page = _imageInsertDragPage;
        _isImageInsertDragging = false;
        _imageInsertDragPage = -1;

        if (page >= 0)
        {
            ClearInsertBox(page);
        }
    }

    /// <summary>
    /// Abre o diálogo e insere a imagem escolhida na caixa desenhada.
    /// </summary>
    /// <remarks>
    /// <b>O diálogo vem depois do gesto, e a validação depois do diálogo.</b> Não
    /// há como saber se o arquivo serve antes de o usuário escolhê-lo — então a
    /// recusa (arquivo ausente, PNG com alfa, JPEG CMYK, caixa sem área) aparece
    /// com o motivo do motor, e o bloco <b>não chega a existir</b>.
    /// </remarks>
    private bool InsertImageFromDialog(PageModel page, ModelBounds box)
    {
        if (ImageDialogs is null)
        {
            ImageMessage = "Os dialogos de arquivo nao foram ligados: nao ha como escolher a imagem.";
            return false;
        }

        var caminho = ImageDialogs.OpenImage();
        if (string.IsNullOrEmpty(caminho))
        {
            return false;
        }

        InsertImageCommand comando;
        try
        {
            comando = ImageInsertionPlanner.BuildCommand(page, box, caminho);
        }
        catch (InvalidOperationException ex)
        {
            ImageMessage = $"Nao foi possivel inserir: {ex.Message}";
            return false;
        }

        Stack?.Push(comando);

        // Seleciona o bloco novo: é o que faz a seção de imagem do inspetor
        // descrevê-lo e o overlay desenhá-lo com as alças (S14d — antes desta
        // sessão o bloco inserido não era desenhado nem selecionável).
        SetSelection(null, comando.Block);

        ImageMessage = comando.Warning is { Length: > 0 } aviso
            ? $"{comando.Block.Id} inserida — {aviso} Use Salvar (Ctrl+S) para gravar no arquivo."
            : $"{comando.Block.Id} inserida — use Salvar (Ctrl+S) para gravar no arquivo.";

        return true;
    }

    /// <summary>
    /// Troca os bytes da imagem selecionada, mantendo posição e tamanho.
    /// </summary>
    /// <returns>Verdadeiro quando a troca ficou pendente.</returns>
    /// <remarks>
    /// <para>
    /// <b>A contagem de referências vem do Core</b>
    /// (<see cref="EditPlanBuilder.SharedReferenceCount"/>). Passar <c>1</c>
    /// "para simplificar" faria o motor aceitar trocar um XObject compartilhado
    /// e a gravação — que conta de verdade — descartar o plano no Save: o
    /// usuário veria "Salvo" e o logo continuaria o antigo.
    /// </para>
    /// <para>
    /// <b>A troca não toca no content stream:</b> o <c>Do</c>, o <c>cm</c> e o
    /// <c>q</c> ficam onde estão, então posição e tamanho se preservam sozinhos.
    /// </para>
    /// </remarks>
    public bool ReplaceSelectedImage()
    {
        if (_selectedImage is not { } imagem || imagem.IsDeleted)
        {
            return false;
        }

        // Inalcançável pelo botão (que só habilita com `CanReplaceInPlace`), mas
        // o método é público: recusa sem inventar motivo — quem explica o estado
        // da imagem é `ImageStateText`, alimentado pelo Core.
        if (!imagem.CanReplaceInPlace)
        {
            return false;
        }

        if (ImageDialogs is null)
        {
            ImageMessage = "Os dialogos de arquivo nao foram ligados: nao ha como escolher a imagem.";
            return false;
        }

        var caminho = ImageDialogs.OpenImage();
        if (string.IsNullOrEmpty(caminho))
        {
            return false;
        }

        ReplaceImageCommand comando;
        try
        {
            var pedido = new ImageReplacement(
                caminho, PreserveImageAspectRatio, AllowSharedImageReplacement);

            comando = new ReplaceImageCommand(
                imagem, pedido, EditPlanBuilder.SharedReferenceCount(EnumeratePageModels(), imagem));
        }
        catch (InvalidOperationException ex)
        {
            ImageMessage = ex.Message;
            return false;
        }

        Stack?.Push(comando);
        NotifyImageDescription();

        ImageMessage = comando.Warning is { Length: > 0 } aviso
            ? $"Troca de {imagem.Id} pendente ({comando.FilterName}) — {aviso} " +
                "Use Salvar (Ctrl+S) para gravar no arquivo."
            : $"Troca de {imagem.Id} pendente ({comando.FilterName}) — " +
                "use Salvar (Ctrl+S) para gravar no arquivo.";

        return true;
    }

    /// <summary>
    /// Extrai a imagem selecionada na resolução nativa.
    /// </summary>
    /// <returns>Verdadeiro quando o arquivo foi gravado.</returns>
    /// <remarks>
    /// <para>
    /// <b>O plano vem antes do diálogo</b> porque é ele que sabe o formato real
    /// dos bytes — e o nome sugerido tem de ter a extensão certa, já que a
    /// extração <b>não converte</b>: um JPEG sai JPEG, o resto sai PNG.
    /// </para>
    /// <para>
    /// <b>Recusa do motor aparece antes de o usuário escolher o destino.</b> Não
    /// faz sentido pedir um caminho para uma extração que já se sabe impossível
    /// (JPEG 2000, bloco novo, imagem que não está mais na página).
    /// </para>
    /// <para>
    /// <b>Lê o arquivo em disco, não o modelo.</b> É a definição de extrair: os
    /// bytes que estão no PDF. Uma troca ainda não salva não aparece no arquivo
    /// extraído — o inspetor diz "troca pendente" e o Save é que a grava.
    /// </para>
    /// </remarks>
    public bool ExtractSelectedImage()
    {
        if (_selectedImage is not { } imagem || imagem.IsDeleted || imagem.IsInserted)
        {
            return false;
        }

        if (ImageDialogs is null)
        {
            ImageMessage = "Os dialogos de arquivo nao foram ligados: nao ha como escolher o destino.";
            return false;
        }

        var plano = ImageExtractor.Plan(SourcePath, imagem);
        if (!plano.CanApply)
        {
            ImageMessage = plano.Warning;
            return false;
        }

        var destino = ImageDialogs.SaveImageAs(plano.SuggestedFileName);
        if (string.IsNullOrEmpty(destino))
        {
            return false;
        }

        try
        {
            var gravado = ImageExtractor.Write(plano, destino);

            ImageMessage = string.Create(
                CultureInfo.InvariantCulture,
                $"Imagem extraida: {Path.GetFileName(gravado)} " +
                $"({plano.WidthSamples} x {plano.HeightSamples} px, {plano.Format}).");

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Disco cheio, pasta sem permissao, arquivo aberto noutro programa:
            // engolir deixaria o usuario achando que extraiu.
            ImageMessage = $"Nao foi possivel gravar a imagem: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Apaga a imagem selecionada, empilhando <see cref="DeleteImageCommand"/>.
    /// </summary>
    /// <returns>O comando empilhado, ou <c>null</c> quando nao havia imagem.</returns>
    /// <remarks>
    /// <para>
    /// <b>A imagem apagada sai do overlay na mesma hora</b> — o hit-test e o
    /// desenho pulam <c>IsDeleted</c>. Sem isso o usuario apagaria, salvaria, e o
    /// retangulo continuaria na tela sobre um vazio, com o inspetor descrevendo
    /// uma imagem que nao esta mais no arquivo.
    /// </para>
    /// <para>
    /// <b>A selecao FICA, e nao e limpa.</b> Limpar esconderia a secao de imagem
    /// do inspetor — e com ela a confirmacao "Imagem p0/i0 apagada. Use Salvar
    /// para gravar no arquivo." e o campo de estado ("apagada"). O usuario
    /// apertaria Delete e nao veria nada acontecer alem do retangulo sumir, sem
    /// saber que a exclusao ainda nao esta no arquivo. Medido na captura:
    /// limpando a selecao, a mensagem nao aparece em lugar nenhum.
    /// </para>
    /// </remarks>
    public ICommand? DeleteSelectedImage()
    {
        if (_selectedImage is null || _selectedImage.IsDeleted)
        {
            return null;
        }

        var page = _objectProvider?.GetPageModel(_selectedImage.PageIndex);
        if (page is null)
        {
            return null;
        }

        ICommand comando;
        try
        {
            comando = new DeleteImageCommand(page, _selectedImage);
        }
        catch (InvalidOperationException ex)
        {
            ImageMessage = ex.Message;
            return null;
        }

        Stack?.Push(comando);
        ImageMessage = comando is DeleteImageCommand apagar
            ? $"Imagem {apagar.Image.Id} apagada. Use Salvar para gravar no arquivo."
            : "Imagem apagada.";

        // A selecao NAO e limpa: e ela que mantem a secao de imagem (e a
        // mensagem acima) visivel. Ver o comentario do metodo.
        NotifyImageDescription();
        OnPropertyChanged(nameof(CanDragSelectedImage));
        OnPropertyChanged(nameof(ShowsImageTransformWarning));
        MarkVisiblePagesDirty();
        RefreshOverlays();
        return comando;
    }

    /// <summary>
    /// Distancia, em pixels de dispositivo, dentro da qual um clique pega a alca
    /// de redimensionamento.
    /// </summary>
    /// <remarks>
    /// <b>Em pixels e nao em pontos.</b> A alca tem 8 px de lado na tela em
    /// qualquer zoom; a tolerancia de acerto tem de acompanhar a alca, e nao a
    /// pagina. Quem converte para pontos e o <c>BeginImageDrag</c>, dividindo
    /// pelo zoom.
    /// </remarks>
    public const double HandleHitPx = 8.0;

    // ------------------------------------------- S11: edicao no lugar ----

    /// <summary>
    /// Motor que calcula o plano de edicao. Substituivel nos testes.
    /// </summary>
    public ITextEngine TextEngine
    {
        get => _textEngine;
        set => _textEngine = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Pilha de undo/redo da sessao (S10). A S11 empilha
    /// <c>EditTextCommand</c> aqui; <c>null</c> enquanto nao ha documento.
    /// </summary>
    private CommandStack? _stack;

    public CommandStack? Stack
    {
        get => _stack;
        set
        {
            if (ReferenceEquals(_stack, value))
            {
                return;
            }

            if (_stack is not null)
            {
                _stack.Changed -= OnStackChanged;
            }

            _stack = value;
            if (_stack is not null)
            {
                _stack.Changed += OnStackChanged;
            }
        }
    }

    private void OnStackChanged(object? sender, EventArgs e)
    {
        MergeSelectedWithNextLineCommand.NotifyCanExecuteChanged();
        SplitSelectedBlockLinesCommand.NotifyCanExecuteChanged();
        RefreshOverlays();
    }

    /// <summary>Verdadeiro enquanto ha uma caixa de edicao aberta.</summary>
    public bool IsEditingObject => _activeEdit is not null;

    /// <summary>
    /// Painel de estilo do bloco selecionado (S11c).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A decisao nao mora aqui.</b> Quem decide se a troca e aplicavel, qual o
    /// nivel e qual o motivo da recusa e <see cref="TextStylePlanner"/>, no Core
    /// (com teste de unidade). Este ViewModel so entrega o motor, as caixas dos
    /// vizinhos e a funcao que empilha o comando.
    /// </para>
    /// <para>
    /// <b>As caixas dos vizinhos vem do <c>EditPlanBuilder</c></b> — a
    /// <b>mesma</b> lista que o Salvar usa. Montar outra aqui faria a previa
    /// prometer o que o save nao cumpre.
    /// </para>
    /// </remarks>
    public TextStylePanelViewModel TextStyle { get; }

    /// <summary>
    /// Ultima mensagem de edicao: motivo da recusa ou confirmacao do commit.
    /// </summary>
    public string? EditMessage
    {
        get => _editMessage;
        private set
        {
            _editMessage = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Abre a caixa de edicao sobre o objeto sob o ponto (duplo clique).
    /// </summary>
    /// <returns>O objeto aberto para edicao, ou <c>null</c> se nao havia um.</returns>
    /// <remarks>
    /// <para>
    /// Objeto nao editavel nativamente (Type3, CID sem <c>/ToUnicode</c>) nao
    /// abre a caixa: devolve <c>null</c> e publica o motivo em
    /// <see cref="EditMessage"/>. Abrir mesmo assim deixaria o usuario digitar
    /// algo que nenhuma sessao consegue gravar — pior que recusar.
    /// </para>
    /// </remarks>
    public TextObject? BeginInlineEdit(int pageIndex, double xPx, double yPx)
    {
        var text = HitTestObject(pageIndex, xPx, yPx);
        if (text is null)
        {
            CancelInlineEdit();
            RaiseScannedPagePointClicked(pageIndex, xPx, yPx);
            return null;
        }

        SetSelectedObject(text);

        var page = _objectProvider?.GetPageModel(pageIndex);
        if (page is null)
        {
            return null;
        }

        // Mesma geometria do overlay: se a caixa sair de outra formula, ela
        // nao cai sobre o poligono que o usuario clicou.
        var geometry = TextObjectHitTester.DisplayGeometry(page, _zoom);
        var corners = TextObjectHitTester.DeviceCorners(geometry, text.Quad);

        // A conta da caixa fica no Core (InlineEditLayout) para poder ser
        // testada sem subir uma janela WPF. Aqui so se traduz para o objeto
        // que o XAML consome.
        var box = InlineEditLayout.Build(text, corners, geometry.Scale, _textEngine);

        // Quem decide se o objeto abre para edicao e o MOTOR, nao a UI: a
        // armadilha nº 8 da S09 e justamente uma segunda regra de
        // editabilidade escrita na interface. O motivo ja vem pronto.
        if (!box.CanApply)
        {
            EditMessage = $"Objeto nao editavel: {box.Warning}";
            return null;
        }

        var fill = box.FillColor;
        var edit = new InlineTextEdit
        {
            ObjectId = box.ObjectId,
            PageIndex = box.PageIndex,
            X = box.X,
            Y = box.Y,
            Width = box.Width,
            Height = box.Height,
            RotationDegrees = box.RotationDegrees,
            FontFamily = box.FontFamily,
            FontSizePx = box.FontSizePx,
            IsBold = box.IsBold,
            IsItalic = box.IsItalic,
            Foreground = System.Windows.Media.Color.FromRgb(fill.R, fill.G, fill.B),
            Level = box.Level,
            Text = box.Text,
            Warning = box.Warning,
        };

        SetActiveEdit(pageIndex, edit);
        EditMessage = box.Warning;
        return text;
    }

    /// <summary>
    /// Aplica o texto digitado: recalcula o plano e, se ele for aplicavel,
    /// empilha o comando de edicao (com undo).
    /// </summary>
    /// <returns>Verdadeiro quando a edicao foi aceita.</returns>
    /// <remarks>
    /// <b>Nao grava no PDF.</b> Isso e a S12. Aqui o que muda e o
    /// <c>CurrentText</c> do modelo e a pilha de undo; o bitmap da pagina
    /// continua o do arquivo, e a barra de status diz isso.
    /// </remarks>
    public bool CommitInlineEdit()
    {
        if (_activeEdit is null || SelectedObject is null)
        {
            return false;
        }

        var novoTexto = _activeEdit.Text;
        if (novoTexto == SelectedObject.CurrentText)
        {
            CancelInlineEdit();
            return true;
        }
        var plan = _textEngine.Edit(SelectedObject, novoTexto);

        if (!plan.CanApply)
        {
            // Mantem a caixa aberta: o usuario encurta o texto e tenta de novo.
            _activeEdit.Warning = plan.Warning;
            EditMessage = $"Nao foi possivel aplicar ({plan.Level}): {plan.Warning}";
            return false;
        }

        Stack?.Push(new EditTextCommand(SelectedObject, novoTexto));

        CancelInlineEdit();
        EditMessage = $"Texto editado: \"{novoTexto}\" — use Salvar (Ctrl+S) para gravar no arquivo";
        return true;
    }

    /// <summary>Fecha a caixa de edicao sem aplicar (<c>Esc</c>).</summary>
    public void CancelInlineEdit()
    {
        var page = _activeEditPage;
        if (_activeEdit is not null) _activeEdit.PropertyChanged -= OnDraftTextChanged;
        _activeEdit = null;
        _activeEditPage = -1;
        if (page >= 0 && page < Pages.Count)
        {
            Pages[page].InlineEdit = null;
        }
        OnPropertyChanged(nameof(IsEditingObject));
        OnPropertyChanged(nameof(HasUnsavedEdits));
    }

    /// <summary>Accept active text and insertion drafts before any save/export.</summary>
    public bool CommitPendingText()
    {
        if (_activeEdit is not null && !CommitInlineEdit()) return false;
        if (_insertEdit is not null) CommitInsertText();
        if (Insertion.HasBox && !string.IsNullOrWhiteSpace(Insertion.Text))
        {
            if (!Insertion.CanApplyNow)
            {
                EditMessage = Insertion.Message ?? "O texto nao cabe na caixa. Ajuste o tamanho ou a fonte.";
                return false;
            }
            Insertion.ApplyCommand.Execute(null);
            if (!string.IsNullOrWhiteSpace(Insertion.Text)) return false;
        }
        return true;
    }

    private void OnDraftTextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InlineTextEdit.Text))
            OnPropertyChanged(nameof(HasUnsavedEdits));
    }

    // ------------------------------------- S11d: inserir texto novo ----

    /// <summary>
    /// Painel do bloco de texto <b>novo</b> (S11d).
    /// </summary>
    /// <remarks>
    /// <b>A decisao nao mora aqui.</b> Quem decide se a caixa serve, qual o id do
    /// bloco, se o texto cabe na caixa e qual o motivo da recusa e
    /// <see cref="TextInsertionPlanner"/>, no Core (com teste de unidade). Este
    /// ViewModel so entrega a pagina, a caixa, o motor e a funcao que empilha.
    /// </remarks>
    public TextInsertionPanelViewModel Insertion { get; }

    /// <summary>
    /// Modo "inserir texto novo": um <b>arrasto</b> define a caixa do bloco.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Terceiro modo, e nao uma variacao do "Editar PDF".</b> No modo edicao
    /// um <b>clique</b> seleciona um objeto que ja existe; aqui um <b>arrasto</b>
    /// cria um que ainda nao existe. Sao gestos diferentes, entao o roteamento
    /// do mouse no controle testa este modo <b>primeiro</b> — senao o clique
    /// selecionaria o texto que estiver embaixo da caixa nova.
    /// </para>
    /// <para>
    /// <b>Armar o modo limpa a selecao de objeto.</b> Sem isso o painel de estilo
    /// continuaria apontando para um alvo enquanto o usuario desenha uma caixa
    /// nova, e os dois "Aplicar" disputariam a mesma atencao.
    /// </para>
    /// </remarks>
    public bool IsInsertMode
    {
        get => _isInsertMode;
        set
        {
            if (!SetProperty(ref _isInsertMode, value))
            {
                return;
            }

            if (value)
            {
                // S14d — armar um modo desarma o outro, e nos DOIS sentidos. Os
                // dois modos usam o botao esquerdo e a mesma borracha; com os
                // dois armados, o arrasto pertenceria ao modo que o roteamento
                // testasse primeiro, e nao ao que o usuario acha que ligou.
                //
                // A simetria e assim: quem arma e que desarma o outro. Desarmar
                // nao pode desarmar o vizinho, senao `IsImageInsertMode = true`
                // (que passa por `IsInsertMode = false`) apagaria o modo que
                // acabou de ser ligado.
                IsImageInsertMode = false;
                ClearObjectSelection();

                // A analise pode nao ter chegado: sem ela o arrasto nao desenha
                // caixa nenhuma, e ate agora isso era silencioso.
                if (!CanInspectObjects)
                {
                    EditMessage =
                        "A analise desta pagina ainda nao chegou — aguarde um instante " +
                        "e arraste a caixa de novo.";
                }

                return;
            }

            CancelInsertDrag();
            CancelInsertText();
            Insertion.Clear();
            _insertPage = -1;
        }
    }

    /// <summary>Ha uma caixa de texto nova sendo digitada na pagina.</summary>
    public bool IsInsertingText => _insertEdit is not null;

    /// <summary>
    /// O botao esquerdo esta pressionado desenhando a caixa de um bloco novo.
    /// </summary>
    /// <remarks>
    /// Publico porque quem recebe os eventos de mouse e o controle do viewer, e
    /// e ele quem decide entre atualizar a borracha e cancelar. A <i>decisao</i>
    /// de o que fazer com o arrasto continua aqui.
    /// </remarks>
    public bool IsInsertDragging => _isInsertDragging;

    /// <summary>O modo de insercao esta armado e ha onde inserir.</summary>
    public bool CanInsertText => _isInsertMode && CanInspectObjects;

    /// <summary>
    /// Comeca o arrasto da caixa do bloco novo.
    /// </summary>
    /// <returns>Verdadeiro quando o arrasto comecou.</returns>
    /// <remarks>
    /// <b>O arrasto fica preso a pagina em que comecou.</b> A caixa e um
    /// retangulo no espaco de <b>uma</b> pagina; deixar o gesto atravessar
    /// produziria uma caixa sem dono. Se o botao subir fora, o arrasto e
    /// cancelado em vez de virar um bloco no lugar errado.
    /// </remarks>
    public bool BeginInsertDrag(int pageIndex, double xPx, double yPx)
    {
        if (!CanInsertText || _objectProvider?.GetPageModel(pageIndex) is null)
        {
            // O arrasto nao comecou: dizer por que, em vez de deixar o usuario
            // repetir o gesto achando que errou o movimento.
            EditMessage = CanInsertText
                ? "A analise desta pagina ainda nao chegou — aguarde um instante e arraste de novo."
                : "Ligue \"Inserir texto\" na barra de ferramentas antes de arrastar a caixa.";

            return false;
        }

        // Digitar e arrastar sao duas intencoes: comecar uma caixa nova descarta
        // o que estava sendo digitado na anterior. O painel tambem limpa o texto
        // ao receber a caixa nova, entao nao ha dois lugares discordando.
        CancelInsertText();

        _insertDragPage = pageIndex;
        _insertAnchorX = xPx;
        _insertAnchorY = yPx;
        _isInsertDragging = true;

        InsertBoxOn(pageIndex).Set(xPx, yPx, 0, 0);
        return true;
    }

    /// <summary>Atualiza a borracha enquanto o mouse anda.</summary>
    public void UpdateInsertDrag(int pageIndex, double xPx, double yPx)
    {
        if (!_isInsertDragging || pageIndex != _insertDragPage)
        {
            return;
        }

        InsertBoxOn(pageIndex).FromCorners(_insertAnchorX, _insertAnchorY, xPx, yPx);
    }

    /// <summary>
    /// Fecha o arrasto: converte os dois cantos na caixa da pagina e abre a
    /// digitacao.
    /// </summary>
    /// <returns>Verdadeiro quando a caixa foi aceita e a digitacao comecou.</returns>
    public bool EndInsertDrag(int pageIndex, double xPx, double yPx)
    {
        if (!_isInsertDragging)
        {
            return false;
        }

        _isInsertDragging = false;
        var dragPage = _insertDragPage;
        _insertDragPage = -1;

        if (pageIndex != dragPage || _objectProvider?.GetPageModel(dragPage) is not { } page)
        {
            ClearInsertBox(dragPage);
            return false;
        }

        // A borracha ja foi atualizada no ultimo movimento, mas repetir aqui
        // garante que o retangulo final e o do ponto em que o botao subiu — o
        // ultimo pixel pode nao ter disparado MouseMove.
        // A click in empty space creates a usable box; dragging still sizes it explicitly.
        if (Math.Abs(xPx - _insertAnchorX) < 3 && Math.Abs(yPx - _insertAnchorY) < 3)
        {
            xPx = Math.Min(Pages[dragPage].Width, _insertAnchorX + 220 * _zoom);
            yPx = Math.Min(Pages[dragPage].Height, _insertAnchorY + 32 * _zoom);
        }
        InsertBoxOn(dragPage).FromCorners(_insertAnchorX, _insertAnchorY, xPx, yPx);

        // <b>A unica conversao do gesto.</b> A geometria e a do MODELO — a mesma
        // que desenha o texto da pagina. A do /MediaBox com a rotacao declarada
        // poria a caixa num espaco diferente, e o defeito so apareceria em
        // arquivo girado.
        var geometry = TextObjectHitTester.DisplayGeometry(page, _zoom);
        var box = TextInsertionPlanner.BoxFromDrag(
            geometry, _insertAnchorX, _insertAnchorY, xPx, yPx);

        _insertPage = dragPage;
        _insertBox = box;
        Insertion.Load(page, box, _textEngine, ApplyInsertion);

        // Caixa recusada (um clique sem arrasto): o painel ja mostra o motivo, e
        // a digitacao NAO abre. Abrir mesmo assim faria o usuario digitar um
        // texto para so entao receber uma recusa que ja valia antes de digitar.
        if (Insertion.IsRefused)
        {
            EditMessage = Insertion.Message;
            return false;
        }

        EditMessage = string.Create(
            CultureInfo.InvariantCulture,
            $"Caixa de {box.Width:0.#} x {box.Height:0.#} pt — digite o texto e confirme com Enter");

        return BeginInsertText(dragPage, page);
    }

    /// <summary>Cancela o arrasto em andamento (<c>Esc</c>, ou botao fora da pagina).</summary>
    public void CancelInsertDrag()
    {
        var page = _insertDragPage;
        _isInsertDragging = false;
        _insertDragPage = -1;

        if (page >= 0)
        {
            ClearInsertBox(page);
        }
    }

    /// <summary>
    /// <c>Enter</c> na caixa de digitacao: o texto passa a viver no painel.
    /// </summary>
    /// <returns>Verdadeiro quando havia o que confirmar.</returns>
    /// <remarks>
    /// <b>Nao empilha comando.</b> <c>InsertTextCommand.TryCoalesce</c> devolve
    /// <c>false</c>, entao empilhar a cada tecla encheria a pilha de undo com uma
    /// entrada por caractere. Quem empilha e o "Aplicar", <b>uma vez so</b>.
    /// Daqui em diante o texto vive no painel, que e onde o usuario ajusta corpo,
    /// cor e alinhamento com o texto ja escrito.
    /// </remarks>
    public bool CommitInsertText()
    {
        if (_insertEdit is null)
        {
            return false;
        }

        var texto = _insertEdit.Text;
        CancelInsertText();

        Insertion.Text = texto;

        EditMessage = Insertion.IsRefused
            ? Insertion.Message
            : "Texto pronto — ajuste o estilo e clique em \"Aplicar bloco\"";

        return true;
    }

    /// <summary>Fecha a caixa de digitacao sem levar o texto para o painel.</summary>
    /// <remarks>
    /// <b>Limpa o estado ANTES de mexer na pagina.</b> Tirar o <c>InlineEdit</c>
    /// da pagina colapsa o <c>TextBox</c>, que perde o foco e dispara
    /// <c>LostFocus</c> de volta para ca. Com o campo ja nulo a reentrada sai na
    /// primeira linha; invertendo a ordem ela passaria pela confirmacao duas
    /// vezes.
    /// </remarks>
    public void CancelInsertText()
    {
        var page = _insertEditPage;
        if (_insertEdit is not null) _insertEdit.PropertyChanged -= OnDraftTextChanged;
        _insertEdit = null;
        _insertEditPage = -1;

        if (page >= 0 && page < Pages.Count)
        {
            Pages[page].InlineEdit = null;
        }

        OnPropertyChanged(nameof(IsInsertingText));
        OnPropertyChanged(nameof(HasUnsavedEdits));
    }

    /// <summary>
    /// Abre a caixa de digitacao sobre a caixa arrastada.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Reusa o <see cref="InlineTextEdit"/> da S11.</b> O mesmo template, o
    /// mesmo tratamento de <c>Enter</c>/<c>Esc</c> e o mesmo commit ao perder o
    /// foco. Um controle proprio para o bloco novo duplicaria o ciclo de vida da
    /// edicao no lugar, que a S11 ja pagou para acertar.
    /// </para>
    /// <para>
    /// <b>Onde as medidas saem.</b> A posicao e o tamanho vem da <b>borracha</b>
    /// que o usuario acabou de arrastar, no mesmo espaco em que o mouse foi
    /// medido — nenhuma conversao nova. O corpo e em pontos <b>vezes o zoom</b>,
    /// porque a caixa de edicao e um controle em DIPs sobre o bitmap da pagina.
    /// </para>
    /// </remarks>
    private bool BeginInsertText(int pageIndex, PageModel page)
    {
        if (Pages[pageIndex].InsertBox is not { } borracha)
        {
            return false;
        }

        var edit = new InlineTextEdit
        {
            // O id que o bloco VAI receber: so informativo aqui (o Aplicar
            // recalcula), mas e o que aparece no rotulo da caixa e na captura.
            ObjectId = TextInsertionPlanner.NextId(page),
            PageIndex = pageIndex,
            X = borracha.X,
            Y = borracha.Y,
            Width = borracha.Width,
            Height = borracha.Height,
            RotationDegrees = 0,
            FontFamily = Insertion.Family ?? string.Empty,
            FontSizePx = Insertion.SizePt * _zoom,
            // Negrito e italico sao sempre falsos: um bloco novo nasce Regular
            // porque a familia escolhida no painel ja e a variante Regular do
            // catalogo (TextInsertionPlanner.DefaultFamily prefere Regular) e o
            // painel nao oferece as outras variantes — lacuna registrada em
            // PENDENCIAS.md.
            IsBold = false,
            IsItalic = false,
            Foreground = System.Windows.Media.Color.FromRgb(
                Insertion.Red, Insertion.Green, Insertion.Blue),
            Level = TextEditLevel.FontReconstruction,
            Text = string.Empty,
        };

        SetActiveInsertEdit(pageIndex, edit);
        return true;
    }

    private void SetActiveInsertEdit(int pageIndex, InlineTextEdit edit)
    {
        if (_insertEditPage >= 0 && _insertEditPage != pageIndex && _insertEditPage < Pages.Count)
        {
            Pages[_insertEditPage].InlineEdit = null;
        }

        _insertEdit = edit;
        edit.PropertyChanged += OnDraftTextChanged;
        _insertEditPage = pageIndex;
        Pages[pageIndex].InlineEdit = edit;
        OnPropertyChanged(nameof(IsInsertingText));
    }

    /// <summary>
    /// Empilha a criacao do bloco novo pedida pelo painel (S11d).
    /// </summary>
    /// <returns>O id do bloco criado, ou <c>null</c> quando nao foi possivel.</returns>
    /// <remarks>
    /// <para>
    /// <b>O comando valida de novo, e pode recusar.</b>
    /// <see cref="InsertTextCommand"/> consulta o motor no construtor e lanca
    /// quando o plano nao se aplica — entre a previa e o clique o estado pode ter
    /// mudado (o usuario trocou a familia, por exemplo). A excecao e capturada e
    /// o motivo vai para a mensagem: deixar escapar derrubaria a janela, e
    /// engolir deixaria o usuario achando que inseriu.
    /// </para>
    /// <para>
    /// <b>Nada e empilhado quando o motor recusa</b> — o comando nem chega a
    /// existir, entao a pilha de undo nao ganha uma entrada sem efeito.
    /// </para>
    /// </remarks>
    private string? ApplyInsertion(TextInsertionDraft draft)
    {
        if (_insertPage < 0 || _objectProvider?.GetPageModel(_insertPage) is not { } page)
        {
            return null;
        }

        InsertTextCommand comando;
        TextObject bloco;
        try
        {
            bloco = TextInsertionPlanner.BuildBlock(page, _insertBox, draft);
            comando = new InsertTextCommand(page, bloco, _textEngine);
        }
        catch (InvalidOperationException ex)
        {
            EditMessage = $"Nao foi possivel inserir: {ex.Message}";
            return null;
        }

        Stack?.Push(comando);

        EditMessage = comando.Warning is { Length: > 0 } aviso
            ? $"Inserido {bloco.Id} — {aviso} (use Salvar para gravar no arquivo)"
            : $"Inserido {bloco.Id} — use Salvar (Ctrl+S) para gravar no arquivo";

        return bloco.Id;
    }

    private InsertBox InsertBoxOn(int pageIndex)
    {
        var page = Pages[pageIndex];
        page.InsertBox ??= new InsertBox();
        return page.InsertBox;
    }

    private void ClearInsertBox(int pageIndex)
    {
        if (pageIndex >= 0 && pageIndex < Pages.Count)
        {
            Pages[pageIndex].InsertBox = null;
        }
    }

    // ----------------------------------------- S12b: planos para gravar ----

    /// <summary>
    /// Planos de edicao para os objetos modificados que o motor consegue
    /// aplicar (<see cref="TextObject.CurrentText"/> != <see cref="TextObject.OriginalText"/>
    /// e <see cref="TextEditPlan.CanApply"/>). Usado pelo Save/SaveAs (S12b).
    /// </summary>
    /// <remarks>
    /// Caminha por todas as paginas do modelo de analise (nao so as visiveis):
    /// uma edicao fora da faixa realizada tambem precisa ser gravada.
    /// </remarks>
    public IReadOnlyList<TextEditPlan> GetDirtyEditPlans()
    {
        if (_objectProvider is null)
        {
            return Array.Empty<TextEditPlan>();
        }

        var pages = EnumeratePageModels();
        return EditPlanBuilder.CollectDirtyPlans(pages, _textEngine);
    }

    /// <summary>Fase 4/5: devolve as páginas com anotações, marcações ou formulários modificados.</summary>
    public IReadOnlyList<PageModel> GetOverlayPages() =>
        EnumeratePageModels().Where(p => p.Annotations.Count > 0 || p.FormFields.Any(f => f.IsModified)).ToList();

    /// <summary>Fase 5: adiciona um campo de formulário AcroForm empilhado na <see cref="CommandStack"/>.</summary>
    public bool AddFormField(PdfFormField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (_stack is null || _objectProvider?.GetPageModel(field.PageIndex) is not { } page)
        {
            return false;
        }

        _stack.Push(new AddFormFieldCommand(page, field));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return true;
    }

    /// <summary>Fase 5: adiciona campos detectados pelo Prepare Form em 1 passo de Undo.</summary>
    public bool AddFormFieldsBatch(IReadOnlyList<(PageModel Page, PdfFormField Field)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (_stack is null || entries.Count == 0)
        {
            return false;
        }

        _stack.Push(new AddFormFieldsBatchCommand(entries));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return true;
    }

    /// <summary>Fase 5: preenche ou marca um campo de formulário existente com Undo/Redo.</summary>
    public bool UpdateFormField(PdfFormField field, string newValue, bool newChecked)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (_stack is null)
        {
            return false;
        }

        _stack.Push(new UpdateFormFieldCommand(field, newValue, newChecked));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return true;
    }

    /// <summary>Fase 5: achata campos selecionados no conteúdo estático da página com Undo/Redo.</summary>
    public bool FlattenFormFields(IReadOnlyList<PdfFormField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (_stack is null || fields.Count == 0)
        {
            return false;
        }

        _stack.Push(new FlattenFormFieldsCommand(fields));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return true;
    }

    /// <summary>Fase 6: aplica Redação Real (sanitiza texto subjacente + tarja preta opaca) com Undo/Redo.</summary>
    public bool ApplyTrueRedaction(IReadOnlyList<RedactionMatch> matches)
    {
        ArgumentNullException.ThrowIfNull(matches);
        if (_stack is null || matches.Count == 0)
        {
            return false;
        }

        _stack.Push(new ApplyRedactionCommand(matches));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return true;
    }

    /// <summary>Fase 4: obtém o <see cref="PageModel"/> da página informada (0-based).</summary>
    public PageModel? GetPageModel(int pageIndex) => _objectProvider?.GetPageModel(pageIndex);

    /// <summary>Fase 4: adiciona uma anotação/carimbo empilhada na <see cref="CommandStack"/>.</summary>
    public bool AddAnnotationItem(PdfAnnotationItem item, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_stack is null || _objectProvider?.GetPageModel(item.PageIndex) is not { } page)
        {
            return false;
        }

        _stack.Push(new AddAnnotationCommand(page, item, description));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return true;
    }

    /// <summary>Fase 4: remove uma anotação existente via comando desfazível.</summary>
    public bool RemoveAnnotationItem(PdfAnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_stack is null || _objectProvider?.GetPageModel(item.PageIndex) is not { } page)
        {
            return false;
        }

        if (!page.Annotations.Contains(item))
        {
            return false;
        }

        _stack.Push(new RemoveAnnotationCommand(page, item));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return true;
    }

    /// <summary>Fase 4: aplica um lote de marcações em múltiplas páginas num único Undo.</summary>
    public bool AddAnnotationBatch(IReadOnlyList<(PageModel Page, PdfAnnotationItem Item)> items, string description)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (_stack is null || items.Count == 0)
        {
            return false;
        }

        _stack.Push(new AddAnnotationBatchCommand(items, description));
        OnPropertyChanged(nameof(HasUnsavedEdits));
        return true;
    }

    /// <summary>
    /// Verdadeiro quando ha edicao ainda nao gravada. Habilita o Save/SaveAs.
    /// </summary>
    public bool HasUnsavedEdits
    {
        get
        {
            if (_activeEdit is not null && _activeEdit.Text != SelectedObject?.CurrentText) return true;
            if (!string.IsNullOrWhiteSpace(_insertEdit?.Text)) return true;
            if (Insertion.HasBox && !string.IsNullOrWhiteSpace(Insertion.Text)) return true;
            if (_camadasOcrPendentes.Count > 0) return true;
            if (_objectProvider is null)
            {
                return false;
            }

            // S20b: camadas OCR pendentes tambem sao edicao nao salva — sem
            // isso o Salvar ficava desabilitado apos o OCR (medido na evidencia).
            return EditPlanBuilder.HasUnsavedEdits(EnumeratePageModels())
                || _camadasOcrPendentes.Count > 0;
        }
    }

    // ------------------------------------------- S20b: camada OCR pendente ----

    /// <summary>Camadas pesquisaveis do OCR ainda nao gravadas, por pagina.</summary>
    private readonly List<SearchablePageText> _camadasOcrPendentes = [];

    /// <summary>
    /// Armazem da camada pesquisavel produzida pelo OCR da pagina (S20b).
    /// </summary>
    /// <remarks>
    /// <b>Por que o estado mora no viewer e nao no MainViewModel.</b> O mesmo
    /// padrao dos planos de texto: o viewer conhece a pagina corrente e o
    /// ciclo de vida do documento; o MainViewModel so consulta na hora de
    /// salvar. A lista nasce vazia a cada documento aberto e e consumida
    /// pelo <c>WriteAndReloadAsync</c> — salvar cristaliza, como na S12b.
    /// </remarks>
    public bool HasPendingScannedLayers => _camadasOcrPendentes.Count > 0;

    /// <summary>Copia das camadas pendentes, para o Save levar ao gravador.</summary>
    public IReadOnlyList<SearchablePageText> GetPendingScannedLayers() =>
        _camadasOcrPendentes.ToArray();

    /// <summary>
    /// Guarda (ou substitui) a camada pesquisavel de uma pagina. Rodar o OCR
    /// de novo sobre a mesma pagina substitui — nao acumula duas camadas.
    /// </summary>
    public void SetPendingScannedLayer(SearchablePageText camada)
    {
        ArgumentNullException.ThrowIfNull(camada);

        var indice = _camadasOcrPendentes.FindIndex(c => c.PageIndex == camada.PageIndex);
        if (indice >= 0)
        {
            _camadasOcrPendentes[indice] = camada;
        }
        else
        {
            _camadasOcrPendentes.Add(camada);
        }

        OnPropertyChanged(nameof(HasPendingScannedLayers));
        OnPropertyChanged(nameof(HasUnsavedEdits));
    }

    private List<PageModel> EnumeratePageModels()
    {
        var pages = new List<PageModel>(PageCount);
        if (_objectProvider is not null)
        {
            for (var i = 0; i < PageCount; i++)
            {
                var model = _objectProvider.GetPageModel(i);
                if (model is not null)
                {
                    pages.Add(model);
                }
            }
        }

        return pages;
    }

    private void SetActiveEdit(int pageIndex, InlineTextEdit edit)
    {
        if (_activeEditPage >= 0 && _activeEditPage != pageIndex && _activeEditPage < Pages.Count)
        {
            Pages[_activeEditPage].InlineEdit = null;
        }

        _activeEdit = edit;
        edit.PropertyChanged += OnDraftTextChanged;
        _activeEditPage = pageIndex;
        Pages[pageIndex].InlineEdit = edit;
        OnPropertyChanged(nameof(IsEditingObject));
    }


    /// <summary>Destaca o objeto sob o ponto; <c>null</c> limpa o destaque.</summary>
    public void SetHover(int pageIndex, double xPx, double yPx) =>
        SetHoveredObject(HitTestObject(pageIndex, xPx, yPx));

    public void ClearHover() => SetHoveredObject(null);

    /// <summary>
    /// Vai para o proximo objeto na ordem de leitura (<c>Tab</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 4.</b> A ordem e a de <b>leitura</b>, nao a do content
    /// stream: <c>TextObjectHitTester.ReadingOrder</c> ordena de cima para baixo
    /// e da esquerda para a direita. Ao chegar no fim da pagina, passa para a
    /// primeira da proxima — sem pular paginas em branco.
    /// </para>
    /// <para>
    /// Quem chama isto e o <c>PreviewKeyDown</c> do controle: o <c>Tab</c> so
    /// chega aqui quando o foco <b>nao</b> esta num campo do painel de
    /// propriedades (armadilha nº 4). Ver <c>PdfViewerControl</c>.
    /// </para>
    /// </remarks>
    public void SelectAdjacentObject(int step)
    {
        if (_objectProvider is null || step == 0)
        {
            return;
        }

        var ordered = ReadingOrderOfPage(SelectedObject?.PageIndex ?? FirstPageWithObjects());
        if (ordered.Count == 0)
        {
            return;
        }

        var current = -1;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (string.Equals(ordered[i].Id, _selectedObjectId, StringComparison.Ordinal))
            {
                current = i;
                break;
            }
        }

        var next = current < 0
            ? (step > 0 ? 0 : ordered.Count - 1)
            : (current + step + ordered.Count) % ordered.Count;

        // Ao dar a volta, salta para a pagina seguinte/anterior em vez de
        // repetir a mesma lista.
        if (current >= 0 && next == (step > 0 ? 0 : ordered.Count - 1))
        {
            var pageStep = MoveToAdjacentPageWithObjects(step);
            if (pageStep is { Count: > 0 } neighbour)
            {
                SetSelectedObject(neighbour[step > 0 ? 0 : neighbour.Count - 1]);
                return;
            }
        }

        SetSelectedObject(ordered[next]);
    }

    private int FirstPageWithObjects()
    {
        for (var i = 0; i < PageCount; i++)
        {
            if (_objectProvider?.GetPageModel(i) is { TextObjects.Count: > 0 })
            {
                return i;
            }
        }

        return 0;
    }

    private IReadOnlyList<TextObject> ReadingOrderOfPage(int pageIndex) =>
        _objectProvider?.GetPageModel(pageIndex) is { } page
            ? TextObjectHitTester.ReadingOrder(page)
            : [];

    private IReadOnlyList<TextObject>? MoveToAdjacentPageWithObjects(int step)
    {
        var page = SelectedObject?.PageIndex ?? 0;
        for (var i = page + step; i >= 0 && i < PageCount; i += step)
        {
            var ordered = ReadingOrderOfPage(i);
            if (ordered.Count > 0)
            {
                return ordered;
            }
        }

        return null;
    }

    private void SetSelectedObject(TextObject? text) => SetSelection(text, null);

    /// <summary>
    /// Troca a selecao para um objeto (texto <b>ou</b> imagem) ou para nada.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Os dois lados sao exclusivos.</b> Selecionar imagem limpa o texto e
    /// vice-versa: o inspetor mostra <i>um</i> objeto, e um estado em que os dois
    /// estao selecionados faria o painel de estilo e a secao de imagem aparecerem
    /// juntos descrevendo coisas diferentes.
    /// </para>
    /// <para>
    /// <b>A pagina anterior entra na lista de sujas.</b> Sem isso o quadrilatero
    /// selecionado continuaria aceso na pagina de onde a selecao saiu — a
    /// armadilha nº 5 da S09 (o container e reciclado, o estado nao).
    /// </para>
    /// </remarks>
    private void SetSelection(TextObject? text, ImageObject? image)
    {
        var previousPage = SelectedObject?.PageIndex ?? _selectedImage?.PageIndex ?? -1;

        var textoMudou = !string.Equals(_selectedObjectId, text?.Id, StringComparison.Ordinal);
        var imagemMudou = !string.Equals(_selectedImageId, image?.Id, StringComparison.Ordinal);

        _selectedObjectId = text?.Id;
        SelectedObject = text;
        _selectedImageId = image?.Id;
        _selectedImage = image;

        OnPropertyChanged(nameof(SelectedObject));
        OnPropertyChanged(nameof(SelectedObjectId));
        OnPropertyChanged(nameof(HasObjectSelection));
        OnPropertyChanged(nameof(HasAnySelection));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(SelectedImage));
        OnPropertyChanged(nameof(SelectedImageId));
        OnPropertyChanged(nameof(HasImageSelection));
        OnPropertyChanged(nameof(CanDragSelectedImage));
        OnPropertyChanged(nameof(ShowsImageTransformWarning));
        NotifyImageDescription();

        // O botao "Editar texto" do inspetor depende de QUEM esta selecionado e
        // de a edicao nativa aceitar abrir. Sem este aviso ele ficaria com o
        // estado da selecao anterior (habilitado sobre um objeto que o motor
        // recusa, ou apagado sobre um que aceita).
        EditSelectedTextCommand.NotifyCanExecuteChanged();
        DeleteSelectedTextCommand.NotifyCanExecuteChanged();
        MergeSelectedWithNextLineCommand.NotifyCanExecuteChanged();
        SplitSelectedBlockLinesCommand.NotifyCanExecuteChanged();

        // A dica do gesto, no momento em que o usuario seleciona. O duplo clique
        // era o UNICO caminho de edicao e nao havia nada na tela que o dissesse
        // (medido no laudo real: o duplo clique abre o editor, o clique simples
        // nao).
        if (text is { IsNativelyEditable: true })
        {
            EditMessage =
                "Texto selecionado - duplo clique nele (ou o botao \"Editar texto\" no painel) para editar.";
        }

        // O painel de estilo e de texto: selecionar imagem tem de esvazia-lo, e
        // nao deixa-lo descrevendo o bloco anterior.
        LoadTextStylePanel(text);

        if (textoMudou || imagemMudou)
        {
            ApplyOverlayState();
        }

        if (previousPage >= 0)
        {
            _pagesNeedingOverlay.Add(previousPage);
        }

        var novaPagina = text?.PageIndex ?? image?.PageIndex ?? -1;
        if (novaPagina >= 0)
        {
            _pagesNeedingOverlay.Add(novaPagina);
            MarkVisiblePagesDirty();
            RefreshOverlays();
        }
        else if (previousPage >= 0)
        {
            RefreshOverlays();
        }
    }

    /// <summary>Notifica as propriedades calculadas do inspetor de imagem.</summary>
    /// <remarks>
    /// <b>S14d — a habilitacao dos dois botoes de arquivo sai daqui tambem.</b>
    /// E o mesmo ponto que a secao de imagem ja usa para o estado: quem muda a
    /// imagem selecionada (selecionar, apagar, desfazer) passa por aqui, entao
    /// um botao habilitado para uma imagem que ja nao esta selecionada nao tem
    /// como acontecer.
    /// </remarks>
    private void NotifyImageDescription()
    {
        OnPropertyChanged(nameof(ImageSamplesText));
        OnPropertyChanged(nameof(ImageDpiText));
        OnPropertyChanged(nameof(ImageColorSpaceText));
        OnPropertyChanged(nameof(ImageFiltersText));
        OnPropertyChanged(nameof(ImageBoundsText));
        OnPropertyChanged(nameof(ImageStateText));
        OnPropertyChanged(nameof(ImageWarning));
        OnPropertyChanged(nameof(HasImageWarning));
        OnPropertyChanged(nameof(CanReplaceSelectedImage));
        OnPropertyChanged(nameof(CanExtractSelectedImage));

        ReplaceSelectedImageCommand.NotifyCanExecuteChanged();
        ExtractSelectedImageCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Entrega ao painel de estilo o objeto selecionado, o motor e as caixas dos
    /// vizinhos (S11c).
    /// </summary>
    /// <remarks>
    /// <b>As caixas vem do <c>EditPlanBuilder</c>, nao de uma lista propria.</b>
    /// E a mesma lista que o Salvar usa para decidir se um corpo novo invade o
    /// vizinho. Uma segunda lista aqui faria a previa prometer o que a gravacao
    /// nao cumpre.
    /// </remarks>
    private void LoadTextStylePanel(TextObject? text)
    {
        if (text is null)
        {
            TextStyle.Clear();
            return;
        }

        var page = _objectProvider?.GetPageModel(text.PageIndex);
        var obstacles = page is null ? null : EditPlanBuilder.Obstacles(page);

        TextStyle.Load(text, _textEngine, obstacles, ApplyTextStyle);
    }

    /// <summary>
    /// Empilha a troca de estilo pedida pelo painel (S11c).
    /// </summary>
    /// <returns>Verdadeiro quando o comando foi criado e empilhado.</returns>
    /// <remarks>
    /// <para>
    /// <b>O comando valida de novo, e pode recusar.</b>
    /// <see cref="ChangeTextStyleCommand"/> consulta o motor no construtor e
    /// lanca quando o plano nao se aplica — entre a previa e o clique o texto
    /// pode ter mudado (uma edicao inline no meio). A excecao e capturada e o
    /// motivo vai para a mensagem: deixar escapar derrubaria a janela, e engolir
    /// deixaria o usuario achando que aplicou.
    /// </para>
    /// <para>
    /// <b>Nada e empilhado quando o motor recusa</b> — o comando nem chega a
    /// existir, entao a pilha de undo nao ganha uma entrada sem efeito.
    /// </para>
    /// </remarks>
    private bool ApplyTextStyle(TextStyleRequest request, TextStylePreview preview)
    {
        if (SelectedObject is null)
        {
            return false;
        }

        ChangeTextStyleCommand comando;
        try
        {
            var page = _objectProvider?.GetPageModel(SelectedObject.PageIndex);
            var obstacles = page is null ? null : EditPlanBuilder.Obstacles(page);
            comando = new ChangeTextStyleCommand(SelectedObject, request, _textEngine, obstacles);
        }
        catch (InvalidOperationException ex)
        {
            EditMessage = $"Nao foi possivel aplicar o estilo: {ex.Message}";
            return false;
        }

        Stack?.Push(comando);

        EditMessage = comando.Warning is { Length: > 0 } aviso
            ? $"{preview.Description} — {aviso} (use Salvar para gravar no arquivo)"
            : $"{preview.Description} — use Salvar (Ctrl+S) para gravar no arquivo";

        return true;
    }

    private void SetHoveredObject(TextObject? text)
    {
        if (string.Equals(_hoveredObjectId, text?.Id, StringComparison.Ordinal))
        {
            return;
        }

        _hoveredObjectId = text?.Id;
        _hoveredTooltip = text is null ? null : DescribeObject(text);
        OnPropertyChanged(nameof(HoverTooltip));

        // Hover so troca pincel: nao reconstroi colecao e, principalmente, nao
        // pede render (armadilha nº 7). Por isso nao ha RefreshOverlays aqui.
        ApplyOverlayState();
    }

    /// <summary>
    /// Reaplica selecao e hover nos poligonos ja materializados.
    /// </summary>
    /// <remarks>
    /// Custo proporcional aos overlays <b>realizados</b> (as paginas visiveis),
    /// nao ao documento. E o que mantem o hover barato durante a rolagem.
    /// </remarks>
    private void ApplyOverlayState()
    {
        foreach (var page in Pages)
        {
            if (page.ObjectOverlays.Count == 0 && page.ImageOverlays.Count == 0)
            {
                continue;
            }

            foreach (var overlay in page.ObjectOverlays)
            {
                overlay.IsSelected = string.Equals(overlay.ObjectId, _selectedObjectId, StringComparison.Ordinal);
                overlay.IsHovered = string.Equals(overlay.ObjectId, _hoveredObjectId, StringComparison.Ordinal);
            }

            // S14c — mesma reaplicacao para as imagens. O hover tambem vale aqui:
            // sem isto a imagem nao reagiria ao ponteiro e o usuario nao saberia
            // que ela e clicavel.
            foreach (var overlay in page.ImageOverlays)
            {
                overlay.IsSelected = string.Equals(overlay.ObjectId, _selectedImageId, StringComparison.Ordinal);
                overlay.IsHovered = string.Equals(overlay.ObjectId, _hoveredObjectId, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Marca para reconstrucao as paginas que o panel realizou (visiveis +
    /// margem de pre-render).
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 6.</b> A fonte da verdade e a mesma que dispara o render
    /// (<see cref="PageLayout.GetVisibleRange"/>), entao "realizada" aqui e
    /// exatamente "realizada" la.
    /// </remarks>
    private void MarkVisiblePagesDirty()
    {
        if (_layout is null)
        {
            return;
        }

        var range = _viewportKnown
            ? _layout.GetVisibleRange(_viewportTop, _viewportHeight, EffectivePreRenderMargin)
            : new PageRange(0, Math.Min(PageCount - 1, 3));

        for (var i = Math.Max(0, range.Start); i <= Math.Min(PageCount - 1, range.End); i++)
        {
            _pagesNeedingOverlay.Add(i);
        }
    }

    // ---------------------------------------------------- S06: destaques ----

    /// <summary>Marca todas as paginas com ocorrencia da busca.</summary>
    private void MarkAllSearchPagesDirty()
    {
        foreach (var hit in _searchHits)
        {
            _pagesNeedingOverlay.Add(hit.PageIndex);
        }
    }

    private void MarkSearchHitDirty(int index)
    {
        if (index >= 0 && index < _searchHits.Count)
        {
            _pagesNeedingOverlay.Add(_searchHits[index].PageIndex);
        }
    }

    private void MarkSelectionPagesDirty()
    {
        if (_selection is null)
        {
            return;
        }

        foreach (var highlight in _selection.Highlights)
        {
            _pagesNeedingOverlay.Add(highlight.Page);
        }
    }

    /// <summary>
    /// Os retangulos dependem do zoom: ao reescalar, todas as paginas que ja
    /// tem algo pintado precisam recalcular.
    /// </summary>
    private void MarkPaintedPagesDirty()
    {
        _pagesNeedingOverlay.UnionWith(_pagesWithOverlays);
        _pagesNeedingOverlay.UnionWith(_pagesWithObjectOverlays);
    }

    /// <summary>
    /// Recalcula os retangulos das paginas marcadas. Chamado a cada zoom,
    /// selecao e busca: os retangulos dependem do zoom, entao nao da para
    /// calcular uma vez so.
    /// </summary>
    private void RefreshOverlays()
    {
        if (_pagesNeedingOverlay.Count == 0)
        {
            return;
        }

        var searchByPage = new Dictionary<int, List<SearchHit>>();
        for (var i = 0; i < _searchHits.Count; i++)
        {
            var hit = _searchHits[i];
            if (!searchByPage.TryGetValue(hit.PageIndex, out var list))
            {
                list = new List<SearchHit>();
                searchByPage[hit.PageIndex] = list;
            }

            list.Add(hit);
        }

        var selectionByPage = new Dictionary<int, List<PdfRect>>();
        if (_selection is not null)
        {
            foreach (var highlight in _selection.Highlights)
            {
                if (!selectionByPage.TryGetValue(highlight.Page, out var list))
                {
                    list = new List<PdfRect>();
                    selectionByPage[highlight.Page] = list;
                }

                list.Add(highlight.Rect);
            }
        }

        var current = _currentMatchIndex >= 0 && _currentMatchIndex < _searchHits.Count
            ? _searchHits[_currentMatchIndex]
            : (SearchHit?)null;

        foreach (var pageIndex in _pagesNeedingOverlay)
        {
            if (pageIndex < 0 || pageIndex >= Pages.Count)
            {
                continue;
            }

            var page = Pages[pageIndex];

            // Junta, nesta ordem: ocorrencias da busca e depois a selecao.
            var desired = new List<(HighlightKind Kind, PdfRect Rect)>();

            if (_textProvider is not null
                && pageIndex < PageSizes.Count
                && searchByPage.TryGetValue(pageIndex, out var hits))
            {
                var pageText = _textProvider.GetPageText(pageIndex);
                var geometry = GetGeometry(pageIndex);

                foreach (var hit in hits)
                {
                    if (hit.WordIndex >= pageText.Words.Count)
                    {
                        continue;
                    }

                    var kind = current is not null
                               && hit.PageIndex == current.Value.PageIndex
                               && hit.WordIndex == current.Value.WordIndex
                        ? HighlightKind.CurrentMatch
                        : HighlightKind.Search;

                    var wordCount = Math.Max(1, hit.WordCount);
                    var endWord = Math.Min(pageText.Words.Count, hit.WordIndex + wordCount);
                    for (var w = hit.WordIndex; w < endWord; w++)
                    {
                        desired.Add((kind, geometry.ToPixels(pageText.Words[w].Bounds)));
                    }
                }
            }

            if (selectionByPage.TryGetValue(pageIndex, out var rects))
            {
                foreach (var rect in rects)
                {
                    desired.Add((HighlightKind.Selection, rect));
                }
            }

            EnsureCapacity(page, desired.Count);

            for (var i = 0; i < desired.Count; i++)
            {
                var (kind, rect) = desired[i];
                page.Overlays[i].Set(kind, rect.X, rect.Y, rect.Width, rect.Height);
            }

            if (desired.Count > 0)
            {
                _pagesWithOverlays.Add(pageIndex);
            }
            else
            {
                _pagesWithOverlays.Remove(pageIndex);
            }
        }

        // Mesmo conjunto de paginas sujas: quem pediu para recalcular os
        // destaques da S06 espera que o overlay de objetos da S09 acompanhe.
        RefreshObjectOverlays();
        RefreshImageOverlays();

        _pagesNeedingOverlay.Clear();
    }

    /// <summary>
    /// Reconstroi os quadrilateros de imagem e as alcas da imagem selecionada
    /// (S14c).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A geometria vem de <see cref="ImageObjectHitTester.DisplayQuad"/>, a
    /// mesma do hit-test.</b> E a armadilha nº 1 da S09: se o poligono desenhado
    /// saisse de uma formula e o clique de outra, o usuario clicaria num lugar e
    /// selecionaria outro. Nao ha conta de zoom nem de rotacao neste metodo — a
    /// conversao e <see cref="PageGeometry"/>.
    /// </para>
    /// <para>
    /// <b>Desenha <see cref="ImageObject.CurrentBounds"/>, via <c>Ctm</c>, e nao
    /// a caixa de origem.</b> O arrasto escreve a caixa corrente a cada
    /// movimento; desenhar a de origem deixaria a moldura parada enquanto a
    /// imagem anda.
    /// </para>
    /// <para>
    /// <b>As alcas so existem para a imagem selecionada que aceita gesto.</b>
    /// Uma alca que nao responde ao arrasto e pior que alca nenhuma.
    /// </para>
    /// </remarks>
    private void RefreshImageOverlays()
    {
        if (!_isEditMode || _objectProvider is null)
        {
            foreach (var index in _pagesWithImageOverlays)
            {
                if (index >= 0 && index < Pages.Count)
                {
                    Pages[index].ImageOverlays.Clear();
                    Pages[index].ImageHandles.Clear();
                }
            }

            _pagesWithImageOverlays.Clear();
            return;
        }

        foreach (var pageIndex in _pagesNeedingOverlay)
        {
            if (pageIndex < 0 || pageIndex >= Pages.Count)
            {
                continue;
            }

            var model = _objectProvider.GetPageModel(pageIndex);
            var page = Pages[pageIndex];

            // A imagem apagada nao e desenhada: ela nao vai para o PDF salvo.
            var visiveis = model is null
                ? []
                : model.ImageObjects.Where(i => !i.IsDeleted).ToList();

            // S14d — o bloco novo entra na MESMA lista, e por ultimo. Duas razoes:
            // (1) sem isto o bloco inserido nao existe para a interface — nao
            // aparece, nao recebe alcas e nao da para ajustar antes de salvar,
            // que era a lacuna declarada na S14c; (2) a ordem e a de desenho do
            // PDF, e o bloco novo e anexado ao /Contents no Save, logo e pintado
            // por cima das imagens do arquivo (armadilha nº 5).
            if (model is not null)
            {
                visiveis.AddRange(model.InsertedImageObjects.Where(i => !i.IsDeleted));
            }

            if (visiveis.Count == 0)
            {
                page.ImageOverlays.Clear();
                page.ImageHandles.Clear();
                _pagesWithImageOverlays.Remove(pageIndex);
                continue;
            }

            var geometry = TextObjectHitTester.DisplayGeometry(model!, _zoom);
            EnsureImageCapacity(page, visiveis.Count);

            for (var i = 0; i < visiveis.Count; i++)
            {
                var imagem = visiveis[i];
                var overlay = page.ImageOverlays[i];
                var corners = ImageObjectHitTester.DeviceCorners(geometry, ImageObjectHitTester.DisplayQuad(imagem));

                overlay.ObjectId = imagem.Id;
                overlay.SetPoints(corners[0], corners[1], corners[2], corners[3]);

                // Hachura = nao aceita o gesto (imagem inline, ou sem cm proprio).
                // Mesmo recurso visual que a S09 usa para "nao editavel".
                overlay.IsNonEditable = !imagem.CanTransform;
                overlay.Tooltip = DescribeImage(imagem);
                overlay.IsSelected = string.Equals(imagem.Id, _selectedImageId, StringComparison.Ordinal);
                overlay.IsHovered = string.Equals(imagem.Id, _hoveredObjectId, StringComparison.Ordinal);
            }

            BuildImageHandles(page, geometry, visiveis);
            _pagesWithImageOverlays.Add(pageIndex);
        }
    }

    /// <summary>Alcas da imagem selecionada, nos quatro cantos do quadrilatero.</summary>
    private void BuildImageHandles(
        PdfPageViewModel page, PageGeometry geometry, IReadOnlyList<ImageObject> visiveis)
    {
        page.ImageHandles.Clear();

        if (_selectedImage is null || !_selectedImage.CanTransform)
        {
            return;
        }

        var imagem = visiveis.FirstOrDefault(i => string.Equals(i.Id, _selectedImageId, StringComparison.Ordinal));
        if (imagem is null)
        {
            return;
        }

        var quad = ImageObjectHitTester.DisplayQuad(imagem);
        var cantos = ImageObjectHitTester.DeviceCorners(geometry, quad);

        // Ordem dos cantos igual a de ModelQuad: P0 topo-esquerda, P1
        // topo-direita, P2 base-direita, P3 base-esquerda.
        page.ImageHandles.Add(new ResizeHandle { Corner = ImageResizeHandle.TopLeft, X = cantos[0].X, Y = cantos[0].Y });
        page.ImageHandles.Add(new ResizeHandle { Corner = ImageResizeHandle.TopRight, X = cantos[1].X, Y = cantos[1].Y });
        page.ImageHandles.Add(new ResizeHandle { Corner = ImageResizeHandle.BottomRight, X = cantos[2].X, Y = cantos[2].Y });
        page.ImageHandles.Add(new ResizeHandle { Corner = ImageResizeHandle.BottomLeft, X = cantos[3].X, Y = cantos[3].Y });
    }

    /// <summary>Texto do tooltip de uma imagem.</summary>
    private static string DescribeImage(ImageObject image)
    {
        var partes = new List<string>(4)
        {
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{image.WidthInSamples} x {image.HeightInSamples} px, {image.EffectiveDpi:0.#} dpi"),
        };

        // S14d — o bloco novo NAO tem XObject no arquivo: ele nasce no Save.
        // Dizer "XObject ?" seria o mesmo tipo de mentira silenciosa que o
        // `ImageIndex = 0` conta (armadilha nº 1), so que na tela.
        partes.Add(image.IsInserted
            ? "bloco novo (ainda nao esta no arquivo)"
            : image.IsInline
                ? "imagem inline"
                : $"XObject {image.ResourceName ?? "?"}");

        if (!string.IsNullOrEmpty(image.ColorSpace))
        {
            partes.Add(image.ColorSpace);
        }

        if (!image.CanTransform)
        {
            partes.Add("nao aceita mover nem redimensionar");
        }

        return string.Join(" — ", partes);
    }

    /// <summary>
    /// Reconstroi os quadrilateros de objeto das paginas marcadas.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Roda junto de <see cref="RefreshOverlays"/> porque as duas usam o mesmo
    /// conjunto de paginas sujas: quem marca uma pagina para recalcular espera
    /// que <b>tudo</b> que se desenha sobre ela seja refeito.
    /// </para>
    /// <para>
    /// <b>Armadilha nº 6.</b> So as paginas do conjunto ganham elementos — o
    /// conjunto e alimentado pela faixa visivel, nunca pelo documento inteiro.
    /// Paginas fora dele tem <c>ObjectOverlays</c> <b>vazia</b> e nao pagam nada.
    /// </para>
    /// <para>
    /// <b>Armadilha nº 1.</b> A geometria vem de
    /// <see cref="TextObjectHitTester.DisplayGeometry"/>, a mesma do hit-test.
    /// Nao ha conta de zoom nem de rotacao neste metodo.
    /// </para>
    /// </remarks>
    private void RefreshObjectOverlays()
    {
        if (!_isEditMode || _objectProvider is null)
        {
            // Sair do modo edicao tem que limpar o que ja existe, e nao so parar
            // de acrescentar: sem isto os quadrilateros ficariam na tela.
            foreach (var index in _pagesWithObjectOverlays)
            {
                if (index >= 0 && index < Pages.Count)
                {
                    Pages[index].ObjectOverlays.Clear();
                }
            }

            _pagesWithObjectOverlays.Clear();
            return;
        }

        foreach (var pageIndex in _pagesNeedingOverlay)
        {
            if (pageIndex < 0 || pageIndex >= Pages.Count)
            {
                continue;
            }

            var model = _objectProvider.GetPageModel(pageIndex);
            var page = Pages[pageIndex];

            if (model is null || model.TextObjects.Count == 0)
            {
                page.ObjectOverlays.Clear();
                _pagesWithObjectOverlays.Remove(pageIndex);
                continue;
            }

            var geometry = TextObjectHitTester.DisplayGeometry(model, _zoom);
            var texts = model.TextObjects;
            EnsureObjectCapacity(page, texts.Count);

            for (var i = 0; i < texts.Count; i++)
            {
                var text = texts[i];
                var overlay = page.ObjectOverlays[i];
                var corners = TextObjectHitTester.DeviceCorners(geometry, text.Quad);

                overlay.ObjectId = text.Id;
                overlay.SetPoints(corners[0], corners[1], corners[2], corners[3]);
                overlay.IsNonEditable = !text.IsNativelyEditable;
                overlay.IsInvisible = text.IsInvisible;
                overlay.Tooltip = DescribeObject(text);
                overlay.IsSelected = string.Equals(text.Id, _selectedObjectId, StringComparison.Ordinal);
                overlay.IsHovered = string.Equals(text.Id, _hoveredObjectId, StringComparison.Ordinal);
            }

            _pagesWithObjectOverlays.Add(pageIndex);
        }
    }

    /// <summary>Texto do tooltip de um objeto.</summary>
    private static string DescribeObject(TextObject text)
    {
        var preview = text.OriginalText.Length <= 60
            ? text.OriginalText
            : text.OriginalText[..60] + "...";

        var lines = new List<string>
        {
            string.IsNullOrWhiteSpace(preview) ? "(sem texto)" : preview,
            NativeEditCapabilityEvaluator.DescribeCapability(text.EditCapability) +
            (text.EditCapabilityReason is { Length: > 0 } reason ? $" — {reason}" : string.Empty),
        };

        if (text.IsInvisible)
        {
            lines.Add("Texto invisivel no arquivo (Tr 3/Tr 7).");
        }

        if (text.FillColorUnresolved)
        {
            lines.Add($"Cor nao resolvida: {text.FillColorOperator ?? "operador desconhecido"}");
        }

        return string.Join('\n', lines);
    }

    /// <summary>Mesma ideia de <see cref="EnsureCapacity"/>, para os objetos.</summary>
    private static void EnsureObjectCapacity(PdfPageViewModel page, int total)
    {
        var overlays = page.ObjectOverlays;

        while (overlays.Count > total)
        {
            overlays.RemoveAt(overlays.Count - 1);
        }

        while (overlays.Count < total)
        {
            overlays.Add(new ObjectOverlay());
        }
    }

    /// <summary>Mesma ideia de <see cref="EnsureCapacity"/>, para as imagens.</summary>
    /// <remarks>
    /// <b>Reaproveita os objetos e nao recria a colecao.</b> Trocar a colecao
    /// inteira a cada arrasto faria o <c>ItemsControl</c> reconstruir todos os
    /// poligonos da pagina a cada <c>MouseMove</c> — e o arrasto de uma imagem
    /// numa pagina de 200 objetos de texto custaria 200 elementos WPF por
    /// movimento.
    /// </remarks>
    private static void EnsureImageCapacity(PdfPageViewModel page, int total)
    {
        var overlays = page.ImageOverlays;

        while (overlays.Count > total)
        {
            overlays.RemoveAt(overlays.Count - 1);
        }

        while (overlays.Count < total)
        {
            overlays.Add(new ObjectOverlay());
        }
    }

    /// <summary>
    /// Ajusta a colecao ao tamanho exato, reaproveitando os objetos existentes.
    /// </summary>
    private static void EnsureCapacity(PdfPageViewModel page, int total)
    {
        var overlays = page.Overlays;

        while (overlays.Count > total)
        {
            overlays.RemoveAt(overlays.Count - 1);
        }

        while (overlays.Count < total)
        {
            overlays.Add(new HighlightBox(HighlightKind.Search));
        }
    }

    // ------------------------------------------------------------- abrir ----

    /// <summary>
    /// Le os tamanhos e monta a lista de paginas. Roda a leitura fora da UI:
    /// em documento de 500 paginas sao centenas de chamadas nativas.
    /// </summary>
    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        var docForSizes = CurrentRenderDocument;
        var sizes = await Task.Run(() => PdfPageSizes.Read(docForSizes), cancellationToken)
            .ConfigureAwait(true);

        PageSizes = sizes;
        OnPropertyChanged(nameof(PageSizes));
        OnPropertyChanged(nameof(PageCount));

        // Os ids de objeto e o conjunto de paginas com quadrilatero sao do
        // documento anterior. O modo de edicao em si e preferencia do usuario
        // (como o modo de zoom) e continua ligado — mas a selecao nao: apontar
        // para um objeto que nao existe mais seria pior que nao ter selecao.
        _pagesWithObjectOverlays.Clear();
        _selectedObjectId = null;
        _hoveredObjectId = null;
        _hoveredTooltip = null;
        SelectedObject = null;

        // S14c: a imagem selecionada e do documento anterior. Sem esta linha o
        // inspetor continuaria descrevendo uma imagem que nao existe mais — e o
        // gesto seguinte escreveria na caixa de um objeto orfao.
        CancelImageDrag();
        _selectedImage = null;
        _selectedImageId = null;
        _imageMessage = null;
        _pagesWithImageOverlays.Clear();
        OnPropertyChanged(nameof(ImageMessage));
        OnPropertyChanged(nameof(HasImageMessage));
        OnPropertyChanged(nameof(SelectedImage));
        OnPropertyChanged(nameof(SelectedImageId));
        OnPropertyChanged(nameof(HasImageSelection));
        OnPropertyChanged(nameof(CanDragSelectedImage));
        OnPropertyChanged(nameof(ShowsImageTransformWarning));
        NotifyImageDescription();

        OnPropertyChanged(nameof(SelectedObject));
        OnPropertyChanged(nameof(SelectedObjectId));
        OnPropertyChanged(nameof(HasObjectSelection));
        OnPropertyChanged(nameof(HasAnySelection));
        OnPropertyChanged(nameof(HoverTooltip));
        OnPropertyChanged(nameof(Description));

        // O painel de estilo apontava para um objeto do documento anterior (S11c).
        TextStyle.Clear();

        Pages.Clear();
        for (var i = 0; i < sizes.Length; i++)
        {
            Pages.Add(new PdfPageViewModel(i));
        }

        RebuildLayout(keepScrollOffset: 0);
        ApplyZoomMode();

        // Se o modo edicao ja estava ligado, o documento novo precisa dos
        // quadrilateros: sem isto o overlay so apareceria depois da primeira
        // rolagem.
        MarkVisiblePagesDirty();
        RefreshOverlays();

        RequestVisibleRange();
    }

    // ----------------------------------------------------------- viewport ----

    /// <summary>
    /// A view chama aqui a cada rolagem/redimensionamento.
    /// </summary>
    public void UpdateViewport(double top, double height, double width)
    {
        _viewportTop = top;
        _viewportHeight = height;
        _viewportWidth = width;
        _viewportKnown = height > 0 && width > 0;

        if (_layout is null)
        {
            return;
        }

        var center = _layout.GetPageAtViewportCenter(top, height);
        if (center >= 0 && center != _currentPageIndex)
        {
            _currentPageIndex = center;
            OnPropertyChanged(nameof(CurrentPage));
        }

        if (_zoomMode != PdfZoomMode.Free && _viewportKnown)
        {
            var fitted = ComputeFittedZoom();
            if (fitted > 0 && Math.Abs(fitted - _zoom) > 0.001)
            {
                SetZoomInternal(fitted, rebuildNow: true);
                return;
            }
        }

        RequestVisibleRange();
    }

    /// <summary>Rola ate uma pagina (0-based). Usado pelas miniaturas (S05) e pela busca (S06).</summary>
    public void ScrollToPage(int pageIndex)
    {
        if (_layout is null || pageIndex < 0 || pageIndex >= PageCount)
        {
            return;
        }

        _currentPageIndex = pageIndex;
        OnPropertyChanged(nameof(CurrentPage));

        ScrollToOffsetRequested?.Invoke(this, _layout.GetPageTop(pageIndex));
        RequestVisibleRange();
    }

    // ---------------------------------------------------------- navegacao ----
    // (S05) As quatro abaixo existem para o teclado: PageUp/PageDown e Home/End
    // andam em paginas inteiras, nao em pixels.

    /// <summary>Vai para a pagina seguinte.</summary>
    public void GoToNextPage() => ScrollToPage(Math.Min(PageCount - 1, _currentPageIndex + 1));

    /// <summary>Vai para a pagina anterior.</summary>
    public void GoToPreviousPage() => ScrollToPage(Math.Max(0, _currentPageIndex - 1));

    /// <summary>Vai para a primeira pagina.</summary>
    public void GoToFirstPage() => ScrollToPage(0);

    /// <summary>Vai para a ultima pagina.</summary>
    public void GoToLastPage() => ScrollToPage(PageCount - 1);

    /// <summary>Vai para uma pagina informada pelo usuario (1-based).</summary>
    public void GoToPage(int pageNumber) => ScrollToPage(Math.Clamp(pageNumber, 1, PageCount) - 1);

    // --------------------------------------------------------------- zoom ----

    public void SetZoom(double zoom)
    {
        ZoomMode = PdfZoomMode.Free;
        SetZoomInternal(zoom, rebuildNow: false);
    }

    public void ZoomIn() => SetZoom(_zoom * 1.25);

    public void ZoomOut() => SetZoom(_zoom / 1.25);

    public void FitWidth()
    {
        ZoomMode = PdfZoomMode.FitWidth;
        var fitted = ComputeFittedZoom();
        if (fitted > 0)
        {
            SetZoomInternal(fitted, rebuildNow: true);
        }
    }

    public void FitPage()
    {
        ZoomMode = PdfZoomMode.FitPage;
        var fitted = ComputeFittedZoom();
        if (fitted > 0)
        {
            SetZoomInternal(fitted, rebuildNow: true);
        }
    }

    private void SetZoomInternal(double zoom, bool rebuildNow)
    {
        var clamped = Math.Clamp(zoom, MinZoom, MaxZoom);
        if (Math.Abs(clamped - _zoom) < 0.0005)
        {
            return;
        }

        _zoom = clamped;
        OnPropertyChanged(nameof(Zoom));
        OnPropertyChanged(nameof(ZoomPercent));

        if (rebuildNow)
        {
            _zoomTimer.Stop();
            ApplyZoom();
        }
        else
        {
            ScheduleLayoutRebuild();
        }
    }

    private void ScheduleLayoutRebuild()
    {
        // Cada mudanca reinicia o timer: so o ultimo valor de uma rajada vale.
        _zoomTimer.Stop();
        _zoomTimer.Start();
    }

    private void OnZoomDebounceElapsed(object? sender, EventArgs e)
    {
        _zoomTimer.Stop();
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        // Geraçao nova: renders da escala antiga sao descartados na chegada.
        CancelPending();
        RebuildLayout(keepScrollOffset: _viewportTop + (_viewportHeight / 2.0), keepAnchor: true);
        RequestVisibleRange();
    }

    /// <summary>
    /// Aplica o zoom do modo escolhido. Na primeira abertura a viewport ainda
    /// nao foi informada pela view; nesse caso quem ajusta e o proximo
    /// <see cref="UpdateViewport"/>.
    /// </summary>
    private void ApplyZoomMode()
    {
        if (_zoomMode == PdfZoomMode.Free || !_viewportKnown || _layout is null)
        {
            return;
        }

        var fitted = ComputeFittedZoom();
        if (fitted > 0)
        {
            SetZoomInternal(fitted, rebuildNow: true);
        }
    }

    private double ComputeFittedZoom()
    {
        if (_layout is null || !_viewportKnown || PageSizes.Count == 0)
        {
            return 0;
        }

        const double padding = 16.0;
        var availableWidth = Math.Max(50, _viewportWidth - padding);
        var availableHeight = Math.Max(50, _viewportHeight - padding);

        // Os tamanhos guardados estao em pontos; o zoom e pontos -> DIPs.
        var widest = PageSizes.Max(size => size.Width);
        var tallest = PageSizes.Max(size => size.Height);
        if (widest <= 0 || tallest <= 0)
        {
            return 0;
        }

        var byWidth = availableWidth / widest;

        return _zoomMode switch
        {
            PdfZoomMode.FitWidth => byWidth,
            PdfZoomMode.FitPage => Math.Min(byWidth, availableHeight / tallest),
            _ => 0,
        };
    }

    // ------------------------------------------------------------- layout ----

    private void RebuildLayout(double keepScrollOffset, bool keepAnchor = false)
    {
        if (PageSizes.Count == 0)
        {
            return;
        }

        var previous = _layout;
        _layout = new PageLayout(PageSizes, _zoom);

        // Manter o "centro" no mesmo lugar ao dar zoom: sem isso a pagana salta.
        var anchorPage = keepAnchor && previous is not null
            ? previous.GetPageAt(keepScrollOffset)
            : 0;
        var anchorRatio = keepAnchor && previous is not null && previous.PageCount > 0
            ? (keepScrollOffset - previous.GetPageTop(anchorPage)) /
              Math.Max(1.0, previous.GetPageHeight(anchorPage))
            : 0.0;

        foreach (var page in Pages)
        {
            page.Width = _layout.GetPageWidth(page.PageIndex);
            page.Height = _layout.GetPageHeight(page.PageIndex);
        }

        // Os destaques sao calculados com a escala atual: mudou o layout,
        // recalcula quem ja esta pintado.
        MarkPaintedPagesDirty();
        RefreshOverlays();

        if (keepAnchor)
        {
            var target = _layout.GetPageTop(anchorPage) + (anchorRatio * _layout.GetPageHeight(anchorPage));
            var offset = Math.Max(0, target - (_viewportHeight / 2.0));
            ScrollToOffsetRequested?.Invoke(this, offset);
        }
    }

    // ------------------------------------------------------------- render ----

    private void RequestVisibleRange()
    {
        if (_layout is null)
        {
            return;
        }

        var range = _viewportKnown
            ? _layout.GetVisibleRange(_viewportTop, _viewportHeight, EffectivePreRenderMargin)
            : new PageRange(0, Math.Min(PageCount - 1, 3));

        var center = (range.Start + range.End) / 2.0;
        var scale = RenderScale;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _desired.Clear();
            for (var i = range.Start; i <= range.End; i++)
            {
                _desired.Add(i);
            }

            for (var i = range.Start; i <= range.End; i++)
            {
                if (_queued.Contains(i))
                {
                    continue;
                }

                // Ja temos o bitmap certo? Aplica direto: voltar a uma pagina
                // visitada nao custa um render.
                if (_cache.TryGet(i, scale, out var cached) && cached is not null)
                {
                    var page = i;
                    var bitmap = cached;
                    _dispatcher.BeginInvoke(() => ApplyToPage(page, bitmap), DispatcherPriority.Background);
                    continue;
                }

                _queued.Add(i);
                _queue.Enqueue(i, Math.Abs(i - center));
            }
        }

        Pump();
    }

    private void Pump()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            while (_activeRenders < MaxConcurrentRenders && TryDequeueWanted(out var page))
            {
                _activeRenders++;
                _ = RenderAsync(page);
            }
        }
    }

    /// <summary>
    /// Tira o proximo pedido ainda desejado. Os que ficaram obsoletos sao
    /// descartados aqui — e assim que "rolar rapido cancela" acontece de fato.
    /// </summary>
    private bool TryDequeueWanted(out int page)
    {
        while (_queue.TryDequeue(out var candidate, out _))
        {
            _queued.Remove(candidate);
            if (_desired.Contains(candidate))
            {
                page = candidate;
                return true;
            }
        }

        page = -1;
        return false;
    }

    private async Task RenderAsync(int pageIndex)
    {
        RenderTarget? target = null;
        long generation;
        double scale;
        bool smartDark;
        CancellationToken token;

        lock (_gate)
        {
            if (_disposed)
            {
                _activeRenders--;
                return;
            }

            target = _renderTarget;
            target.AddRef();
            generation = Interlocked.Read(ref _generation);
            scale = RenderScale;
            smartDark = _isSmartDarkMode;
            token = _cancellation.Token;
        }

        try
        {
            using var bitmap = await target.Service.RenderAsync(pageIndex, scale, token)
                .ConfigureAwait(false);

            // Chegou tarde: outra geracao de zoom ou outro documento.
            if (token.IsCancellationRequested || Interlocked.Read(ref _generation) != generation)
            {
                return;
            }

            if (smartDark)
            {
                SmartDarkInverter.Apply(bitmap);
            }

            var source = SkiaBitmapConverter.ToBitmapSource(bitmap, 96.0 * _dpiScale, 96.0 * _dpiScale);
            _cache.Put(pageIndex, scale, source);

            if (Interlocked.Read(ref _generation) != generation)
            {
                return;
            }

            await _dispatcher.InvokeAsync(
                () =>
                {
                    if (Interlocked.Read(ref _generation) == generation)
                    {
                        ApplyToPage(pageIndex, source);
                    }
                },
                DispatcherPriority.Background);
        }
        catch (OperationCanceledException)
        {
            // Cancelamento e caminho normal: nao e erro.
        }
        catch (PdfException ex)
        {
            Log.Error(ex, "Falha ao renderizar a pagina {Pagina}.", pageIndex + 1);
        }
        catch (Exception ex)
        {
            // Nunca engolir: um render que estoura nao pode derrubar a janela.
            Log.Error(ex, "Erro inesperado ao renderizar a pagina {Pagina}.", pageIndex + 1);
        }
        finally
        {
            target?.Release();

            lock (_gate)
            {
                _activeRenders--;
            }

            Pump();
        }
    }

    /// <summary>
    /// Troca o documento subjacente de renderização pela revisão temporária de trabalho
    /// (prévia ao vivo) invalidando apenas as páginas modificadas sem limpar os bitmaps atuais
    /// antes de o novo quadro ficar pronto.
    /// </summary>
    public void SwapRenderDocument(IPdfDocument newDocument, IReadOnlyCollection<int>? dirtyPages)
    {
        ArgumentNullException.ThrowIfNull(newDocument);

        RenderTarget? previous = null;
        lock (_gate)
        {
            if (_disposed)
            {
                newDocument.Dispose();
                return;
            }

            previous = _renderTarget;
            _renderTarget = new RenderTarget(newDocument, new PageRenderService(newDocument));
        }

        CancelPending();
        if (dirtyPages is { Count: > 0 })
        {
            foreach (var pageIndex in dirtyPages)
            {
                _cache.InvalidatePage(pageIndex);
            }
        }
        else
        {
            _cache.Clear();
        }

        previous?.Release();
        RequestVisibleRange();
        OnPropertyChanged(nameof(SourcePath));
        OnPropertyChanged(nameof(SourceSha256));
    }

    /// <summary>
    /// Restaura o provedor de objetos e a pilha de comandos ao cruzar um checkpoint de salvamento.
    /// </summary>
    public void RestoreSessionState(IPageObjectProvider? provider, CommandStack stack)
    {
        ArgumentNullException.ThrowIfNull(stack);

        CancelInlineEdit();
        CancelInsertText();
        ClearObjectSelection();
        ObjectProvider = provider;
        Stack = stack;
        RefreshOverlays();
        OnPropertyChanged(nameof(HasUnsavedEdits));
    }

    private void ApplyToPage(int pageIndex, BitmapSource bitmap)
    {
        if (pageIndex < 0 || pageIndex >= Pages.Count)
        {
            return;
        }

        Pages[pageIndex].Image = bitmap;
        Interlocked.Increment(ref _renderRevision);
        OnPropertyChanged(nameof(RenderRevision));
    }

    /// <summary>
    /// Aborta o que esta em voo e invalida os resultados a caminho.
    /// Os renders nativos ja iniciados terminam (nao ha como interromper), mas
    /// o resultado deles e descartado por causa da geracao nova.
    /// </summary>
    private void CancelPending()
    {
        Interlocked.Increment(ref _generation);

        var previous = _cancellation;
        _cancellation = new CancellationTokenSource();
        previous.Cancel();
        previous.Dispose();

        lock (_gate)
        {
            _queue.Clear();
            _queued.Clear();
        }
    }

    // ------------------------------------------------------------ dispose ----

    public void Dispose()
    {
        RenderTarget? toRelease;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toRelease = _renderTarget;
        }

        if (_stack is not null)
        {
            _stack.Changed -= OnStackChanged;
            _stack = null;
        }
        _zoomTimer.Stop();
        CancelPending();
        _cache.Clear();

        foreach (var page in Pages)
        {
            page.Image = null;
            page.Overlays.Clear();
            page.ObjectOverlays.Clear();
        }

        _pagesWithOverlays.Clear();
        _pagesWithObjectOverlays.Clear();
        _pagesNeedingOverlay.Clear();
        _selectedObjectId = null;
        _hoveredObjectId = null;
        SelectedObject = null;
        toRelease?.Release();
    }

    private sealed class RenderTarget(IPdfDocument document, IPageRenderService service)
    {
        private int _refCount = 1;

        public IPdfDocument Document { get; } = document;
        public IPageRenderService Service { get; } = service;

        public void AddRef() => Interlocked.Increment(ref _refCount);

        public void Release()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                Document.Dispose();
            }
        }
    }
}
