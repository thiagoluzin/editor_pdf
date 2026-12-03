using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Analysis;
using PDFStudio.App.Services;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Automation;
using PDFStudio.Core.Branding;
using PDFStudio.Core.Compare;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Installer;
using PDFStudio.Core.Outlines;
using PDFStudio.Core.PageStamping;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Redaction;
using PDFStudio.Core.Signatures;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using PDFStudio.OCR;
using PDFStudio.Office;
using PDFStudio.Rendering;
using PDFStudio.Security;
using PDFStudio.ScannedEdit;
using PDFStudio.Storage;
using PDFStudio.UI.Viewing;
using Serilog;

namespace PDFStudio.App.ViewModels;

/// <summary>
/// ViewModel da janela principal: abre arquivos, mostra o status e expoe o zoom.
/// A visualizacao em si e do <see cref="PdfViewerViewModel"/>.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private readonly IPdfDocumentService _documentService;
    private readonly IFileDialogService _fileDialog;
    private readonly IUserDialogs _dialogs;

    /// <summary>
    /// Diálogos de imagem (S14d). O viewer opera a imagem; o App é quem sabe
    /// abrir a caixa de diálogo — a mesma divisão de <see cref="_fileDialog"/>.
    /// </summary>
    private readonly IImageFileDialogs _imageDialogs;

    /// <summary>
    /// Abre documentos criptografados no editor integrado que preserva a proteção ao salvar.
    /// </summary>
    private readonly IProtectedDocumentEditor _protectedEditor;
    private bool IsFormPreview { get; init; }
    internal DocumentHistory? History { get; }
    public bool ShowPageShadows { get; private set => SetProperty(ref field, value); } = true;

    /// <summary>
    /// Fase 6: quem transforma o PDF em DOCX/XLSX/PPTX. A composição inteira
    /// (analisar, montar o layout, gravar) vive no motor — aqui só se escolhe o
    /// destino e se conta o que aconteceu.
    /// </summary>
    private readonly IOfficeExportPipeline _officeExport;
    private readonly IPdfPrintService _printService;

    /// <summary>
    /// S25: o que a detecção disse sobre o documento aberto. Nulo até abrir algo.
    /// </summary>
    private SignatureInfo? _assinatura;
    private CancellationTokenSource? _signatureCheckCancellation;
    private string? _verifiedSignatureSummary;
    internal Task SignatureCheck { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// S25: o usuário já viu o aviso e confirmou que aceita invalidar a
    /// assinatura. Vale para <b>este</b> documento — é zerado a cada abertura,
    /// porque confirmar uma vez não é confirmar para sempre.
    /// </summary>
    private bool _assinaturaConfirmada;

    private PdfViewerViewModel? _viewer;
    public enum SaveOutcome { NotPublished, PublishedAndReopened, PublishedReopenPending }
    public SaveOutcome LastSaveOutcome { get; private set; }
    private PublishedRevisionState? _publishedRevision;
    private ThumbnailsViewModel? _thumbnails;
    private DocumentSearchService? _search;
    private CancellationTokenSource? _indexCancellation;
    private Task _indexTask = Task.CompletedTask;
    private Task? _disposeTask;
    private bool _disposed;
    internal Func<string, int, DocumentSearchService>? SearchFactoryForTest;
    internal Action<IProgress<(int Done, int Total)>>? IndexProgressForTest;
    private CancellationTokenSource? _classificationCancellation;
    private Task _classificationTask = Task.CompletedTask;
    private string _statusText = "Pronto";
    private int? _selectedZoomPreset;
    private int? _targetPage;
    private string? _enteredPageAddress;
    private bool _isBusy;
    private string _searchText = string.Empty;
    private bool _isIndexing;
    private string _indexProgress = string.Empty;

    // S08: classificacao de pagina.
    private bool _isDiagnosticsVisible;
    private bool _isClassifying;
    private PageClassification? _currentPageClassification;
    private DocumentOpenReport? _openReport;

    // S10: pilha de undo/redo. Criada a cada documento aberto; a S11
    // empilha comandos conforme o usuario edita. Por enquanto a pilha existe
    // vazia e Ctrl+Z/Ctrl+Y sao no-ops — o binding e a condicao CanExecute
    // ja estao certos para quando a S11 comecar a empilhar.
    private CommandStack? _stack;
    private PdfDocumentSession? _session;
    private readonly SessionRecoveryStore? _sessionRecovery;
    private DocumentTabItem? _activeTab;
    private bool _isCommandPaletteOpen;
    private string _commandPaletteQuery = string.Empty;
    private CommandPaletteItem? _selectedCommandPaletteItem;
    private bool _isSplitViewActive;
    private PdfViewerViewModel? _secondaryViewer;
    private bool _ownsSecondaryViewer;
    private bool _isLeftRailExpanded = true;
    private int _activeInspectorTabIndex;
    private bool _isDarkMode;
    private ShellAppearance? _appearance;
    private PageReadingColors _readingColors;
    private bool _showComments = true;
    private bool _showConnectorLines = true;
    private bool _blockRiskyAttachments = true;
    private string _activeShellView = "Inicio";
    private int _activeLeftRailTabIndex;
    private bool _isCommentsPaneOpen;
    private bool HasBookmarkEdits => _session?.ActiveSegment.EditedBookmarks is not null;
    private IReadOnlyList<PdfBookmarkNode>? _displayedBookmarks;
    private string _newBookmarkTitle = string.Empty;
    private string _stampText = "APROVADO";
    private string _stickyNoteText = "Revisar este item";
    private string _watermarkText = "CONFIDENCIAL";
    private string _headerCenterText = string.Empty;
    private string _footerCenterText = "Página {page} de {total}";
    private string _batesPrefix = "DOC-";
    private int _batesStartNumber = 1;
    private double _cropMarginPt = 36.0;
    private bool _isFormsPaneOpen;
    private PdfFormField? _selectedFormField;
    private string _formFieldEditValue = string.Empty;
    private bool _formFieldEditChecked;
    private string _newFormFieldName = "campo_novo";
    private string _signerNameText = "Assinado Digitalmente";
    private bool _isSecurityPaneOpen;
    private RedactionPreset _selectedRedactionPreset = RedactionPreset.AllSensitiveBrazil;
    private string _redactionSearchText = string.Empty;
    private string _redactionSummaryText = string.Empty;
    private string _pfxCertificatePath = string.Empty;
    private string _pfxPassword = string.Empty;
    private string _signatureReason = "Aprovado e assinado digitalmente";
    private string _signatureLocation = "";
    private string _signatureContact = "";
    private string _signatureDigest = "SHA-256";
    private bool _useCompatibilitySignature;
    private bool _verifySignaturesOnOpen = true;
    private string _signatureTimestampServerUrl = "";
    private bool _includeSignatureTimestamp;
    private SignatureVerificationTimeMode _signatureVerificationTimeMode = SignatureVerificationTimeMode.CurrentTime;
    private string _signatureStatusText = string.Empty;
    private string _compareSummaryText = string.Empty;
    private string _pdfAStatusText = string.Empty;
    private bool _isAutomationPaneOpen;
    private ActionWizardPreset _selectedActionWizardPreset = ActionWizardEngine.BuiltInPresets[0];
    private string _actionWizardStatusText = string.Empty;
    private string _assistantQuestionText = string.Empty;
    private string _localSummaryText = string.Empty;
    private CustomIconPreset _selectedIconPreset = CustomIconGenerator.BuiltInPresets[0];
    private string _customIconBadgeText = "PDF";
    private SolidColorBrush _customIconPrimaryBrush = CreateFrozenBrush(Color.FromRgb(0xE1, 0x25, 0x1B));
    private string _installerSourceDirectory = AppContext.BaseDirectory;
    private string _installerTargetDirectory = LocalAppInstaller.GetDefaultInstallDirectory();
    private int _installerProgressPercent;
    private string _installerStatusText = "Pronto para personalizar e instalar localmente.";
    private IReadOnlyList<CommandPaletteItem> _allPaletteItems = Array.Empty<CommandPaletteItem>();
    public IReadOnlyList<CommandPaletteItem> WindowTools { get; private set; } = [];
    internal IReadOnlyList<CommandPaletteItem> CatalogueCommands => _allPaletteItems;
    internal IEnumerable<CommandPaletteItem> RegisteredShortcuts => _allPaletteItems.Where(item => item.Shortcut.Length > 0);

    internal void SetWindowTools(params CommandPaletteItem[] tools)
    {
        WindowTools = tools;
        _allPaletteItems = [.. BuildCommandPaletteItems(), .. tools];
        OnPropertyChanged(nameof(WindowTools));
        RefreshCommandPaletteFilter();
    }
    private IReadOnlyList<CommandPaletteItem> _filteredPaletteItems = Array.Empty<CommandPaletteItem>();
    private DispatcherTimer? _livePreviewTimer;
    private DispatcherTimer? _recoveryDeadline;
    private Task _scheduledPreview = Task.CompletedTask;
    private int _recoverySeconds;
    private CancellationTokenSource? _livePreviewCts;
    private string? _lastKnownDiskSha256;
    private bool _suppressSessionChange;

    // ------------------------------------------------ S20b: OCR da pagina ----

    /// <summary>Disponibilidade dos modelos (T1), consultada a cada abertura.</summary>
    private OcrAvailability? _ocrDisponibilidade;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfViewerViewModel, HashSet<int>> _autoRecognized = new();
    internal Task ScannedPagePreparation { get; private set; } = Task.CompletedTask;

    // ------------------------------------------ S20c: edicao de regiao ----

    /// <summary>
    /// S20c: o armazém unificado (tarefa 1 da spec) — o único dono do par
    /// (OcrPage, camada) que a revisão da S20b achou separado (R2), e a fonte
    /// única do Save. O OCR registra; o painel de regiões lê e decide; o Save
    /// consulta camadas e patches daqui.
    /// </summary>
    private readonly ScannedEditStore _armazemS20c = new();

    /// <summary>O armazém para a UI (painel de regiões). Sem setter: o dono é a VM.</summary>
    internal ScannedEditStore ArmazemS20c => _armazemS20c;

    // ---------------------------------------------- S27: triagem da pagina ----

    /// <summary>
    /// S27: triagem da recomendacao de OCR. Heuristica da S08 SEMPRE; Jev
    /// (System One Model, TypeSafe) opcional — so na pagina ambigua e apenas
    /// com TYPESAFE_API_KEY no ambiente (sem ela, comportamento identico ao
    /// de hoje: zero rede).
    /// </summary>
    private readonly IPageTriageService _triagem;

    /// <summary>Decisao da pagina corrente quando o Jev foi consultado.</summary>
    private PageTriageDecision? _triagemAtual;

    private CancellationTokenSource? _triagemCancellation;

    /// <summary>
    /// O motor, UM por documento e criado FORA da thread de UI (armadilha 4 da
    /// S20b: o construtor carrega tres .onnx — 10 instancias somaram ~400 MB
    /// de alocação nativa na S19). <c>LazyThreadSafetyMode.ExecutionAndPublication</c>:
    /// duas paginas pedidas em sequencia nao constroem dois motores.
    /// </summary>
    private Lazy<IOcrEngine>? _ocrMotor;
    private OcrRecognitionProfile _ocrLanguage = OcrRecognitionProfile.Default;
    public IReadOnlyList<OcrRecognitionProfile> OcrLanguages => OcrRecognitionProfile.All;
    public OcrRecognitionProfile OcrLanguage
    {
        get => _ocrLanguage;
        set
        {
            if (value is null || IsBusy || IsOcrEmAndamento || !OcrLanguages.Contains(value) || value == _ocrLanguage) return;
            if (_ocrMotor is { IsValueCreated: true }) (_ocrMotor.Value as IDisposable)?.Dispose();
            _ocrMotor = new Lazy<IOcrEngine>(CriarMotorOcr);
            SetProperty(ref _ocrLanguage, value);
            OnPropertyChanged(nameof(OcrTooltip));
        }
    }

    /// <summary>
    /// Pre-processamento amarrado ao Recognize (T7). O padrao e <c>null</c>:
    /// deskew e perspectiva corrigem a imagem e DESLOCAM as caixas do OCR em
    /// relacao a imagem gravada — e o "fantasma" que a S20 proibe. A escolha
    /// so muda este campo pela janela do painel da S18 (T7), e a recusa de
    /// grade do servico e o portao quando o usuario escolhe um perfil agressivo.
    /// </summary>
    private PreprocessOptions? _ocrPreprocessamento;
    internal PreprocessProfile OcrTreatment => _ocrPreprocessamento?.Profile ?? PreprocessProfile.Original;

    /// <summary>Cancelamento do OCR corrente.</summary>
    private CancellationTokenSource? _ocrCancellation;

    /// <summary>Estado de progresso do OCR (vira a barra e o texto de status).</summary>
    private string _ocrProgresso = string.Empty;

    /// <summary>
    /// O documento aberto, para o render do OCR (S20b). O <c>IPdfDocument</c>
    /// e dono do PDFium; o <see cref="PdfViewerViewModel"/> guarda o dele e
    /// nao o expoe — e o App, que abriu o documento, quem empresta.
    /// </summary>
    private IPdfDocument? _ocrDocumento;

    /// <summary>
    /// S15: estado das paginas da sessao (ordem, rotacao, exclusao, duplicatas).
    /// </summary>
    /// <remarks>
    /// Criado a cada abertura e <b>passado ao Save</b>: as operacoes de pagina
    /// sao gravadas na mesma atualizacao incremental que o texto, senao a
    /// segunda gravacao reescreveria offsets que a primeira acabou de produzir.
    /// </remarks>
    private PageSequence? _pages;

    /// <summary>
    /// S26b: quem prepara a copia editavel (qpdf) dos PDFs que o gravador
    /// incremental recusaria.
    /// </summary>
    /// <remarks>
    /// A <b>medida</b> e a mesma do gravador (<c>SuporteDeGravacao</c>); este
    /// campo existe para o preparo, que e um subprocesso — nao pode rodar na
    /// thread de UI, e nao pode ser escondido dentro do <c>OpenFileAsync</c>
    /// como um efeito colateral invisivel. Injetado pela mesma razao que o
    /// qpdf do merge: nos testes entra um falso, e nada de I/O acontece.
    /// </remarks>
    private readonly IEditableCopyPreparer _copiaEditavel;

    /// <summary>
    /// S26b: o que a abertura tem a dizer sobre a copia editavel — qual arquivo
    /// foi aberto no lugar do original, ou por que o Salvar vai recusar.
    /// </summary>
    /// <remarks>
    /// Propriedade de <b>documento</b>, nao de evento: e zerada a cada abertura e
    /// entra no <see cref="BuildStatus"/>, porque a barra e recalculada do zero no
    /// zoom, na rolagem e no fim da classificacao.
    /// </remarks>
    private string? _avisoCopiaEditavel;
    public string? EditableCopyNotice
    {
        get => _avisoCopiaEditavel;
        private set => SetProperty(ref _avisoCopiaEditavel, value);
    }

    public MainViewModel(
        IPdfDocumentService documentService,
        IFileDialogService fileDialog,
        IImageFileDialogs imageDialogs,
        IProtectedDocumentEditor protectedEditor,
        IOfficeExportPipeline officeExport,
        IEditableCopyPreparer copiaEditavel,
        IPageTriageService? triagem = null,
        IUserDialogs? dialogs = null,
        SessionRecoveryStore? sessionRecovery = null,
        IPdfPrintService? printService = null,
        DocumentHistory? history = null,
        PageClipboardStore? clipboard = null)
    {
        ArgumentNullException.ThrowIfNull(documentService);
        ArgumentNullException.ThrowIfNull(fileDialog);
        ArgumentNullException.ThrowIfNull(imageDialogs);
        ArgumentNullException.ThrowIfNull(copiaEditavel);
        ArgumentNullException.ThrowIfNull(protectedEditor);
        ArgumentNullException.ThrowIfNull(officeExport);

        _documentService = documentService;
        _fileDialog = fileDialog;
        _dialogs = dialogs ?? new UserDialogs();
        _imageDialogs = imageDialogs;
        _protectedEditor = protectedEditor;
        History = history;
        var preferences = history?.Read();
        _recoverySeconds = preferences?.RecoverySeconds ?? DocumentHistory.DefaultRecoverySeconds;
        ShowPageShadows = preferences?.ShowPageShadows ?? true;
        _gridSettings = preferences?.GridSettings ?? new();
        _spelling = preferences?.Spelling ?? new();
        SearchDefaults = SearchPreferences.Read(preferences?.SearchOptions);
        MeasuringDefaults = preferences?.Measuring ?? new();
        _offerSanitizedCopyOnClose = preferences?.OfferSanitizedCopyOnClose == true;
        _sanitizeEmailAttachment = preferences?.SanitizeEmailAttachment == true;
        if (history != null) history.DocumentPreferencesChanged += ApplyDocumentPreferences;
        _suggestFormAnswers = preferences?.SuggestFormAnswers ?? false;
        CommentStyles = new(DocumentHistory.ReadCommentStyles(preferences),history is null ? null : history.SetCommentStyle);
        _recognizeScansOnExport = preferences?.RecognizeScansOnExport ?? true;
        _singleKeyTools = preferences?.SingleKeyTools ?? false;
        _keyboardCursor = preferences?.KeyboardCursor ?? false;
        _readingColors = ReadingPreferences.Read(preferences?.ReadingOptions).Colors;
        _scanPreset = ScannerPreset.FromId(preferences?.ScanPresetId);
        _commentAuthor = !string.IsNullOrWhiteSpace(preferences?.CommentAuthor)
            ? preferences.CommentAuthor
            : !string.IsNullOrWhiteSpace(preferences?.Identity.Name)
                ? preferences.Identity.Name
                : Environment.UserName;
        _keepCommentTool = preferences?.KeepCommentTool?.ValueKind == System.Text.Json.JsonValueKind.True;
        _showConnectorLines = preferences?.ShowConnectorLines ?? true;
        _blockRiskyAttachments = preferences?.TrustBlockRiskyAttachments ?? true;
        GeneralDefaults = preferences?.General ?? new();
        UserIdentity = preferences?.Identity ?? new();
        SignatureDefaults = preferences?.Signatures ?? new();
        ProtectedViewDefaults = preferences?.ProtectedView ?? new ProtectedViewSettings().Normalize();
        ColorManagementDefaults = preferences?.ColorManagement ?? new();
        LanguageDefaults = preferences?.Language ?? new();
        PDFStudio.Core.Localization.LocalizationCatalog.SetLocale(LanguageDefaults.UiLanguage);
        _isRightToLeftUi = LanguageDefaults.IsRightToLeft;
        ConvertDefaults = preferences?.Convert ?? new();
        CatalogDefaults = preferences?.Catalog ?? new();
        _ocrLanguage = MatchOcrProfile(LanguageDefaults.DefaultOcrLanguage);
        _fullScreenDefaults = preferences?.FullScreen ?? new();
        _verifySignaturesOnOpen = SignatureDefaults.VerifyOnOpen;
        _signatureDigest = SignatureDefaults.Digest;
        _useCompatibilitySignature = SignatureDefaults.UseCompatibilityFormat;
        _signatureReason = SignatureDefaults.DefaultReason;
        _signatureLocation = SignatureDefaults.DefaultLocation;
        _signatureTimestampServerUrl = !string.IsNullOrWhiteSpace(SignatureDefaults.TimestampServerUrl)
            ? SignatureDefaults.TimestampServerUrl
            : SignatureDefaults.EffectiveTimestampUrl;
        _includeSignatureTimestamp = SignatureDefaults.IncludeTimestampOnSign;
        _signatureVerificationTimeMode = SignatureDefaults.VerificationTimeMode;
        if (!string.IsNullOrWhiteSpace(UserIdentity.Email)) _signatureContact = UserIdentity.Email;
        _officeExport = officeExport;
        _printService = printService ?? new PdfPrintService();
        _copiaEditavel = copiaEditavel;
        _sessionRecovery = sessionRecovery;
        _ownsClipboard = clipboard is null;
        _objectClipboard = clipboard ?? new PageClipboardStore();
        _objectClipboard.Changed += ClipboardChanged;

        // S27: sem servico injetado, triagem offline pura (Jev desativado).
        _triagem = triagem ?? new PageTriageService(JevOptions.Desativado);

        OpenCommand = new AsyncRelayCommand(OpenAsync, () => !IsBusy);
        ImagePaintOrderCommand = new AsyncRelayCommand<string>(ChangeImagePaintOrderAsync);
        ConvertImageColorCommand = new AsyncRelayCommand<string>(ConvertImageColorAsync);
        ZoomInCommand = new RelayCommand(() => _viewer?.ZoomIn());
        ZoomOutCommand = new RelayCommand(() => _viewer?.ZoomOut());
        FitWidthCommand = new RelayCommand(() => _viewer?.FitWidth());
        FitHeightCommand = new RelayCommand(() => _viewer?.FitHeight());
        FitPageCommand = new RelayCommand(() => _viewer?.FitPage());

        // Navegacao por teclado (S05).
        NextPageCommand = new RelayCommand(() => _viewer?.GoToNextPage());
        PreviousPageCommand = new RelayCommand(() => _viewer?.GoToPreviousPage());
        FirstPageCommand = new RelayCommand(() => _viewer?.GoToFirstPage());
        LastPageCommand = new RelayCommand(() => _viewer?.GoToLastPage());
        GoToPageCommand = new RelayCommand(GoToTargetPage);

        // Busca e selecao (S06).
        SearchCommand = new AsyncRelayCommand(SearchAsync, () => HasDocument);
        NextMatchCommand = new RelayCommand(() => _viewer?.GoToNextMatch(), () => MatchCount > 0);
        PreviousMatchCommand = new RelayCommand(() => _viewer?.GoToPreviousMatch(), () => MatchCount > 0);
        CopyCommand = new RelayCommand(CopySelection, () => HasSelection);
        FocusSearchCommand = new RelayCommand(() => FocusSearchRequested?.Invoke(this, EventArgs.Empty));

        // CRIAR PDF (S16): abre a janela de merge em uma janela a parte. Nao
        // depende de um documento aberto — e uma operacao de producao.
        CreatePdfCommand = new RelayCommand(OpenCreatePdf);
        SplitCommand = new RelayCommand(OpenSplit);
        ProtectPdfCommand = new RelayCommand(() => OpenProtectPdf(protectMode: true));
        UnprotectPdfCommand = new RelayCommand(() => OpenProtectPdf(protectMode: false));

        // LOTE (S26): mesma razao — nao depende de documento aberto. O lote
        // existe justamente para os arquivos que o usuario nao quer abrir um a um.
        BatchCommand = new RelayCommand(OpenBatch);

        // COMPRIMIR (S24): ao contrario do lote, depende do documento aberto —
        // e o PDF que esta na tela que vai ser comprimido. E depende tambem da
        // ANALISE ter chegado: a estimativa e feita sobre o modelo, e um dialogo
        // sem ele nao teria o que mostrar. O portao e `AlvoDeCompressao`, que so
        // fica pronto quando a analise termina (ver ClassifyInBackgroundAsync).
        CompressCommand = new AsyncRelayCommand(OpenCompressionAsync, () => !IsBusy && AlvoDeCompressao is not null);
        ReduceFileSizeCommand = new AsyncRelayCommand(ReduceFileSizeAsync, () => HasDocument && CanInteract);

        // Classificacao e diagnostico (S08).
        Diagnostics = new PageDiagnosticsViewModel();
        ToggleDiagnosticsCommand = new RelayCommand(ToggleDiagnostics, () => HasDocument);

        // S20c: o painel de regiões da página escaneada. O render vem do
        // documento aberto (a sessão recusa resolução fora da grade do OCR —
        // armadilha 2) e o conversor congela o BitmapSource para a UI.
        _painelRegioes = new ScannedRegionPanelViewModel(
            _armazemS20c,
            (indice, escala) => _ocrDocumento!.RenderPage(indice, escala, CancellationToken.None),
            static bitmap => SkiaBitmapConverter.ToBitmapSource(bitmap));
        _painelRegioes.DecisionsChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasUnsavedEdits));
            NotifySessionCommands();
            ScheduleLivePreview();
        };
        _painelRegioes.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ScannedRegionPanelViewModel.Visivel))
            {
                OnPropertyChanged(nameof(IsPainelRegioesVisivel));
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                if (IsPainelRegioesVisivel)
                {
                    ActiveInspectorTabIndex = 3;
                }
            }
        };
        AbrirPainelRegioesCommand = new RelayCommand(
            () => _painelRegioes.Abrir((_viewer?.CurrentPage ?? 1) - 1),
            () => HasDocument);

        // Overlay de objetos e inspetor (S09). Esc limpa a selecao de objeto.
        // Fica aqui (e nao no controle do viewer) porque precisa funcionar
        // tambem com o foco no painel de propriedades — ao contrario do Tab, que
        // e do viewer de proposito (armadilha nº 4).
        ClearObjectSelectionCommand = new RelayCommand(
            Escape,
            () => _viewer?.CanInspectObjects == true || CompareWithAnotherPdfCommand?.CanBeCanceled == true);

        // Pilha de undo/redo (S10). Por enquanto a pilha existe vazia: a S11
        // empilha comandos de edicao conforme o usuario interage. Ctrl+Z e
        // Ctrl+Y estao ligados e vao funcionar de verdade a partir da S11.
        UndoCommand = new AsyncRelayCommand(Undo, CanUndo);
        RedoCommand = new AsyncRelayCommand(Redo, CanRedo);

        // Salvamento (S12b): grava as edicoes no PDF via IncrementalPatchWriter.
        // Habilita so quando ha edicao ainda nao gravada.
        SaveCommand = new AsyncRelayCommand(async () => { await SaveAsync(); }, () => !IsBusy && (HasUnsavedEdits || _publishedRevision is not null));
        SaveAsCommand = new AsyncRelayCommand(SaveAsAsync, () => !IsBusy && HasDocument && !IsReadOnlyDocument);

        // Fase 6: exportacao Office. Depende do documento aberto (o PDF que
        // esta na tela e o que vai ser lido do disco), e nao da analise ter
        // chegado: o pipeline analisa o arquivo por conta propria, entao o item
        // de menu nao tem por que esperar a classificacao.
        // Modos de exportação Office (editável / alta fidelidade).
        ExportWordCommand = new AsyncRelayCommand(() => ExportarOfficeAsync(OfficeExportFormat.Word, PDFStudio.Layout.ExportMode.Editable), CanExportOffice);
        ExportWordFidelityCommand = new AsyncRelayCommand(() => ExportarOfficeAsync(OfficeExportFormat.Word, PDFStudio.Layout.ExportMode.Fidelity), CanExportOffice);
        ExportExcelCommand = new AsyncRelayCommand(
            () => ExportarOfficeAsync(OfficeExportFormat.Excel), CanExportOffice);
        // PowerPoint com opções de fidelidade ou editável.
        ExportPowerPointCommand = new AsyncRelayCommand(() => ExportarOfficeAsync(OfficeExportFormat.PowerPoint, PDFStudio.Layout.ExportMode.Fidelity), CanExportOffice);
        ExportPowerPointEditableCommand = new AsyncRelayCommand(() => ExportarOfficeAsync(OfficeExportFormat.PowerPoint, PDFStudio.Layout.ExportMode.Editable), CanExportOffice);

        // S20b: o OCR da pagina. CanExecute consulta o QUE FOI MEDIDO na
        // abertura (armadilha 2): sem modelos, o item fica desabilitado e o
        // tooltip diz onde se procurou — o item não some.
        OcrPageCommand = new AsyncRelayCommand(
            () => OcrPaginaAtualAsync(),
            () => _ocrDisponibilidade is { Disponivel: true }
                && !IsOcrEmAndamento && CanInteract
                && _viewer is not null);
        ConvertScannedPageCommand = new AsyncRelayCommand(ConvertScannedPageAsync, () => CanInteract && HasDocument);
        OcrCancelCommand = new RelayCommand(
            () => _ocrCancellation?.Cancel(),
            () => IsOcrEmAndamento);

        // O motor do OCR vive enquanto a janela viver (armadilha 4 da S20b):
        // um Lazy por aplicativo, com o valor construido FORA da thread de UI
        // (a primeira pagina reconhecida o dispara dentro do Task.Run). A
        // fabrica le a disponibilidade da abertura corrente.
        _ocrMotor = new Lazy<IOcrEngine>(
            CriarMotorOcr,
            System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

        PrintCommand = new AsyncRelayCommand(PrintCurrentDocumentAsync, () => HasDocument && _ocrDocumento is not null && !IsBusy);
        ToggleCommandPaletteCommand = new RelayCommand(ToggleCommandPalette);
        CloseCommandPaletteCommand = new RelayCommand(() => IsCommandPaletteOpen = false);
        ExecuteCommandPaletteItemCommand = new RelayCommand<CommandPaletteItem?>(ExecuteCommandPaletteItem);
        OpenNewTabCommand = new AsyncRelayCommand(OpenNewTabFromDialogAsync, () => !IsBusy);
        SelectTabCommand = new RelayCommand<DocumentTabItem?>(SelectTab, tab => tab is not null && !IsBusy);
        CloseTabCommand = new AsyncRelayCommand<DocumentTabItem?>(CloseTabAsync, tab => tab is not null && !IsBusy);
        CloseAllTabsCommand = new AsyncRelayCommand(CloseAllTabsAsync, () => HasDocument && !IsBusy);
        ReloadFileCommand = new AsyncRelayCommand(ReloadFileAsync, () => HasDocument && !IsBusy);
        ToggleSplitViewCommand = new AsyncRelayCommand(ToggleSplitViewAsync, () => HasDocument && !IsBusy);
        ToggleLeftRailCommand = new RelayCommand(() => IsLeftRailExpanded = !IsLeftRailExpanded);
        ToggleDarkModeCommand = new RelayCommand(ToggleDarkMode);
        ToggleSmartPageInvertCommand = new RelayCommand(ToggleSmartPageInvert);

        ShowHomeViewCommand = new RelayCommand(() => ActiveShellView = "Inicio");
        ShowToolsCenterCommand = new RelayCommand(() => ActiveShellView = "Ferramentas");
        ShowDocumentViewCommand = new RelayCommand(() => ActiveShellView = "Documento", () => HasDocument);
        SelectLeftRailTabCommand = new RelayCommand<object?>(SelectLeftRailTab);
        OpenInspectorTabCommand = new RelayCommand<string?>(OpenInspectorTab, _ => HasDocument);

        AddBookmarkCommand = new RelayCommand(AddCurrentPageBookmark, () => CanInteract && HasDocument && !IsReadOnlyDocument);
        RemoveBookmarkCommand = new RelayCommand<PdfBookmarkNode?>(RemoveBookmark, b => b is not null && CanInteract && HasDocument);
        NavigateToBookmarkCommand = new RelayCommand<PdfBookmarkNode?>(NavigateToBookmark, b => b is not null && HasDocument);

        AddHighlightCommand = new RelayCommand(AddHighlightAnnotation, () => HasDocument);
        AddUnderlineCommand = new RelayCommand(AddUnderlineAnnotation, () => HasDocument);
        AddStrikeOutCommand = new RelayCommand(AddStrikeOutAnnotation, () => HasDocument);
        AddStickyNoteCommand = new RelayCommand(AddStickyNoteAnnotation, () => HasDocument);
        AddFreeTextCommand = new RelayCommand(AddFreeTextAnnotation, () => HasDocument);
        AddStampCommand = new RelayCommand<string?>(AddStampAnnotation, _ => HasDocument);
        AddImageCommentCommand = new AsyncRelayCommand(AddImageCommentAsync, () => HasDocument);
        AddRectangleAnnotationCommand = new RelayCommand(AddRectangleAnnotation, () => HasDocument);
        RemoveAnnotationCommand = new RelayCommand<PdfAnnotationItem?>(RemoveAnnotationItem, a => a is not null && HasDocument);
        RememberCommentStyleCommand = new RelayCommand<PdfAnnotationItem?>(item =>
        {
            if (item is null) return;
            StatusText = CommentStyles.Set(item.Kind,CommentToolStyle.From(item),true)
                ? $"Aparência padrão guardada para {item.DisplayType.ToLowerInvariant()}."
                : "Não foi possível guardar a aparência da anotação.";
        },CommentToolStyle.Supports);

        ApplyHeaderFooterCommand = new AsyncRelayCommand(ApplyHeaderFooterAsync, () => HasDocument);
        ApplyWatermarkCommand = new RelayCommand(ApplyWatermark, () => HasDocument);
        ApplyBatesNumberingCommand = new RelayCommand(ApplyBatesNumbering, () => HasDocument);
        RemoveBatesNumberingCommand = new AsyncRelayCommand(RemoveBatesNumberingAsync, () => CanInteract && HasDocument);
        ApplyCropCurrentPageCommand = new RelayCommand(ApplyCropCurrentPage, () => HasDocument);
        RemoveWhiteMarginsCommand = new AsyncRelayCommand(RemoveWhiteMarginsAsync, () => CanInteract && HasDocument);
        ResetCropCurrentPageCommand = new RelayCommand(ResetCropCurrentPage, () => HasDocument);

        PrepareFormCommand = new RelayCommand(PrepareFormOnDocument, () => HasDocument);
        AddTextFormFieldCommand = new RelayCommand(() => AddWritableField(PdfFormFieldKind.TextField), () => HasDocument);
        AddRichFormFieldCommand = new RelayCommand(() => AddWritableField(PdfFormFieldKind.TextField, rich: true), () => HasDocument);
        AddSignatureFormFieldCommand = new RelayCommand(() => AddWritableField(PdfFormFieldKind.SignatureField), () => HasDocument);
        AddCheckBoxFormFieldCommand = new RelayCommand(AddCheckBoxFormField, () => HasDocument);
        AddFormButtonCommand = new RelayCommand<string>(action => AddFormButton(action), action => HasDocument && action is not null);
        UpdateSelectedFormFieldCommand = new RelayCommand(UpdateSelectedFormField,
            () => SelectedFormField?.CanFill == true && Viewer?.ObjectProvider is not null);
        FlattenFormsCommand = new RelayCommand(FlattenAllForms, () => FormFields.Any(f => f.CanChangeWidget) && HasDocument);
        ResetFormsCommand = new RelayCommand(() => Viewer?.ResetFormFields(), () => HasDocument && FormFields.Any(f => f.CanFill && !f.IsActionButton));
        FillSignSignatureCommand = new RelayCommand(AddFillSignSignature, () => HasDocument);
        FillSignCheckCommand = new RelayCommand(AddFillSignCheck, () => HasDocument);
        FillSignCrossCommand = new RelayCommand(AddFillSignCross, () => HasDocument);

        RedactSensitiveDataCommand = new RelayCommand(ApplyTrueRedactionOnDocument, () => HasDocument && !IsBusy);
        SignWithPfxCommand = new AsyncRelayCommand(SignWithPfxAsync, () => HasDocument && !IsBusy && !IsReadOnlyDocument);
        ClearSelectedSignatureCommand = new AsyncRelayCommand(ClearSelectedSignatureAsync, () => CanInteract && !IsReadOnlyDocument && CanClearSelectedSignature);
        ClearAllSignaturesCommand = new AsyncRelayCommand(ClearAllSignaturesAsync, () => CanInteract && !IsReadOnlyDocument && CanClearAnySignature);
        VerifyDigitalSignaturesCommand = new AsyncRelayCommand(VerifyDigitalSignaturesOnDocument, () => HasDocument && !IsBusy);
        CompareWithAnotherPdfCommand = new AsyncRelayCommand(CompareWithAnotherPdfAsync, () => HasDocument && !IsBusy);
        CancelComparisonCommand = CompareWithAnotherPdfCommand.CreateCancelCommand();
        CompareWithAnotherPdfCommand.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IAsyncRelayCommand.CanBeCanceled)) ClearObjectSelectionCommand.NotifyCanExecuteChanged();
        };
        ExportPrintCopyCommand = new AsyncRelayCommand(ExportPrintCopyAsync, () => HasDocument && !IsBusy);
        ExportSeparationsCommand = new AsyncRelayCommand(ExportSeparationsAsync, () => HasDocument && !IsBusy);
        AuditRedactionsCommand = new AsyncRelayCommand(AuditRedactionsAsync, () => HasDocument && !IsBusy);
        ValidatePdfAComplianceCommand = new AsyncRelayCommand(ValidatePdfAOnDocumentAsync, () => HasDocument && !IsBusy);
        InspectDeclaredStandardsCommand = new AsyncRelayCommand(InspectDeclaredStandardsAsync, () => HasDocument && !IsBusy);
        ConvertToPdfAComplianceCommand = new AsyncRelayCommand(ConvertToPdfA2bAsync, () => HasDocument && !IsBusy);

        RunActionWizardCommand = new AsyncRelayCommand(RunSelectedActionWizardAsync, () => HasDocument && !IsBusy);
        GenerateLocalSummaryCommand = new RelayCommand(GenerateLocalSummary, () => HasDocument);
        NavigateToCitationCommand = new RelayCommand<DocumentCitation?>(NavigateToCitation, c => c is not null && HasDocument);

        ApplyCustomIconCommand = new RelayCommand(ApplyCustomIcon);
        ExportCustomIconCommand = new RelayCommand(ExportCustomIcon);
        RunQuickInstallerCommand = new AsyncRelayCommand(RunQuickInstallerAsync, () => !IsBusy);
        CloseRightInspectorCommand = new RelayCommand(CloseRightInspector);

        _allPaletteItems = BuildCommandPaletteItems();
        _filteredPaletteItems = CommandPaletteFilter.Filter(_allPaletteItems, null);
    }

    /// <summary>
    /// Ctrl+F. O viewModel nao toca em controles: ele avisa e a janela foca.
    /// </summary>
    public event EventHandler? FocusSearchRequested;
    public event EventHandler? FocusFormValueRequested;
    public event Action<string, string, string, DocumentCompareReport>? ComparisonReady;

    /// <summary>
    /// S16: pede a janela para abrir a tela CRIAR PDF. A janela e quem conhece
    /// o DI (resolve o <c>CreatePdfWindow</c>); o view-model so avisa.
    /// </summary>
    public event EventHandler? OpenCreatePdfRequested;

    /// <summary>
    /// S26: pede a janela para abrir a tela LOTE. Mesmo padrão do Criar PDF — o
    /// view-model não conhece o DI; quem resolve o <c>BatchWindow</c> é a
    /// <see cref="MainWindow"/>.
    /// </summary>
    public event EventHandler? OpenBatchRequested;

    /// <summary>
    /// S24: pede a janela para abrir o diálogo de compressão. Mesmo padrão do
    /// Criar PDF e do Lote — o view-model não conhece o DI; quem resolve o
    /// <c>CompressionWindow</c> é a <see cref="MainWindow"/>.
    /// </summary>
    public event EventHandler? OpenCompressionRequested;
    public event EventHandler? OpenSplitRequested;
    public event EventHandler<bool>? OpenProtectPdfRequested;

    // --------------------------------------------------------- S12b: salvar ----

    /// <summary>
    /// Grava as edicoes no proprio arquivo (sobrescrita incremental) e reabre o
    /// documento. A reabertura reanalisa o arquivo gravado: os offsets do
    /// content stream mudam a cada gravacao, e so com o modelo novo o proximo
    /// Save usaria os <see cref="TextObject.OperatorRange"/> certos — sem isso,
    /// um segundo Save corromperia o arquivo (armadilha do save encadeado).
    /// </summary>
    private async Task<bool> SaveAsync()
    {
        if (_viewer is null || IsBusy || IsReadOnlyDocument)
        {
            return false;
        }

        if (_publishedRevision is not null) return await RetryPublishedOpenAsync();

        if (!_viewer.CommitPendingText())
        {
            StatusText = _viewer.EditMessage ?? "Revise o texto antes de salvar.";
            return false;
        }
        if (!TryGetEditPlans(_viewer, out var plans)) return false;
        var overlayPages = _viewer.GetOverlayPages();
        var hasPageWork = _pages is not null && _pages.HasChanges;
        var hasOverlayOrOutlineWork = overlayPages.Count > 0 || HasBookmarkEdits;
        var temCamadasOcr = _viewer.HasPendingScannedLayers;
        if (plans.Count == 0 && !hasPageWork && !hasOverlayOrOutlineWork && !temCamadasOcr && !_armazemS20c.TemDecisoes && !(_session?.IsDirtyRelativeToDisk == true))
        {
            StatusText = "Nenhuma edicao aplicavel para salvar";
            return false;
        }

        // S25: assinatura primeiro — o aviso precisa aparecer ANTES de gravar.
        if (!ConfirmarPerdaDeAssinatura())
        {
            return false;
        }

        var saveSourcePath = _session?.ActiveBaselinePath ?? _viewer.SourcePath;
        var target = ChooseSaveDestination(HasRedactions(overlayPages));
        return !string.IsNullOrEmpty(target) && await WriteAndReloadAsync(saveSourcePath, target, plans);
    }

    private static bool HasRedactions(IReadOnlyList<PageModel> pages) =>
        pages.Any(p => p.Annotations.Any(a => a.Kind == PdfAnnotationKind.Redaction));

    private string? ChooseSaveDestination(bool redacted, bool saveAs = false)
    {
        if (redacted) return ChooseRedactedCopy();
        var path = _viewer!.FilePath;
        return saveAs || EditableCopyPreparer.EhCopiaTemporaria(path) ? _fileDialog.SavePdfAs(SuggestSavePath()) : path;
    }

    private string? ChooseRedactedCopy() => _fileDialog.SavePdfAs(SuggestCopyPath("-com-tarjas"));

    private string SuggestCopyPath(string suffix)
    {
        var source = SuggestSavePath();
        return Path.Combine(Path.GetDirectoryName(source)!, Path.GetFileNameWithoutExtension(source) + suffix + ".pdf");
    }

    private string SuggestSavePath() => EditableCopyPreparer.SugerirCaminhoDeGravacao(_viewer!.FilePath);

    /// <summary>
    /// Fase 6: exporta o documento aberto para o formato Office escolhido.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Quem exporta e o arquivo em disco.</b> O pipeline le o PDF pelo
    /// caminho; edicao ainda nao salva nao esta nele. Como isso nao e obvio para
    /// quem acabou de editar uma regiao, a pergunta vem <b>antes</b> do dialogo
    /// de destino: gravar um DOCX que ignora o trabalho do usuario sem avisar
    /// seria trocar trabalho por silencio.
    /// </para>
    /// <para>
    /// <b>A recusa e mostrada, nao engolida.</b> O Excel sem tabela nao grava
    /// arquivo nenhum e devolve o motivo; sem esta caixa o usuario acharia que o
    /// arquivo foi para algum lugar.
    /// </para>
    /// </remarks>
    private async Task ExportarOfficeAsync(OfficeExportFormat format, PDFStudio.Layout.ExportMode? mode = null)
    {
        if (_viewer is null || IsBusy)
        {
            return;
        }

        var nome = NomeDoFormato(format);
        if (_publishedRevision is not null && !await RetryPublishedOpenAsync()) return;
        if (_viewer is not { } viewer || !viewer.CommitPendingText()) return;
        if (HasUnsavedEdits)
        {
            var choice = _dialogs.Show("Deseja salvar o PDF antes de exportar?\n\nSim salva o PDF e exporta. Não exporta a edição atual e mantém o PDF aberto com as alterações.",
                "Exportar documento", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (choice != MessageBoxResult.No && (choice != MessageBoxResult.Yes || !await SaveAsync() || _publishedRevision is not null)) return;
            viewer = _viewer!;
        }
        var origem = viewer.SourcePath;
        string? temporary = null;

        var destino = _fileDialog.SaveOfficeAs(format, _viewer.FilePath);
        if (string.IsNullOrEmpty(destino))
        {
            return;
        }
        if (Tabs.Any(tab => tab.FilePath != null && DocumentHistory.Same(Path.GetFullPath(destino), tab.FilePath)))
        {
            _dialogs.Show("Escolha um destino diferente dos PDFs abertos no editor.", "Exportar documento");
            return;
        }

        IsBusy = true;
        StatusText = $"Exportando para {nome}...";

        try
        {
            if (HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
                origem = temporary;
            }
            // Fora da thread da interface: a analise e a gravacao levam segundos
            // num documento grande, e o pipeline nao toca em nada da tela.
            var exportMode = mode ?? (format == OfficeExportFormat.Word ? PDFStudio.Layout.ExportMode.Editable : (PDFStudio.Layout.ExportMode?)null);
            string? ocrWarning = null;
            var resultado = await ExportWithOcrAsync(origem, Enumerable.Range(1, CurrentRevisionPageCount).ToArray(),
                format == OfficeExportFormat.Excel || exportMode == PDFStudio.Layout.ExportMode.Editable,
                (path, ct) => Task.Run(() => _officeExport.Export(path, format, destino, exportMode, ct), ct), default, message => ocrWarning = message);

            if (!resultado.Success)
            {
                StatusText = $"Exportacao para {nome} recusada";
                _dialogs.Show(
                    $"Nada foi gravado.\n\n{resultado.Refusal ?? "o motor nao produziu arquivo"}",
                    "PDF Studio Local",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var arquivo = Path.GetFileName(resultado.OutputPath);
            StatusText = resultado.FidelityPageCount > 0
                ? $"Exportado para {nome}: {arquivo} ({resultado.FidelityPageCount} pagina(s) como imagem)"
                : $"Exportado para {nome}: {arquivo}";

            // Aviso so quando ha o que avisar: uma caixa de sucesso em toda
            // exportacao viraria ruido e seria fechada sem leitura.
            if (ocrWarning != null) resultado = resultado with { Warnings = [.. resultado.Warnings, ocrWarning] };
            if (resultado.Warnings.Count > 0)
            {
                _dialogs.Show(
                    $"Arquivo gravado: {resultado.OutputPath}\n\nAvisos do motor:\n\n" +
                    string.Join("\n", resultado.Warnings),
                    "PDF Studio Local",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException) { StatusText = $"Exportação para {nome} cancelada."; }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao exportar {Arquivo} para {Formato}.", origem, nome);
            StatusText = $"Falha ao exportar para {nome}";
            _dialogs.Show(
                $"Nao foi possivel exportar para {nome}:\n\n{ex.Message}",
                "PDF Studio Local",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            DiscardRevision(temporary);
            IsBusy = false;
        }
    }

    /// <summary>Como o formato se chama para quem esta lendo a tela.</summary>
    private static string NomeDoFormato(OfficeExportFormat format) => format switch
    {
        OfficeExportFormat.Word => "Word",
        OfficeExportFormat.Excel => "Excel",
        OfficeExportFormat.PowerPoint => "PowerPoint",
        _ => "Office",
    };

    /// <summary>Grava as edicoes em um novo arquivo e reabre-o.</summary>
    private async Task SaveAsAsync()
    {
        if (_viewer is null || IsBusy || IsReadOnlyDocument)
        {
            return;
        }

        if (_publishedRevision is not null) { await RetryPublishedOpenAsync(); return; }

        if (!_viewer.CommitPendingText())
        {
            StatusText = _viewer.EditMessage ?? "Revise o texto antes de salvar.";
            return;
        }
        if (!TryGetEditPlans(_viewer, out var plans)) return;
        var target = ChooseSaveDestination(HasRedactions(_viewer.GetOverlayPages()), saveAs: true);
        if (string.IsNullOrEmpty(target))
        {
            return;
        }

        // S25: o mesmo portao do "Salvar": assinatura se perde gravando em
        // qualquer lugar, inclusive em arquivo novo.
        if (!ConfirmarPerdaDeAssinatura())
        {
            return;
        }

        var saveSourcePath = _session?.ActiveBaselinePath ?? _viewer.SourcePath;
        await WriteAndReloadAsync(saveSourcePath, target, plans);
    }

    // ------------------------------------------------ S20b: OCR da pagina ----

    /// <summary>
    /// Constroi o motor UMA vez, fora da thread de UI. So e chamada dentro do
    /// Task.Run do fluxo do OCR (o Lazy dispara aqui, nao no clique).
    /// </summary>
    internal OcrPage RecognizePublishedPixels(SkiaSharp.SKBitmap bitmap, int page, CancellationToken token) =>
        (_ocrMotor?.Value ?? throw new InvalidOperationException("OCR local indisponível.")).Recognize(bitmap, page, ct: token);

    private IOcrEngine CriarMotorOcr()
    {
        var disponibilidade = _ocrDisponibilidade
            ?? throw new InvalidOperationException("a disponibilidade do OCR ainda nao foi medida.");
        if (!disponibilidade.Disponivel || disponibilidade.Modelos is null)
        {
            throw new InvalidOperationException(disponibilidade.Motivo);
        }

        return new RapidOcrEngine(disponibilidade.Modelos.ForLanguage(_ocrLanguage), new OcrEngineOptions
        {
            IntraOpThreads = Math.Min(4, Environment.ProcessorCount),
            InterOpThreads = 1,
        });
    }

    /// <summary>
    /// Reconhece uma página de imagem na primeira vez em que o usuário tenta editá-la.
    /// </summary>
    private void PrepareScannedPageForEditing()
    {
        if (_viewer is not { IsEditMode: true } viewer || _openReport == null || !CanInteract || IsOcrEmAndamento) return;
        int index = viewer.CurrentPage - 1;
        if ((uint)index >= (uint)_openReport.Classifications.Count || _openReport.Classifications[index].Kind != PageKind.Scanned ||
            _armazemS20c.Estado(index) != null || viewer.ObjectProvider?.GetPageModel(index) is not { } model ||
            (model.TextObjects.Count > 0 ? !SavedScannedPage.HasOwnedLayer(model) : !OcrPageCommand.CanExecute(null)) ||
            !_autoRecognized.GetOrCreateValue(viewer).Add(index)) return;
        ScannedPagePreparation = OcrPaginaAtualAsync(prepareForEditing: true);
    }

    private async Task OcrPaginaAtualAsync(bool prepareForEditing = false)
    {
        if (_viewer is null || _ocrMotor is null || _ocrDocumento is null)
        {
            return;
        }

        var pagina = _viewer.CurrentPage - 1;
        if (_armazemS20c.Estado(pagina) is { Decisoes.Count: > 0 })
        {
            await RecognizeEditedScanAsync(pagina);
            return;
        }
        var classificacao = _openReport is not null
            && pagina >= 0 && pagina < _openReport.Classifications.Count
                ? _openReport.Classifications[pagina]
                : null;

        // Portao barato ANTES de qualquer thread: sem classificacao (a S08
        // ainda roda em pano de fundo) a recusa e de tela, sem traceback.
        if (classificacao is null)
        {
            StatusText = "OCR: a classificacao da pagina ainda nao chegou; tente de novo em instantes.";
            return;
        }

        var pageModel = _viewer.ObjectProvider?.GetPageModel(pagina);
        if (pageModel is null)
        {
            StatusText = $"OCR: nao foi possivel obter o modelo da pagina {pagina}.";
            return;
        }

        // T7: o perfil corrente do painel da S18 e o pre-processamento do
        // reconhecimento. A entrada propria (menu/atalho) abre o painel para
        // escolher o perfil — aqui o OCR roda com o que ja esta escolhido.
        var documento = _ocrDocumento;
        var disponibilidade = _ocrDisponibilidade!;
        var motor = _ocrMotor;
        var preprocessamento = _ocrPreprocessamento;

        var cancelamento = new CancellationTokenSource();
        _ocrCancellation = cancelamento;
        OnPropertyChanged(nameof(IsOcrEmAndamento));
        OcrPageCommand.NotifyCanExecuteChanged();
        OcrCancelCommand.NotifyCanExecuteChanged();

        // T4 (armadilha 5): progresso SINCRONO. Progress<T> posta pela thread
        // pool e chega fora de ordem (medido na S19); este IProgress roda na
        // thread que chama — dentro do Task.Run — e a barra nunca anda para tras.
        var progresso = new ProgressoSincono(fase => OcrProgresso = fase);

        try
        {
            IsBusy = true;
            var resultado = await Task.Run(() =>
            {
                bool restore = prepareForEditing && SavedScannedPage.HasOwnedLayer(pageModel);
                var saida = restore ? SavedScannedPage.Restore(pageModel, classificacao) : null;
                if (saida == null)
                {
                    if (disponibilidade is not { Disponivel: true })
                        return new PageOcrOutcome(false, "Os modelos de OCR são necessários para localizar as linhas nesta página.");
                    progresso.Report($"OCR: reconhecendo a página com os modelos em {disponibilidade.Caminho}.");
                    saida = new PageOcrService(motor.Value, preprocessamento).Executar(pageModel, classificacao,
                        (escala, ct) => documento.RenderPage(pagina, escala, ct), cancelamento.Token);
                    if (restore && saida.Ok)
                        saida = SavedScannedPage.Restore(pageModel, classificacao, saida.Ocr) ??
                            new PageOcrOutcome(false, "A geometria da imagem mudou. Use Reconhecer página para gerar uma nova camada de texto.");
                }
                if (saida.Ocr is { } recognized && saida.Ok)
                {
                    var size = documento.GetPageSize(pagina);
                    saida = saida with { Camada = SearchableTextLayerBuilder.FromOcr(recognized, size.Width, size.Height)
                        with { DisplayToPage = documento.DisplayToPage(pagina) } };
                }
                progresso.Report("OCR: concluido.");
                return saida;
            }, cancelamento.Token).ConfigureAwait(true);

            cancelamento.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_ocrDocumento, documento) || _viewer == null) return;
            if (!resultado.Ok)
            {
                // T6: recusa com motivo na tela — o mesmo Motivo que os testes
                // assertam no motor. Nada foi gravado; o arquivo nao e tocado.
                StatusText = $"OCR: {resultado.Motivo}";
                return;
            }

            // T5: a camada vai para o armazem do viewer; e o PROXIMO Salvar que
            // a grava — na mesma janela de gravacao do texto e das paginas.
            if (!prepareForEditing) _viewer.SetPendingScannedLayer(resultado.Camada!);

            // S20c (tarefa 1): o armazem unificado registra o par INTEIRO - o
            // OcrPage nao morre mais no outcome (R2 da revisao da S20b). O
            // render para as decisoes futuras sai do documento aberto, na
            // MESMA escala guardada (armadilha 2). A camada do viewer e a
            // MESMA instancia registrada aqui - uma fonte, dois leitores.
            var pageModelS20c = _viewer.ObjectProvider?.GetPageModel(pagina);
            var (larguraPt, alturaPt) = S20cDimensoes(pageModelS20c);
            var sharedCountS20c = 1;
            if (pageModelS20c is not null && resultado.Ocr is not null)
            {
                var imagemS20c = pageModelS20c.ImageObjects.FirstOrDefault(
                    i => i.WidthInSamples == resultado.Ocr.BitmapWidth)
                    ?? pageModelS20c.ImageObjects.FirstOrDefault();
                if (imagemS20c is not null)
                {
                    // A assinatura real leva TODAS as paginas do documento + a imagem.
                    var paginasS20c = new List<PageModel>();
                    for (var i = 0; i < _ocrDocumento!.PageCount; i++)
                    {
                        var pmS20c = _viewer.ObjectProvider?.GetPageModel(i);
                        if (pmS20c is not null)
                        {
                            paginasS20c.Add(pmS20c);
                        }
                    }

                    sharedCountS20c = EditPlanBuilder.SharedReferenceCount(paginasS20c, imagemS20c);
                }
            }

            _armazemS20c.Registrar(
                resultado.Ocr!,
                resultado.Plano!,
                resultado.Camada!,
                larguraPt,
                alturaPt,
                sharedCountS20c);

            // S20c: o painel de regiões lê o armazém — se estiver aberto sobre
            // esta página, reabre com o plano novo (o re-OCR substitui: as
            // decisões antigas foram descartadas com o registro novo).
            if (_viewer.CurrentPage - 1 == pagina) _painelRegioes.Abrir(pagina);

            OnPropertyChanged(nameof(HasUnsavedEdits));
            SaveCommand.NotifyCanExecuteChanged();
            SaveAsCommand.NotifyCanExecuteChanged();
            StatusText = prepareForEditing
                ? "Arraste uma linha para movê-la ou dê dois cliques para editar o texto."
                : $"OCR: {resultado.Motivo} Pressione Ctrl+S para gravar a camada pesquisável.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "OCR: cancelado.";
        }
        catch (InvalidOperationException ex)
        {
            Log.Warning(ex, "OCR indisponivel ao executar.");
            StatusText = $"OCR: {ex.Message}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha no OCR da pagina {Pagina}.", pagina);
            StatusText = $"OCR: falhou — {ex.Message}";
        }
        finally
        {
            cancelamento.Dispose();
            if (ReferenceEquals(_ocrCancellation, cancelamento))
            {
                _ocrCancellation = null;
                OnPropertyChanged(nameof(IsOcrEmAndamento));
            }
            IsBusy = false;
            OcrProgresso = string.Empty;
            if (_viewer?.HasPendingScannedLayers == true) ScheduleLivePreview();
            OcrPageCommand.NotifyCanExecuteChanged();
            OcrCancelCommand.NotifyCanExecuteChanged();
            if (prepareForEditing && ReferenceEquals(_ocrDocumento, documento) &&
                _viewer?.CurrentPage != pagina + 1 && !cancelamento.IsCancellationRequested)
                PrepareScannedPageForEditing();
        }
    }

    /// <summary>
    /// T7: recebe o perfil escolhido no painel da S18 (a janela chama ao
    /// fechar). <c>null</c> = rodar na imagem como esta.
    /// </summary>
    internal Task ConfigureOcrPreprocessingAsync(Func<OpenCvSharp.Mat, PreprocessProfile, PreprocessProfile?> choose) =>
        WithCurrentRevisionAsync("Pré-processamento da página", async (path, viewer) =>
        {
            int page = SelectedPagePosition();
            using var source = await Task.Run(() =>
            {
                using var pdf = new PdfiumDocumentService().Open(path);
                var size = pdf.GetPageSize(page);
                double scale = Math.Min(2, 1600 / Math.Max(size.Width, size.Height));
                using var pixels = pdf.RenderPage(page, scale);
                return SkiaBitmapBridge.ToMat(pixels);
            });
            if (ReferenceEquals(viewer, _viewer) && choose(source, _ocrPreprocessamento?.Profile ?? PreprocessProfile.Original) is { } profile)
                _ocrPreprocessamento = profile == PreprocessProfile.Original ? null : PreprocessOptions.FromProfile(profile);
        });

    /// <summary>
    /// IProgress que executa o delegado NA THREAD QUE CHAMA. O padrao que a
    /// S19 mediu: <see cref="Progress{T}"/> posta pela thread pool e as fases
    /// chegam fora de ordem; aqui a ordem e a do codigo.
    /// </summary>
    private sealed class ProgressoSincono(Action<string> destino) : IProgress<string>
    {
        public void Report(string value) => destino(value);
    }

    /// <summary>
    /// Aplica os planos (incremental update) e reabre o arquivo gravado. Nunca
    /// corrompe: erros de gravacao sao capturados e mostrados, sem derrubar a
    /// janela.
    /// </summary>
    /// <summary>
    /// S20c: dimensoes pt da pagina (a mesma fonte que a S20b usou para a
    /// camada: PageModel.WidthPt/HeightPt). Pagina ausente devolve zero — o
    /// registro do armazem recusa.
    /// </summary>
    private static (double largura, double altura) S20cDimensoes(PageModel? pagina) =>
        pagina is null ? (0, 0) : (pagina.WidthPt, pagina.HeightPt);

    private IReadOnlyList<ScannedEditPatch>? PrepareScannedPatches()
    {
        var camadas = _viewer?.GetPendingScannedLayers() ?? [];
        var patchesS20c = _ocrDocumento is not null
            ? _armazemS20c.MontarPatches((indice, escala) => _ocrDocumento.RenderPage(indice, escala, CancellationToken.None))
            : [];

        // S20c (pendência 2): a contagem de desenhos é medida no registro e
        // propagada no patch (AllowShared falso por padrão) — se alguma
        // região editada cai num XObject desenhado mais de uma vez, gravar
        // mudaria TODAS as páginas que o compartilham. Mesma invariante do
        // portão do writer (IncrementalPatchWriter, confirmação S14b):
        // recusar primeiro, prosseguir só com confirmação explícita.
        if (patchesS20c.Any(p => p.SharedReferenceCount > 1 && !p.AllowShared))
        {
            var answer = EscolherAlcanceDaEdicao(patchesS20c);
            if (answer == MessageBoxResult.Cancel) return null;
            patchesS20c = patchesS20c.Select(p => p with
                { IsolateImage = answer == MessageBoxResult.No, AllowShared = answer == MessageBoxResult.Yes }).ToArray();
        }

        return MergeScannedPatches(camadas, patchesS20c);
    }

    private static IReadOnlyList<ScannedEditPatch> MergeScannedPatches(IReadOnlyList<SearchablePageText> layers, IReadOnlyList<ScannedEditPatch> patches)
    {
        var changed = patches.Select(p => p.PageIndex).ToHashSet();
        return layers.Where(c => !changed.Contains(c.PageIndex))
            .Select(c => new ScannedEditPatch(c.PageIndex, [], c.Lines) { DisplayToPage = c.DisplayToPage })
            .Concat(patches).ToArray();
    }

    private async Task<bool> WriteAndReloadAsync(
        string sourcePath, string outputPath, IReadOnlyList<TextEditPlan> plans, Action<string>? transformRevision = null)
    {
        string? recovery = null;
        FileStream? recoveryProtection = null;
        try
        {
            CancelLivePreview();
            LastSaveOutcome = SaveOutcome.NotPublished;
            IsBusy = true;
            StatusText = $"Salvando {Path.GetFileName(outputPath)}...";

            // A gravacao e sincrona e mexe no arquivo que o PDFium tem aberto;
            // roda fora da UI para nao travar o despacho.
            // S15: texto/imagem e paginas vao na MESMA atualizacao incremental.
            var pages = _pages;

            // S20b (T5): a camada pesquisavel do OCR entra no MESMO salvamento,
            // num update proprio e encadeado DEPOIS do principal — via
            // ApplyScannedEdit com patch SO-DE-CAMADA (Images vazio), o caminho
            // que SUBSTITUI a camada anterior pela marca LayerMarker. O
            // ApplySearchableLayer (S19) so ANEXA: re-OCR gravaria o texto
            // duplicado — medido na evidencia da S20b (131 -> 262 chars).
            var listaS20c = PrepareScannedPatches();
            if (listaS20c is null) return false;
            var recoveryDirectory = Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "published");
            Directory.CreateDirectory(recoveryDirectory);
            recovery = Path.Combine(recoveryDirectory, $"{Guid.NewGuid():N}.pdf");
            var overlayPages = _viewer?.GetOverlayPages() ?? [];
            var bookmarksSnapshot = Bookmarks.ToList();
            var writeOutlines = HasBookmarkEdits;
            var expected = string.Equals(Path.GetFullPath(outputPath), Path.GetFullPath(_viewer!.FilePath), StringComparison.OrdinalIgnoreCase)
                ? (_lastKnownDiskSha256 ?? _viewer.SourceSha256) : null;
            await Task.Run(() => new DocumentSaveTransaction().Save(
                sourcePath, outputPath, plans, pages, listaS20c,
                staged =>
                {
                    _documentService.Validate(staged);
                    File.Copy(staged, recovery);
                    recoveryProtection = new FileStream(recovery, FileMode.Open, FileAccess.Read, FileShare.Read);
                }, expected, _assinaturaConfirmada, overlayPages, bookmarksSnapshot, writeOutlines,
                RedactedPdfPublication.Rewrite, transformRevision))
                .ConfigureAwait(true);

            _publishedRevision = new PublishedRevisionState(Path.GetFullPath(outputPath), recovery, recoveryProtection!,
                PreserveHistory: !HasRedactions(overlayPages) && transformRevision is null);
            recovery = null;
            recoveryProtection = null;
            LastSaveOutcome = SaveOutcome.PublishedReopenPending;
            if (_publishedRevision.PreserveHistory) RememberPublishedAnswers(overlayPages);
            NotifySessionCommands();

            // Reabre o arquivo gravado: reanalisa (OperatorRange fresco) e o
            // bitmap passa a mostrar o texto editado. A pilha de undo e
            // reiniciada — coerente com "salvar cristaliza as edicoes".
            // S20c: salvar cristaliza - decisoes viraram bytes no arquivo.
            if (!await RetryPublishedOpenAsync())
            {
                StatusText = "Arquivo salvo. Reabertura pendente: clique Salvar para recuperar a visualização sem reaplicar edições.";
                return true;
            }

            // Selo de verificacao (S13, tarefa 5). A afirmacao e sobre a
            // ESCRITA, nao e um pixel diff por salvamento: a gravacao
            // incremental nunca reescreve o que nao foi editado (prefixo
            // byte-identico, provado nos testes da S12), e o reflow e recusado
            // quando a solucao invadiria um objeto vizinho. Ou seja, "resto
            // inalterado" e consequencia do metodo de gravacao — nao um selo
            // decorativo. A verificacao por pixels existe como teste
            // (ReflowPixelDiffTests) e roda na suíte, nao a cada salvamento.
            var reflowBlocks = 0;
            foreach (var p in plans)
            {
                if (p.Reflow is not null)
                {
                    reflowBlocks++;
                }
            }

            var seal = reflowBlocks > 0
                ? $"{reflowBlocks} bloco(s) recomposto(s)"
                : "gravacao concluida";

            StatusText = $"Salvo em {Path.GetFullPath(outputPath)} · {seal}";
            return true;
        }
        catch (DocumentConflictException ex)
        {
            StatusText = "Conflito de gravação; edições preservadas. Use Salvar como em outro arquivo ou reabra o PDF.";
            _dialogs.Show(ex.Message, "PDF Studio Local", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (NotSupportedException ex)
        {
            Log.Warning(ex, "PDF fora do MVP de gravacao: {Arquivo}", sourcePath);
            _dialogs.Show(
                $"Nao e possivel salvar este PDF:\n\n{ex.Message}",
                "PDF Studio Local",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            StatusText = transformRevision is null ? "Pronto" : $"Falha ao aplicar a ação: {ex.Message}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao salvar {Arquivo}", outputPath);
            _dialogs.Show(
                $"Falha ao salvar:\n\n{ex.Message}",
                "PDF Studio Local",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            StatusText = transformRevision is null ? "Pronto" : $"Falha ao aplicar a ação: {ex.Message}";
        }
        finally
        {
            recoveryProtection?.Dispose();
            if (recovery is not null && File.Exists(recovery)) File.Delete(recovery);
            IsBusy = false;
        }
        return false;
    }

    // ------------------------------------------------------------ comandos ----

    public IAsyncRelayCommand OpenCommand { get; }

    public IRelayCommand ZoomInCommand { get; }

    public IRelayCommand ZoomOutCommand { get; }

    public IRelayCommand FitWidthCommand { get; }
    public IRelayCommand FitHeightCommand { get; }

    public IRelayCommand FitPageCommand { get; }

    public IRelayCommand NextPageCommand { get; }

    public IRelayCommand PreviousPageCommand { get; }

    public IRelayCommand FirstPageCommand { get; }

    public IRelayCommand LastPageCommand { get; }

    public IRelayCommand GoToPageCommand { get; }

    /// <summary>Dispara a busca (Enter na caixa de busca).</summary>
    public IAsyncRelayCommand SearchCommand { get; }

    public IRelayCommand NextMatchCommand { get; }

    public IRelayCommand PreviousMatchCommand { get; }

    /// <summary>Ctrl+C: copia o texto selecionado.</summary>
    public IRelayCommand CopyCommand { get; }

    /// <summary>Ctrl+Z: desfaz o ultimo comando da pilha (S10).</summary>
    public IAsyncRelayCommand UndoCommand { get; }

    /// <summary>Ctrl+Y: refaz o ultimo comando desfeito (S10).</summary>
    public IAsyncRelayCommand RedoCommand { get; }

    /// <summary>Ctrl+S: grava as edicoes no proprio arquivo (S12b).</summary>
    public IAsyncRelayCommand SaveCommand { get; }

    /// <summary>Salva como: grava as edicoes em um novo arquivo (S12b).</summary>
    public IAsyncRelayCommand SaveAsCommand { get; }

    public IAsyncRelayCommand PrintCommand { get; }
    public IRelayCommand ToggleCommandPaletteCommand { get; }
    public IRelayCommand CloseCommandPaletteCommand { get; }
    public IRelayCommand<CommandPaletteItem?> ExecuteCommandPaletteItemCommand { get; }
    public IAsyncRelayCommand OpenNewTabCommand { get; }
    public IRelayCommand<DocumentTabItem?> SelectTabCommand { get; }
    public IAsyncRelayCommand<DocumentTabItem?> CloseTabCommand { get; }
    public IAsyncRelayCommand CloseAllTabsCommand { get; }
    public IAsyncRelayCommand ReloadFileCommand { get; }
    public IAsyncRelayCommand ToggleSplitViewCommand { get; }
    public IRelayCommand ToggleLeftRailCommand { get; }
    public IRelayCommand ToggleDarkModeCommand { get; }
    public IRelayCommand ToggleSmartPageInvertCommand { get; }

    public IRelayCommand ShowHomeViewCommand { get; }
    public IRelayCommand ShowToolsCenterCommand { get; }
    public IRelayCommand ShowDocumentViewCommand { get; }
    public IRelayCommand<object?> SelectLeftRailTabCommand { get; }
    public IRelayCommand<string?> OpenInspectorTabCommand { get; }

    public IRelayCommand AddBookmarkCommand { get; }
    public IRelayCommand<PdfBookmarkNode?> RemoveBookmarkCommand { get; }
    public IRelayCommand<PdfBookmarkNode?> NavigateToBookmarkCommand { get; }

    public IRelayCommand AddHighlightCommand { get; }
    public IRelayCommand AddUnderlineCommand { get; }
    public IRelayCommand AddStrikeOutCommand { get; }
    public IRelayCommand AddStickyNoteCommand { get; }
    public IRelayCommand AddFreeTextCommand { get; }
    public IRelayCommand<string?> AddStampCommand { get; }
    public IAsyncRelayCommand AddImageCommentCommand { get; }
    public IRelayCommand AddRectangleAnnotationCommand { get; }
    public IRelayCommand<PdfAnnotationItem?> RemoveAnnotationCommand { get; }
    public IRelayCommand<PdfAnnotationItem?> RememberCommentStyleCommand { get; }
    public CommentToolPreferences CommentStyles { get; }

    public IAsyncRelayCommand ApplyHeaderFooterCommand { get; }
    public IRelayCommand ApplyWatermarkCommand { get; }
    public IRelayCommand ApplyBatesNumberingCommand { get; }
    public IAsyncRelayCommand RemoveBatesNumberingCommand { get; }
    public IRelayCommand ApplyCropCurrentPageCommand { get; }
    public IAsyncRelayCommand RemoveWhiteMarginsCommand { get; }
    public IRelayCommand ResetCropCurrentPageCommand { get; }

    public IRelayCommand PrepareFormCommand { get; }
    public IRelayCommand AddTextFormFieldCommand { get; }
    public IRelayCommand AddRichFormFieldCommand { get; }
    public IRelayCommand AddSignatureFormFieldCommand { get; }
    public IRelayCommand AddCheckBoxFormFieldCommand { get; }
    public IRelayCommand<string> AddFormButtonCommand { get; }
    public IRelayCommand UpdateSelectedFormFieldCommand { get; }
    public IRelayCommand FlattenFormsCommand { get; }
    public IRelayCommand ResetFormsCommand { get; }
    public IRelayCommand FillSignSignatureCommand { get; }
    public IRelayCommand FillSignCheckCommand { get; }
    public IRelayCommand FillSignCrossCommand { get; }

    public IRelayCommand RedactSensitiveDataCommand { get; }
    public IAsyncRelayCommand SignWithPfxCommand { get; }
    public IAsyncRelayCommand ClearSelectedSignatureCommand { get; }
    public IAsyncRelayCommand ClearAllSignaturesCommand { get; }
    public IAsyncRelayCommand VerifyDigitalSignaturesCommand { get; }
    public IAsyncRelayCommand CompareWithAnotherPdfCommand { get; }
    public System.Windows.Input.ICommand CancelComparisonCommand { get; }
    public IReadOnlyList<string> PrintCopyFormats => PrintCopyExporter.Formats;
    private string _selectedPrintFormat = "PDF/A-2b";
    public string SelectedPrintFormat
    {
        get => _selectedPrintFormat;
        set { if (SetProperty(ref _selectedPrintFormat, value)) OnPropertyChanged(nameof(UsesOutputIntent)); }
    }
    public bool UsesOutputIntent => SelectedPrintFormat is not (PrintCopyExporter.FastWebView or PrintCopyExporter.Deterministic);
    private string _outputProfilePath = "";
    public string OutputProfilePath { get => _outputProfilePath; set => SetProperty(ref _outputProfilePath, value); }
    public string OutputConditionIdentifier { get; set; } = "";
    public string OutputCondition { get; set; } = "";
    public IAsyncRelayCommand ExportPrintCopyCommand { get; }
    public IReadOnlyList<int> PlateResolutions => ColorSeparations.Resolutions;
    public int SelectedPlateResolution { get; set; } = 300;
    public IAsyncRelayCommand ExportSeparationsCommand { get; }
    public IAsyncRelayCommand AuditRedactionsCommand { get; }
    public IAsyncRelayCommand ValidatePdfAComplianceCommand { get; }
    public IAsyncRelayCommand InspectDeclaredStandardsCommand { get; }
    public IAsyncRelayCommand ConvertToPdfAComplianceCommand { get; }

    public IAsyncRelayCommand RunActionWizardCommand { get; }
    public IRelayCommand GenerateLocalSummaryCommand { get; }
    public IRelayCommand<DocumentCitation?> NavigateToCitationCommand { get; }

    public IRelayCommand ApplyCustomIconCommand { get; }
    public IRelayCommand ExportCustomIconCommand { get; }
    public IAsyncRelayCommand RunQuickInstallerCommand { get; }
    public IRelayCommand CloseRightInspectorCommand { get; }

    public ObservableCollection<DocumentTabItem> Tabs { get; } = [];
    public IReadOnlyList<PdfBookmarkNode> Bookmarks => HasDocument && _session is { } session
        ? session.ActiveSegment.EditedBookmarks ?? session.ActiveSegment.OriginalBookmarks
        : Array.Empty<PdfBookmarkNode>();
    private bool _followBookmark = true;
    private string? _visitedBookmark;
    public bool FollowBookmark
    {
        get => _followBookmark;
        set { if (SetProperty(ref _followBookmark, value)) OnPropertyChanged(nameof(CurrentBookmark)); }
    }
    public PdfBookmarkNode? CurrentBookmark
    {
        get
        {
            if (!FollowBookmark || _viewer is null) return null;
            int index = _viewer.CurrentPage - 1;
            return Bookmarks.Where(b => b.HasPageDestination && b.PageIndex <= index)
                .MaxBy(b => (b.PageIndex, b.Id == _visitedBookmark, b.Level));
        }
    }
    public ObservableCollection<PdfAnnotationItem> PageAnnotations { get; } = [];
    public ObservableCollection<PdfFormField> FormFields { get; } = [];
    public ObservableCollection<DocumentCitation> SummaryCitations { get; } = [];

    public DocumentTabItem? ActiveTab
    {
        get => _activeTab;
        set
        {
            if (!ReferenceEquals(value, _activeTab))
            {
                SelectTab(value);
            }
        }
    }

    public bool IsCommandPaletteOpen
    {
        get => _isCommandPaletteOpen;
        set
        {
            if (value && IsReadOnlyDocument) return;
            if (SetProperty(ref _isCommandPaletteOpen, value) && value)
            {
                CommandPaletteQuery = string.Empty;
                RefreshCommandPaletteFilter();
            }
        }
    }

    public string CommandPaletteQuery
    {
        get => _commandPaletteQuery;
        set
        {
            if (SetProperty(ref _commandPaletteQuery, value))
            {
                RefreshCommandPaletteFilter();
            }
        }
    }

    public IReadOnlyList<CommandPaletteItem> FilteredCommandPaletteItems
    {
        get => _filteredPaletteItems;
        private set => SetProperty(ref _filteredPaletteItems, value);
    }

    public CommandPaletteItem? SelectedCommandPaletteItem
    {
        get => _selectedCommandPaletteItem;
        set => SetProperty(ref _selectedCommandPaletteItem, value);
    }

    public bool IsSplitViewActive
    {
        get => _isSplitViewActive;
        private set => SetProperty(ref _isSplitViewActive, value);
    }

    public PdfViewerViewModel? SecondaryViewer
    {
        get => _secondaryViewer;
        private set
        {
            if (value is not null) { value.ShowComments = ShowComments; value.ShowConnectorLines = ShowConnectorLines; value.KeyboardCursor = KeyboardCursor; }
            SetProperty(ref _secondaryViewer, value);
        }
    }

    public bool IsLeftRailExpanded
    {
        get => _isLeftRailExpanded;
        set
        {
            if (SetProperty(ref _isLeftRailExpanded, value))
            {
                OnPropertyChanged(nameof(IsLeftRailVisible));
            }
        }
    }

    public bool IsLeftRailVisible => _isLeftRailExpanded && IsDocumentChromeVisible;

    private bool _readingMode;
    public bool ReadingMode
    {
        get => _readingMode;
        internal set
        {
            if (!SetProperty(ref _readingMode, value)) return;
            OnPropertyChanged(nameof(ShowChrome));
            OnPropertyChanged(nameof(IsDocumentChromeVisible));
            OnPropertyChanged(nameof(IsSplitViewDisplayed));
            OnPropertyChanged(nameof(IsLeftRailVisible));
            OnPropertyChanged(nameof(IsRightInspectorVisible));
        }
    }

    public bool IsProtectedView => Viewer?.IsProtectedView == true;
    public bool IsArchiveReadOnly => Viewer?.ArchiveReadLevel is not null && !IsProtectedView;
    public bool IsReadOnlyDocument => IsArchiveReadOnly || IsProtectedView;
    public bool ShowChrome => !ReadingMode && !IsReadOnlyDocument;
    public bool IsDocumentChromeVisible => ShowChrome && IsDocumentViewActive;
    public bool IsSplitViewDisplayed => ShowChrome && IsSplitViewActive;

    public string ActiveShellView
    {
        get => _activeShellView;
        set
        {
            if (SetProperty(ref _activeShellView, value))
            {
                OnPropertyChanged(nameof(IsHomeViewActive));
                OnPropertyChanged(nameof(IsToolsViewActive));
                OnPropertyChanged(nameof(IsDocumentViewActive));
                OnPropertyChanged(nameof(IsLeftRailVisible));
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                OnPropertyChanged(nameof(ZoomDisplayText));
            }
        }
    }

    public bool IsHomeViewActive => string.Equals(_activeShellView, "Inicio", StringComparison.Ordinal);

    public bool IsToolsViewActive => string.Equals(_activeShellView, "Ferramentas", StringComparison.Ordinal);

    public bool IsDocumentViewActive => HasDocument && string.Equals(_activeShellView, "Documento", StringComparison.Ordinal);

    public int ActiveLeftRailTabIndex
    {
        get => _activeLeftRailTabIndex;
        set
        {
            if (SetProperty(ref _activeLeftRailTabIndex, value))
            {
                OnPropertyChanged(nameof(IsLeftRailThumbnailsTab));
                OnPropertyChanged(nameof(IsLeftRailBookmarksTab));
                OnPropertyChanged(nameof(IsLeftRailCommentsTab));
            }
        }
    }

    public bool IsLeftRailThumbnailsTab => _activeLeftRailTabIndex == 0;
    public bool IsLeftRailBookmarksTab => _activeLeftRailTabIndex == 1;
    public bool IsLeftRailCommentsTab => _activeLeftRailTabIndex == 2;

    public bool IsCommentsPaneOpen
    {
        get => _isCommentsPaneOpen;
        set
        {
            if (SetProperty(ref _isCommentsPaneOpen, value))
            {
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                if (value)
                {
                    ActiveInspectorTabIndex = 4;
                }
            }
        }
    }

    public string NewBookmarkTitle
    {
        get => _newBookmarkTitle;
        set => SetProperty(ref _newBookmarkTitle, value);
    }

    public string StampText
    {
        get => _stampText;
        set => SetProperty(ref _stampText, value);
    }

    public string StickyNoteText
    {
        get => _stickyNoteText;
        set => SetProperty(ref _stickyNoteText, value);
    }

    public string WatermarkText
    {
        get => _watermarkText;
        set => SetProperty(ref _watermarkText, value);
    }

    public string HeaderCenterText
    {
        get => _headerCenterText;
        set => SetProperty(ref _headerCenterText, value);
    }

    public string FooterCenterText
    {
        get => _footerCenterText;
        set => SetProperty(ref _footerCenterText, value);
    }

    public string BatesPrefix
    {
        get => _batesPrefix;
        set => SetProperty(ref _batesPrefix, value);
    }

    public int BatesStartNumber
    {
        get => _batesStartNumber;
        set => SetProperty(ref _batesStartNumber, value);
    }

    public double CropMarginPt
    {
        get => _cropMarginPt;
        set => SetProperty(ref _cropMarginPt, value);
    }

    public bool IsFormsPaneOpen
    {
        get => _isFormsPaneOpen;
        set
        {
            if (SetProperty(ref _isFormsPaneOpen, value))
            {
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                if (value)
                {
                    ActiveInspectorTabIndex = 5;
                }
            }
        }
    }

    public PdfFormField? SelectedFormField
    {
        get => _selectedFormField;
        set
        {
            if (SetProperty(ref _selectedFormField, value))
            {
                OnPropertyChanged(nameof(CanSignSelectedField));
                OnPropertyChanged(nameof(CanClearSelectedSignature));
                OnPropertyChanged(nameof(CanClearAnySignature));
                SyncFormEditor();
                LoadFieldSuggestions();
                UpdateSelectedFormFieldCommand.NotifyCanExecuteChanged();
                ClearSelectedSignatureCommand.NotifyCanExecuteChanged();
                ClearAllSignaturesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool CanSignSelectedField => SelectedFormField is { Kind: PdfFormFieldKind.SignatureField, IsReadOnly: false, CanChangeWidget: true };
    public bool CanClearSelectedSignature => SelectedFormField is { IsSignatureField: true, IsSigned: true };
    public bool CanClearAnySignature => HasDocument && !IsBusy && !IsReadOnlyDocument &&
        (TemAssinatura || FormFields.Any(f => f.IsSignatureField && f.IsSigned) || HasUnsavedSignatureAnnotations());
    public bool UseSelectedSignatureField { get; set; } = true;

    public string FormFieldEditValue
    {
        get => _formFieldEditValue;
        set
        {
            if (!SetProperty(ref _formFieldEditValue, value)) return;
            if (SelectedFormField is { AcceptsText: true, CanFill: true } selected &&
                _viewer?.UpdateFormField(selected, value, false, typing: true) == true &&
                SuggestFormAnswers && CanSuggest(selected))
                _typedFormAnswers.AddOrUpdate(selected, value);
            OnPropertyChanged(nameof(MatchingFormAnswers));
        }
    }

    private void SyncFormEditor()
    {
        if (SetProperty(ref _formFieldEditValue, SelectedFormField?.Value ?? string.Empty, nameof(FormFieldEditValue)))
            OnPropertyChanged(nameof(MatchingFormAnswers));
        SetProperty(ref _formFieldEditChecked, SelectedFormField?.IsChecked ?? false, nameof(FormFieldEditChecked));
    }

    public bool FormFieldEditChecked
    {
        get => _formFieldEditChecked;
        set
        {
            if (SetProperty(ref _formFieldEditChecked, value) && SelectedFormField is { CanFill: true, IsToggle: true } selected)
            {
                _viewer?.UpdateFormField(selected, selected.Value, value);
                SyncFormEditor();
            }
        }
    }

    public string NewFormFieldName
    {
        get => _newFormFieldName;
        set => SetProperty(ref _newFormFieldName, value);
    }

    public string SignerNameText
    {
        get => _signerNameText;
        set => SetProperty(ref _signerNameText, value);
    }

    public bool IsSecurityPaneOpen
    {
        get => _isSecurityPaneOpen;
        set
        {
            if (SetProperty(ref _isSecurityPaneOpen, value))
            {
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                if (value)
                {
                    ActiveInspectorTabIndex = 6;
                }
            }
        }
    }

    public IReadOnlyList<RedactionPreset> RedactionPresets { get; } = Enum.GetValues<RedactionPreset>();

    public RedactionPreset SelectedRedactionPreset
    {
        get => _selectedRedactionPreset;
        set => SetProperty(ref _selectedRedactionPreset, value);
    }

    public string RedactionSearchText
    {
        get => _redactionSearchText;
        set => SetProperty(ref _redactionSearchText, value);
    }

    public string RedactionSummaryText
    {
        get => _redactionSummaryText;
        private set => SetProperty(ref _redactionSummaryText, value);
    }

    public string PfxCertificatePath
    {
        get => _pfxCertificatePath;
        set => SetProperty(ref _pfxCertificatePath, value);
    }

    public string PfxPassword
    {
        get => _pfxPassword;
        set => SetProperty(ref _pfxPassword, value);
    }

    public IReadOnlyList<string> SignatureDigests { get; } = ["SHA-256", "SHA-384", "SHA-512"];
    internal SignatureAppearance SignatureStyle { get; set; } = new();
    public string SignatureDigest { get => _signatureDigest; set => SetProperty(ref _signatureDigest, value); }
    public bool UseCompatibilitySignature { get => _useCompatibilitySignature; set => SetProperty(ref _useCompatibilitySignature, value); }
    public bool VerifySignaturesOnOpen { get => _verifySignaturesOnOpen; set => SetProperty(ref _verifySignaturesOnOpen, value); }
    public string SignatureTimestampServerUrl { get => _signatureTimestampServerUrl; set => SetProperty(ref _signatureTimestampServerUrl, value); }
    public bool IncludeSignatureTimestamp { get => _includeSignatureTimestamp; set => SetProperty(ref _includeSignatureTimestamp, value); }
    public SignatureVerificationTimeMode SignatureVerificationTimeMode { get => _signatureVerificationTimeMode; set => SetProperty(ref _signatureVerificationTimeMode, value); }
    internal TimestampTokenProvider? SignatureTimestampProviderOverride { get; set; }
    public string SignatureReason
    {
        get => _signatureReason;
        set => SetProperty(ref _signatureReason, value);
    }

    public string SignatureLocation { get => _signatureLocation; set => SetProperty(ref _signatureLocation, value); }
    public string SignatureContact { get => _signatureContact; set => SetProperty(ref _signatureContact, value); }

    public string SignatureStatusText
    {
        get => _signatureStatusText;
        private set => SetProperty(ref _signatureStatusText, value);
    }

    public string CompareSummaryText
    {
        get => _compareSummaryText;
        private set => SetProperty(ref _compareSummaryText, value);
    }

    public IReadOnlyList<string> ValidationProfiles { get; } = PdfAEngine.Profiles.Concat(PrintPreflight.Profiles).ToArray();
    private string _selectedValidationProfile = "PDF/A-2b";
    private long _validationVersion;
    public string SelectedValidationProfile
    {
        get => _selectedValidationProfile;
        set { if (SetProperty(ref _selectedValidationProfile, value)) InvalidateValidationResult(profileChanged: true); }
    }

    private void InvalidateValidationResult(bool profileChanged = false)
    {
        _validationVersion++;
        if (!profileChanged) DeclaredStandardsText = string.Empty;
        if (PdfAStatusText.Length == 0) return;
        if (StatusText == PdfAStatusText) StatusText = BuildStatus();
        PdfAStatusText = string.Empty;
    }

    public string PdfAStatusText
    {
        get => _pdfAStatusText;
        private set => SetProperty(ref _pdfAStatusText, value);
    }

    private string _declaredStandardsText = string.Empty;
    public string DeclaredStandardsText
    {
        get => _declaredStandardsText;
        private set => SetProperty(ref _declaredStandardsText, value);
    }

    public bool IsAutomationPaneOpen
    {
        get => _isAutomationPaneOpen;
        set
        {
            if (SetProperty(ref _isAutomationPaneOpen, value))
            {
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                if (value)
                {
                    ActiveInspectorTabIndex = 7;
                }
            }
        }
    }

    public IReadOnlyList<ActionWizardPreset> ActionWizardPresets => ActionWizardEngine.BuiltInPresets;

    public ActionWizardPreset SelectedActionWizardPreset
    {
        get => _selectedActionWizardPreset;
        set => SetProperty(ref _selectedActionWizardPreset, value);
    }

    public string ActionWizardStatusText
    {
        get => _actionWizardStatusText;
        private set => SetProperty(ref _actionWizardStatusText, value);
    }

    public string AssistantQuestionText
    {
        get => _assistantQuestionText;
        set => SetProperty(ref _assistantQuestionText, value);
    }

    public string LocalSummaryText
    {
        get => _localSummaryText;
        private set => SetProperty(ref _localSummaryText, value);
    }

    public IReadOnlyList<CustomIconPreset> IconPresets => CustomIconGenerator.BuiltInPresets;

    public CustomIconPreset SelectedIconPreset
    {
        get => _selectedIconPreset;
        set
        {
            if (value is not null && SetProperty(ref _selectedIconPreset, value))
            {
                CustomIconBadgeText = value.DefaultBadgeText;
                UpdateIconBrushFromPreset(value);
                ApplyCustomIcon();
            }
        }
    }

    public string CustomIconBadgeText
    {
        get => _customIconBadgeText;
        set
        {
            var normalized = CustomIconGenerator.NormalizeBadgeText(value);
            if (SetProperty(ref _customIconBadgeText, normalized))
            {
                ApplyCustomIcon();
            }
        }
    }

    public SolidColorBrush CustomIconPrimaryBrush
    {
        get => _customIconPrimaryBrush;
        private set => SetProperty(ref _customIconPrimaryBrush, value);
    }

    public string InstallerSourceDirectory
    {
        get => _installerSourceDirectory;
        set => SetProperty(ref _installerSourceDirectory, value);
    }

    public string InstallerTargetDirectory
    {
        get => _installerTargetDirectory;
        set => SetProperty(ref _installerTargetDirectory, value);
    }

    public int InstallerProgressPercent
    {
        get => _installerProgressPercent;
        private set => SetProperty(ref _installerProgressPercent, value);
    }

    public string InstallerStatusText
    {
        get => _installerStatusText;
        private set => SetProperty(ref _installerStatusText, value);
    }

    public int ActiveInspectorTabIndex
    {
        get => _activeInspectorTabIndex;
        set => SetProperty(ref _activeInspectorTabIndex, value);
    }

    public bool IsRightInspectorVisible =>
        IsDocumentChromeVisible && (_viewer?.IsEditMode == true
            || _viewer?.IsInsertMode == true
            || IsDiagnosticsVisible
            || IsPainelRegioesVisivel
            || _isCommentsPaneOpen
            || _isFormsPaneOpen
            || _isSecurityPaneOpen
            || _isAutomationPaneOpen);

    public bool IsRightToolsPaneVisible => IsDocumentChromeVisible && !IsRightInspectorVisible;

    public string ZoomDisplayText => _viewer is null ? "100%" : $"{_viewer.ExactZoomPercent:0.##}%";

    public bool ApplyZoomPercentage(string text)
    {
        var number = text.Trim().TrimEnd('%').TrimEnd();
        const System.Globalization.NumberStyles format = System.Globalization.NumberStyles.AllowDecimalPoint;
        if (_viewer is null ||
            !(double.TryParse(number, format, System.Globalization.CultureInfo.CurrentCulture, out var percent) ||
              double.TryParse(number, format, System.Globalization.CultureInfo.InvariantCulture, out percent)) ||
            percent < PdfViewerViewModel.MinZoom * 100 / PdfViewerViewModel.ActualSizeScale || percent > 3200) return false;
        _viewer.SetZoom(percent * PdfViewerViewModel.ActualSizeScale / 100);
        return true;
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Viewer))
        {
            OnPropertyChanged(nameof(IsProtectedView));
            OnPropertyChanged(nameof(IsArchiveReadOnly));
            OnPropertyChanged(nameof(IsReadOnlyDocument));
            OnPropertyChanged(nameof(ShowChrome));
            OnPropertyChanged(nameof(IsDocumentChromeVisible));
            OnPropertyChanged(nameof(IsSplitViewDisplayed));
            if (IsReadOnlyDocument) IsCommandPaletteOpen = false;
        }
        if (e.PropertyName == nameof(Bookmarks)) RefreshVisibleBookmarks();
        if (e.PropertyName is nameof(Bookmarks) or nameof(Viewer)) base.OnPropertyChanged(nameof(CurrentBookmark));
        if (e.PropertyName == nameof(IsDocumentViewActive))
            base.OnPropertyChanged(nameof(IsDocumentChromeVisible));
        if (e.PropertyName == nameof(IsSplitViewActive))
            base.OnPropertyChanged(nameof(IsSplitViewDisplayed));
        if (e.PropertyName is nameof(IsRightInspectorVisible) or nameof(IsDocumentViewActive))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(IsRightToolsPaneVisible)));
        }
    }

    private void CloseRightInspector()
    {
        if (_viewer is not null)
        {
            _viewer.IsEditMode = false;
            _viewer.IsInsertMode = false;
            _viewer.IsImageInsertMode = false;
        }
        IsDiagnosticsVisible = false;
        _painelRegioes.Fechar();
        IsCommentsPaneOpen = false;
        IsFormsPaneOpen = false;
        IsSecurityPaneOpen = false;
        IsAutomationPaneOpen = false;
    }

    public bool IsDarkMode
    {
        get => _isDarkMode;
        set
        {
            if (_isDarkMode == value) return;
            if (_appearance is { } appearance) appearance.Select(value ? ShellThemeChoice.Dark : ShellThemeChoice.Light);
            else if (SetProperty(ref _isDarkMode, value)) ApplyShellTheme(value);
        }
    }

    private bool _singleKeyTools;
    private bool _keyboardCursor;
    public bool KeyboardCursor
    {
        get => _keyboardCursor;
        set
        {
            if (ApplyKeyboardCursor(value)) History?.SetKeyboardCursor(value);
        }
    }

    private bool ApplyKeyboardCursor(bool value)
    {
        if (!SetProperty(ref _keyboardCursor,value,nameof(KeyboardCursor))) return false;
        if (Viewer != null) Viewer.KeyboardCursor = value;
        if (SecondaryViewer != null) SecondaryViewer.KeyboardCursor = value;
        return true;
    }
    private ScannerPreset _scanPreset;
    public IReadOnlyList<ScannerPreset> ScanPresets => ScannerPreset.All;
    public ScannerPreset ScanPreset
    {
        get => _scanPreset;
        set { if (value is not null && SetProperty(ref _scanPreset, value)) History?.SetScanPreset(value.Id); }
    }
    private string _commentAuthor;
    private bool _keepCommentTool;
    public bool KeepCommentTool
    {
        get => _keepCommentTool;
        set { if (SetProperty(ref _keepCommentTool,value)) History?.SetKeepCommentTool(value); }
    }

    public string CommentAuthor
    {
        get => _commentAuthor;
        set
        {
            var name = string.IsNullOrWhiteSpace(value) ? Environment.UserName : value.Trim();
            if (SetProperty(ref _commentAuthor, name)) History?.SetCommentAuthor(name);
            if (name != value) OnPropertyChanged(nameof(CommentAuthor));
        }
    }
    public bool SingleKeyTools
    {
        get => _singleKeyTools;
        set { if (SetProperty(ref _singleKeyTools, value)) History?.SetSingleKeyTools(value); }
    }

    public bool FollowWindowsTheme
    {
        get => _appearance?.Choice == ShellThemeChoice.System;
        set => _appearance?.Select(value ? ShellThemeChoice.System : IsDarkMode ? ShellThemeChoice.Dark : ShellThemeChoice.Light);
    }

    internal void UseAppearance(ShellAppearance appearance)
    {
        if (_appearance is not null) _appearance.Changed -= AppearanceChanged;
        _appearance = appearance;
        appearance.Changed += AppearanceChanged;
        AppearanceChanged(appearance, EventArgs.Empty);
    }

    private void AppearanceChanged(object? sender, EventArgs e)
    {
        if (_appearance is not { } appearance) return;
        SetProperty(ref _isDarkMode, appearance.Dark, nameof(IsDarkMode));
        ApplyShellTheme(appearance.Dark);
        OnPropertyChanged(nameof(FollowWindowsTheme));
    }

    public bool IsSmartPageInvert
    {
        get => ReadingColors == PageReadingColors.SmartDark;
        set => ReadingColors = value ? PageReadingColors.SmartDark : PageReadingColors.Original;
    }

    public bool ShowComments
    {
        get => _showComments;
        set
        {
            if (!SetProperty(ref _showComments, value)) return;
            if (_viewer is not null) _viewer.ShowComments = value;
            if (SecondaryViewer is not null) SecondaryViewer.ShowComments = value;
        }
    }

    public bool ShowConnectorLines
    {
        get => _showConnectorLines;
        set
        {
            if (!SetProperty(ref _showConnectorLines, value)) return;
            History?.SetShowConnectorLines(value);
            if (_viewer is not null) _viewer.ShowConnectorLines = value;
            if (SecondaryViewer is not null) SecondaryViewer.ShowConnectorLines = value;
        }
    }

    public bool BlockRiskyAttachments
    {
        get => _blockRiskyAttachments;
        private set => SetProperty(ref _blockRiskyAttachments, value);
    }

    public PageReadingColors ReadingColors
    {
        get => _readingColors;
        set
        {
            var previous = new ReadingPreferences(Colors:_readingColors);
            if (ApplyReadingColors(value)) History?.SetDocumentPreferences(null,null,reading:(previous,previous with { Colors = value }));
        }
    }

    private bool ApplyReadingColors(PageReadingColors value)
    {
        if (!SetProperty(ref _readingColors,value,nameof(ReadingColors))) return false;
        OnPropertyChanged(nameof(IsSmartPageInvert));
        if (_viewer is not null) _viewer.ReadingColors = value;
        if (SecondaryViewer is not null) SecondaryViewer.ReadingColors = value;
        return true;
    }

    /// <summary>Verdadeiro quando ha edicao ainda nao gravada (S12b).</summary>
    public bool HasUnsavedEdits => _publishedRevision is null && (_viewer?.HasUnsavedEdits == true
        || _pages?.HasChanges == true || HasBookmarkEdits || _armazemS20c.TemDecisoes || _session?.IsDirtyRelativeToDisk == true);

    private async Task<bool> RetryPublishedOpenAsync()
    {
        var published = _publishedRevision;
        if (published is null) return true;
        if (!await OpenDocumentAsync(published.Destination, published.RecoveryPath, published.PreserveHistory)) return false;
        _publishedRevision = null;
        LastSaveOutcome = SaveOutcome.PublishedAndReopened;
        published.Protection.Dispose();
        try { File.Delete(published.RecoveryPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        NotifySessionCommands();
        return true;
    }

    // ------------------------------------------------- Fase 6: exportacao ----

    /// <summary>Exporta o documento aberto para DOCX (Word).</summary>
    public IAsyncRelayCommand ExportWordCommand { get; }
    public IAsyncRelayCommand ExportWordFidelityCommand { get; }

    /// <summary>Exporta as tabelas do documento aberto para XLSX (Excel).</summary>
    public IAsyncRelayCommand ExportExcelCommand { get; }

    /// <summary>Exporta o documento aberto para PPTX (PowerPoint).</summary>
    public IAsyncRelayCommand ExportPowerPointCommand { get; }
    public IAsyncRelayCommand ExportPowerPointEditableCommand { get; }

    /// <summary>
    /// Ha documento aberto para exportar.
    /// </summary>
    /// <remarks>
    /// <b>A analise nao entra no portao, de proposito.</b> O pipeline analisa o
    /// arquivo em disco por conta propria (ver <see cref="IOfficeExportPipeline"/>),
    /// entao esperar a classificacao da tela so atrasaria o item — que era o
    /// defeito do portao do "Comprimir...", onde a estimativa depende do modelo.
    /// </remarks>
    private bool CanExportOffice() => _viewer is not null && !IsBusy;

    /// <summary>Ctrl+R? Nao: a S20b nao pede atalho — item de menu com tooltip.</summary>
    public IAsyncRelayCommand OcrPageCommand { get; }
    public IAsyncRelayCommand ConvertScannedPageCommand { get; }

    /// <summary>Cancela o OCR em andamento (T4: o botao que vira Cancelar).</summary>
    public IRelayCommand OcrCancelCommand { get; }

    /// <summary>Progresso do OCR da pagina, na barra de status (T4).</summary>
    public string OcrProgresso
    {
        get => _ocrProgresso;
        private set => SetProperty(ref _ocrProgresso, value);
    }

    /// <summary>Verdadeiro enquanto o OCR da pagina roda (o botao vira Cancelar).</summary>
    public bool IsOcrEmAndamento => _ocrCancellation is not null;

    /// <summary>
    /// Item desabilitado com motivo, nao item que sumiu (armadilha 3 da S20b):
    /// o tooltip diz se os modelos faltam e ONDE se procurou.
    /// </summary>
    public string OcrTooltip
    {
        get
        {
            if (_ocrDisponibilidade is null)
            {
                return "OCR: abra um documento primeiro.";
            }

            return _ocrDisponibilidade.Disponivel
                ? $"Reconhecer a página e criar texto pesquisável. Idioma: {OcrLanguage.Title}."
                : $"OCR indisponivel: {_ocrDisponibilidade.Motivo}";
        }
    }

    /// <summary>
    /// Pilha de undo/redo da sessora de edicao (S10). Nula antes do primeiro
    /// documento; preenchida quando <see cref="OpenFileAsync"/> cria o
    /// workspace. A S11 empilha comandos aqui.
    /// </summary>
    public CommandStack? Stack => _stack;

    // --------------------------------------------------------- undo/redo ----

    /// <summary>Descricao do proximo undo, para a UI mostrar no hint.</summary>
    public string? NextUndoDescription => _session?.NextUndoDescription ?? _stack?.NextUndoDescription;

    /// <summary>Descricao do proximo redo.</summary>
    public string? NextRedoDescription => _session?.NextRedoDescription ?? _stack?.NextRedoDescription;
    public string UndoMenuLabel => NextUndoDescription is { } action ? $"Desfazer {action}" : "Desfazer";
    public string RedoMenuLabel => NextRedoDescription is { } action ? $"Refazer {action}" : "Refazer";

    private bool CanUndo() => CanInteract && (_session?.CanUndo == true || _stack is { UndoCount: > 0 });

    private bool CanRedo() => CanInteract && (_session?.CanRedo == true || _stack is { RedoCount: > 0 });

    private async Task Undo()
    {
        if (_stack is null)
        {
            return;
        }

        if (_session is not null)
        {
            _suppressSessionChange = true;
            SessionStepResult step;
            try
            {
                step = _session.Undo();
            }
            finally
            {
                _suppressSessionChange = false;
            }

            await ExecuteSessionStep(step, undo: true);
            return;
        }
        _stack.Undo();
        OnPropertyChanged(nameof(NextUndoDescription));
        OnPropertyChanged(nameof(NextRedoDescription));
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
    }

    private async Task Redo()
    {
        if (_stack is null)
        {
            return;
        }

        if (_session is not null)
        {
            _suppressSessionChange = true;
            SessionStepResult step;
            try
            {
                step = _session.Redo();
            }
            finally
            {
                _suppressSessionChange = false;
            }

            await ExecuteSessionStep(step, undo: false);
            return;
        }
        _stack.Redo();
        OnPropertyChanged(nameof(NextUndoDescription));
        OnPropertyChanged(nameof(NextRedoDescription));
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Ctrl+F: leva o foco para a caixa de busca.</summary>
    public IRelayCommand FocusSearchCommand { get; }

    /// <summary>S16: abre a janela CRIAR PDF (merge multi-formato).</summary>
    public IRelayCommand CreatePdfCommand { get; }
    public IRelayCommand SplitCommand { get; }
    public IRelayCommand ProtectPdfCommand { get; }
    public IRelayCommand UnprotectPdfCommand { get; }

    /// <summary>S26: abre a janela de processamento em lote.</summary>
    public IRelayCommand BatchCommand { get; }

    /// <summary>S24: abre o diálogo de perfil de compressão do documento aberto.</summary>
    public IRelayCommand CompressCommand { get; }
    public IAsyncRelayCommand ReduceFileSizeCommand { get; }

    /// <summary>
    /// O que o diálogo de compressão precisa: a revisão imutável para leitura,
    /// a identidade apresentada ao usuário e o modelo dessa revisão.
    /// </summary>
    /// <remarks>
    /// Nulo enquanto a análise não terminou, e nulo sem documento aberto. É a
    /// fonte do <c>CanExecute</c> do <see cref="CompressCommand"/>: oferecer
    /// "Comprimir..." sobre um documento que ainda está sendo analisado abriria
    /// um diálogo sem estimativa e sem saber o que comprimir.
    /// </remarks>
    public (string SourcePath, string FilePath, PdfDocumentModel Modelo)? AlvoDeCompressao =>
        _viewer is null || _openReport?.Model is not { } modelo
            ? null
            : (_viewer.SourcePath, _viewer.FilePath, modelo);

    internal PdfDocumentModel? AnalyzedDocument => _openReport?.Model;

    /// <summary>F8: abre/fecha o painel de diagnostico por pagina (S08).</summary>
    public IRelayCommand ToggleDiagnosticsCommand { get; }

    /// <summary>
    /// S16: pede a janela para abrir a tela CRIAR PDF. O view-model nao conhece
    /// o DI — quem resolve o <c>CreatePdfWindow</c> e a <see cref="MainWindow"/>.
    /// </summary>
    private void OpenCreatePdf() => OpenCreatePdfRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// S26: pede a janela para abrir a tela LOTE. O view-model não conhece o
    /// DI — quem resolve o <c>BatchWindow</c> é a <see cref="MainWindow"/>.
    /// </summary>
    private void OpenBatch() => OpenBatchRequested?.Invoke(this, EventArgs.Empty);
    private void OpenSplit() => OpenSplitRequested?.Invoke(this, EventArgs.Empty);
    private void OpenProtectPdf(bool protectMode) => OpenProtectPdfRequested?.Invoke(this, protectMode);

    /// <summary>
    /// S24: pede a janela para abrir o diálogo de compressão do documento aberto.
    /// </summary>
    private async Task OpenCompressionAsync()
    {
        if (IsBusy || !await ConfirmPendingEditsAsync()) return;
        OpenCompressionRequested?.Invoke(this, EventArgs.Empty);
    }

    internal Task WithCompressionRevisionAsync(Func<string, string, IReadOnlyList<PageModel>, Task> show) =>
        WithCurrentRevisionAsync("Comprimir PDF", async (source, viewer) =>
        {
            var pages = await Task.Run(() => new PdfAnalyzer().Analyze(source).Pages);
            await show(source, viewer.FilePath, pages);
        }, useViewerSnapshotWhenClean: true);

    public async Task<bool> ConfirmWindowCloseAsync()
    {
        if (!await ConfirmCurrentTabCloseAsync()) return false;
        var pending = Tabs.Where(t => t != ActiveTab && (_offerSanitizedCopyOnClose || t.IsDirty || t.PublishedRevision is not null)).ToArray();
        foreach (var tab in pending)
        {
            SelectTab(tab);
            if (ActiveTab != tab || !await ConfirmCurrentTabCloseAsync()) return false;
        }
        return true;
    }

    public async Task<bool> ConfirmPendingEditsAsync()
    {
        if (IsBusy) return false;
        if (_publishedRevision is not null) return await RetryPublishedOpenAsync();
        if (!HasUnsavedEdits) return true;
        var answer = _dialogs.Show($"Há alterações pendentes em “{_activeTab?.Title}”. Salvar antes de continuar?\n\nEscolha Não para continuar sem salvar ou Cancelar para voltar ao documento.",
            "PDF Studio Local", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        return answer == MessageBoxResult.No || (answer == MessageBoxResult.Yes && await SaveAsync() && _publishedRevision is null);
    }

    private async Task<bool> ConfirmCurrentTabCloseAsync()
    {
        if (IsBusy) return false;
        if (_offerSanitizedCopyOnClose && _viewer != null)
        {
            var choice = _dialogs.Show($"Salvar uma cópia de “{ActiveTab?.Title}” sem informações ocultas antes de fechar?\n\n" +
                "A cópia inclui as edições atuais e remove metadados, comentários, campos e anexos. Escolha Não para prosseguir com o fechamento normal.",
                "Privacidade do documento", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (choice != MessageBoxResult.No && (choice != MessageBoxResult.Yes || !await SaveSanitizedCopyAsync())) return false;
        }
        return await ConfirmPendingEditsAsync();
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        InvalidateValidationResult();
        if (!_suppressSessionChange && _stack is { UndoCount: > 0 })
        {
            _session?.InvalidateFutureCheckpoints();
        }
        _thumbnails?.RefreshPageSequence();
        RefreshPageAnnotationsList();
        RefreshFormFieldsList();
        if (!_suppressSessionChange)
        {
            ScheduleLivePreview();
        }
        NotifySessionCommands();
    }

    private void NotifySessionCommands()
    {
        ConvertScannedPageCommand.NotifyCanExecuteChanged();
        if (TemAssinatura) OnPropertyChanged(nameof(FaixaAssinatura));
        OnPropertyChanged(nameof(UndoMenuLabel));
        OnPropertyChanged(nameof(RedoMenuLabel));
        if (!ReferenceEquals(_displayedBookmarks, Bookmarks))
        {
            _displayedBookmarks = Bookmarks;
            OnPropertyChanged(nameof(Bookmarks));
        }
        OnPropertyChanged(nameof(HasUnsavedEdits));
        OnPropertyChanged(nameof(NextUndoDescription));
        OnPropertyChanged(nameof(NextRedoDescription));
        OpenCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        ExportWordCommand.NotifyCanExecuteChanged();
        ExportWordFidelityCommand.NotifyCanExecuteChanged();
        ExportExcelCommand.NotifyCanExecuteChanged();
        ExportPowerPointCommand.NotifyCanExecuteChanged();
        ExportPowerPointEditableCommand.NotifyCanExecuteChanged();
        CompressCommand.NotifyCanExecuteChanged();
        ReduceFileSizeCommand.NotifyCanExecuteChanged();
        OcrPageCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        OpenNewTabCommand.NotifyCanExecuteChanged();
        SelectTabCommand.NotifyCanExecuteChanged();
        CloseTabCommand.NotifyCanExecuteChanged();
        CloseAllTabsCommand.NotifyCanExecuteChanged();
        ReloadFileCommand.NotifyCanExecuteChanged();
        ToggleSplitViewCommand.NotifyCanExecuteChanged();
        ShowDocumentViewCommand.NotifyCanExecuteChanged();
        OpenInspectorTabCommand.NotifyCanExecuteChanged();
        AddBookmarkCommand.NotifyCanExecuteChanged();
        RemoveBookmarkCommand.NotifyCanExecuteChanged();
        NavigateToBookmarkCommand.NotifyCanExecuteChanged();
        AddHighlightCommand.NotifyCanExecuteChanged();
        AddUnderlineCommand.NotifyCanExecuteChanged();
        AddStrikeOutCommand.NotifyCanExecuteChanged();
        AddStickyNoteCommand.NotifyCanExecuteChanged();
        AddFreeTextCommand.NotifyCanExecuteChanged();
        AddStampCommand.NotifyCanExecuteChanged();
        AddImageCommentCommand.NotifyCanExecuteChanged();
        AddRectangleAnnotationCommand.NotifyCanExecuteChanged();
        RemoveAnnotationCommand.NotifyCanExecuteChanged();
        ApplyHeaderFooterCommand.NotifyCanExecuteChanged();
        ApplyWatermarkCommand.NotifyCanExecuteChanged();
        ApplyBatesNumberingCommand.NotifyCanExecuteChanged();
        RemoveBatesNumberingCommand.NotifyCanExecuteChanged();
        ApplyCropCurrentPageCommand.NotifyCanExecuteChanged();
        RemoveWhiteMarginsCommand.NotifyCanExecuteChanged();
        ResetCropCurrentPageCommand.NotifyCanExecuteChanged();
        PrepareFormCommand.NotifyCanExecuteChanged();
        AddTextFormFieldCommand.NotifyCanExecuteChanged();
        AddRichFormFieldCommand.NotifyCanExecuteChanged();
        AddSignatureFormFieldCommand.NotifyCanExecuteChanged();
        AddCheckBoxFormFieldCommand.NotifyCanExecuteChanged();
        AddFormButtonCommand.NotifyCanExecuteChanged();
        UpdateSelectedFormFieldCommand.NotifyCanExecuteChanged();
        FlattenFormsCommand.NotifyCanExecuteChanged();
        ResetFormsCommand.NotifyCanExecuteChanged();
        FillSignSignatureCommand.NotifyCanExecuteChanged();
        FillSignCheckCommand.NotifyCanExecuteChanged();
        FillSignCrossCommand.NotifyCanExecuteChanged();
        RedactSensitiveDataCommand.NotifyCanExecuteChanged();
        SignWithPfxCommand.NotifyCanExecuteChanged();
        ClearSelectedSignatureCommand.NotifyCanExecuteChanged();
        ClearAllSignaturesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanClearSelectedSignature));
        OnPropertyChanged(nameof(CanClearAnySignature));
        foreach (var tool in WindowTools)
            if (tool.Command is IRelayCommand command) command.NotifyCanExecuteChanged();
        VerifyDigitalSignaturesCommand.NotifyCanExecuteChanged();
        CompareWithAnotherPdfCommand.NotifyCanExecuteChanged();
        ExportPrintCopyCommand.NotifyCanExecuteChanged();
        ExportSeparationsCommand.NotifyCanExecuteChanged();
        AuditRedactionsCommand.NotifyCanExecuteChanged();
        ValidatePdfAComplianceCommand.NotifyCanExecuteChanged();
        InspectDeclaredStandardsCommand.NotifyCanExecuteChanged();
        ConvertToPdfAComplianceCommand.NotifyCanExecuteChanged();
        RunActionWizardCommand.NotifyCanExecuteChanged();
        GenerateLocalSummaryCommand.NotifyCanExecuteChanged();
        NavigateToCitationCommand.NotifyCanExecuteChanged();
        ApplyCustomIconCommand.NotifyCanExecuteChanged();
        ExportCustomIconCommand.NotifyCanExecuteChanged();
        RunQuickInstallerCommand.NotifyCanExecuteChanged();
        _activeTab?.SyncMetadata(_viewer?.FilePath, HasUnsavedEdits);
        if (_isCommandPaletteOpen)
        {
            RefreshCommandPaletteFilter();
        }
        OnPropertyChanged(nameof(CanInteract));
    }

    /// <summary>
    /// <c>Esc</c>: desfaz o que estiver em curso, do mais recente para o mais
    /// antigo (S09, armadilha nº 12; S11d).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A ordem importa.</b> Um <c>Esc</c> tem de fechar a caixa de digitacao
    /// <i>antes</i> de limpar a selecao, senao o usuario perde a selecao e
    /// continua com a caixa aberta — dois <c>Esc</c> para uma coisa so. Mesma
    /// logica para o arrasto em andamento no modo de insercao.
    /// </para>
    /// <para>
    /// <b><c>Esc</c> cancela a acao, nao o modo.</b> O modo de insercao e
    /// escolhido no botao da barra, que fica visivel e marcado; desarma-lo aqui
    /// esconderia do usuario onde ele esta.
    /// </para>
    /// <para>
    /// O <c>Tab</c> que navega entre objetos fica no controle do viewer, para o
    /// <c>Tab</c> do painel de propriedades continuar funcionando (armadilha
    /// nº 4). <c>Esc</c> nao conflita com campo nenhum, entao e global.
    /// </para>
    /// </remarks>
    public IRelayCommand ClearObjectSelectionCommand { get; }

    /// <summary>
    /// <c>Esc</c>: fecha o que estiver aberto, do mais recente para o mais antigo.
    /// </summary>
    private void Escape()
    {
        if (CompareWithAnotherPdfCommand.CanBeCanceled) { CompareWithAnotherPdfCommand.Cancel(); return; }
        if (_viewer is null)
        {
            return;
        }

        if (_viewer.IsInsertingText)
        {
            _viewer.CancelInsertText();
            return;
        }

        if (_viewer.IsInsertDragging)
        {
            _viewer.CancelInsertDrag();
            return;
        }

        // S14c: um gesto de imagem interrompido volta a caixa para onde estava.
        // Sem isto o Esc so limparia a selecao e a imagem ficaria na posicao do
        // meio do arrasto, sem comando nenhum na pilha para desfazer — ela teria
        // "andado sozinha" (mesma regra da caixa de texto da S11d).
        if (_viewer.IsImageDragging)
        {
            _viewer.CancelImageDrag();
            return;
        }

        _viewer.ClearObjectSelection();
    }

    /// <summary>Diagnostico por pagina (S08): o que sustenta o "OCR: nao necessario".</summary>
    public PageDiagnosticsViewModel Diagnostics { get; }

    // ------------------------------------------ S20c: painel de regioes ----

    private readonly ScannedRegionPanelViewModel _painelRegioes;

    /// <summary>O painel de regiões da página escaneada (F9).</summary>
    public ScannedRegionPanelViewModel PainelRegioes => _painelRegioes;

    /// <summary>Abre o painel sobre a página que está na tela (menu Documento).</summary>
    public IRelayCommand AbrirPainelRegioesCommand { get; }

    /// <summary>Verdadeiro quando o painel de regiões está aberto (a coluna aparece).</summary>
    public bool IsPainelRegioesVisivel => _painelRegioes.Visivel;

    public IEnumerable<int> ZoomPresets { get; } = new[] { 25, 50, 75, 100, 125, 150, 200, 300, 400, 600, 800, 1200, 1600, 2400, 3200 };

    // --------------------------------------------------------- S06: busca ----

    /// <summary>Texto digitado na caixa de busca.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                SearchCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Indice em construcao; a busca espera por ele.</summary>
    public bool IsIndexing
    {
        get => _isIndexing;
        private set => SetProperty(ref _isIndexing, value);
    }

    public string IndexProgress
    {
        get => _indexProgress;
        private set => SetProperty(ref _indexProgress, value);
    }

    /// <summary>Total de ocorrencias da ultima busca.</summary>
    public int MatchCount => _viewer?.MatchCount ?? 0;

    /// <summary>Posicao atual entre as ocorrencias (1-based).</summary>
    public int CurrentMatchNumber => _viewer?.CurrentMatchNumber ?? 0;

    /// <summary>O texto "3 de 27" que aparece ao lado da caixa de busca.</summary>
    public string MatchSummary
    {
        get
        {
            if (_isIndexing)
            {
                return _indexProgress;
            }

            if (_viewer is null || _viewer.MatchCount == 0)
            {
                // So mostra "nenhuma" depois de o usuario ter buscado algo.
                return string.IsNullOrWhiteSpace(_searchText) ? string.Empty : "nenhuma ocorrência";
            }

            return $"{_viewer.CurrentMatchNumber} de {_viewer.MatchCount}";
        }
    }

    public bool HasSelection => _viewer?.HasSelection ?? false;

    // -------------------------------------------------------------- estado ----

    public PdfViewerViewModel? Viewer
    {
        get => _viewer;
        private set
        {
            if (SetProperty(ref _viewer, value))
            {
                InvalidateValidationResult();
                OnPropertyChanged(nameof(HasDocument));
                OnPropertyChanged(nameof(IsDocumentViewActive));
                OnPropertyChanged(nameof(IsHomeViewActive));
                OnPropertyChanged(nameof(IsToolsViewActive));
                OnPropertyChanged(nameof(IsLeftRailVisible));
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                OnPropertyChanged(nameof(ZoomDisplayText));
                ToggleDiagnosticsCommand.NotifyCanExecuteChanged();
                PrintCommand.NotifyCanExecuteChanged();
                ToggleSplitViewCommand.NotifyCanExecuteChanged();
                if (value is not null)
                {
                    value.ReadingColors = ReadingColors;
                    value.GridSettings = _gridSettings;
                    value.KeyboardCursor = KeyboardCursor;
                    value.ShowComments = ShowComments;
                }

                if (value is null)
                {
                    // Sem documento nao ha diagnostico: fecha o painel.
                    IsDiagnosticsVisible = false;
                    IsCommentsPaneOpen = false;
                    IsFormsPaneOpen = false;
                    IsSecurityPaneOpen = false;
                    IsAutomationPaneOpen = false;
                    PageAnnotations.Clear();
                    FormFields.Clear();
                    SummaryCitations.Clear();
                    SelectedFormField = null;
                    RedactionSummaryText = string.Empty;
                    SignatureStatusText = string.Empty;
                    CompareSummaryText = string.Empty;
                    ActionWizardStatusText = string.Empty;
                    LocalSummaryText = string.Empty;
                }
            }
        }
    }

    public bool HasDocument => _viewer is not null;

    /// <summary>
    /// S25: texto da faixa "DOCUMENTO ASSINADO DIGITALMENTE", ou nulo.
    /// </summary>
    /// <remarks>
    /// A faixa vem do motor (<see cref="SignatureInfo.Faixa"/>), nunca de uma
    /// string solta na View — se a detecção não rodou, a faixa não existe, em vez
    /// de existir vazia e ocupar espaço na tela.
    /// </remarks>
    public string? FaixaAssinatura => !TemAssinatura ? null : string.Join(" ", new[]
    {
        _assinatura?.Faixa, _verifiedSignatureSummary,
        HasUnsavedEdits ? "O resultado se refere à revisão salva. Há alterações pendentes nesta aba." : null
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    /// <summary>S25: a faixa deve aparecer (atalho de visibilidade para o XAML).</summary>
    public bool TemAssinatura => _assinatura?.Assinado == true;

    /// <summary>Painel de miniaturas (S05).</summary>
    public ThumbnailsViewModel? Thumbnails
    {
        get => _thumbnails;
        private set => SetProperty(ref _thumbnails, value);
    }

    /// <summary>Numero digitado no campo "ir para pagina" da barra de status.</summary>
    public int? TargetPage
    {
        get => _targetPage;
        set
        {
            if (SetProperty(ref _targetPage, value))
            {
                _enteredPageAddress = null;
                OnPropertyChanged(nameof(PageAddress));
                GoToPageCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string PageAddress
    {
        get => _enteredPageAddress ?? _viewer?.CurrentPageLabel ?? "";
        set => SetProperty(ref _enteredPageAddress, value);
    }

    public bool CanInteract => !_disposed && !IsBusy && _publishedRevision is null;

    public bool IsBusy
    {
        get => _isBusy;
        private set { if (SetProperty(ref _isBusy, value)) NotifySessionCommands(); }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    internal void ReportBlockedLink() => StatusText = "A abertura do link foi bloqueada pelas preferências de acesso.";
    internal void ReportProtectedViewBlock(string message) => StatusText = message;

    // ------------------------------------------------- S08: classificacao ----

    /// <summary>Painel de diagnostico visivel (atalho F8).</summary>
    public bool IsDiagnosticsVisible
    {
        get => _isDiagnosticsVisible;
        private set
        {
            if (SetProperty(ref _isDiagnosticsVisible, value))
            {
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                if (value)
                {
                    ActiveInspectorTabIndex = 2;
                }
            }
        }
    }

    /// <summary>A classificacao ainda esta rodando (o pipeline abre em background).</summary>
    public bool IsClassifying
    {
        get => _isClassifying;
        private set => SetProperty(ref _isClassifying, value);
    }

    /// <summary>Classificacao da pagina que esta na tela (null antes de classificar).</summary>
    public PageClassification? CurrentPageClassification
    {
        get => _currentPageClassification;
        private set => SetProperty(ref _currentPageClassification, value);
    }

    private void ToggleDiagnostics()
    {
        IsDiagnosticsVisible = !IsDiagnosticsVisible;
        Diagnostics.CurrentPageIndex = (_viewer?.CurrentPage ?? 1) - 1;
    }

    /// <summary>
    /// Nivel de zoom escolhido na lista; <c>null</c> quando o zoom nao e um dos
    /// valores fixos (ajuste a largura/pagina ou Ctrl+roda).
    /// </summary>
    public int? SelectedZoomPreset
    {
        get => _selectedZoomPreset;
        set
        {
            if (value is null || _viewer is null)
            {
                return;
            }

            _viewer.SetZoom(value.Value * PdfViewerViewModel.ActualSizeScale / 100.0);
        }
    }

    // --------------------------------------------------------------- abrir ----

    /// <summary>Abre o arquivo escolhido pelo usuario.</summary>
    public async Task OpenAsync()
    {
        var path = _fileDialog.OpenPdf();
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        await OpenFileAsync(path);
    }

    /// <summary>Abre um caminho conhecido (usado tambem pelo argumento de linha de comando).</summary>
    public async Task OpenFileAsync(string path)
    {
        if (_disposed || IsBusy || !await ConfirmPendingEditsAsync()) return;
        await OpenDocumentAsync(path);
    }

    internal async Task EnableArchiveEditingAsync()
    {
        if (!CanInteract || Viewer is not { ArchiveReadLevel: not null } viewer) return;
        IsBusy = true;
        try
        {
            var view = CaptureView(viewer);
            using var disk = File.OpenRead(viewer.FilePath);
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(disk));
            if (!string.Equals(hash, viewer.BaselineSha256, StringComparison.OrdinalIgnoreCase))
            {
                StatusText = "O PDF mudou no disco. Recarregue o documento para editar a versão atual.";
                return;
            }
            if (await OpenDocumentAsync(viewer.FilePath, enableArchiveEditing: true) && Viewer is { } editable)
            {
                ApplyView(editable, view);
                ReadingMode = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText = ex.Message; }
        finally { IsBusy = false; }
    }

    internal async Task EnableProtectedViewAsync(bool trustParentFolder = false)
    {
        if (!CanInteract || Viewer is not { IsProtectedView: true } viewer) return;
        IsBusy = true;
        try
        {
            var view = CaptureView(viewer);
            using var disk = File.OpenRead(viewer.FilePath);
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(disk));
            if (!string.Equals(hash, viewer.BaselineSha256, StringComparison.OrdinalIgnoreCase))
            {
                StatusText = "O PDF mudou no disco. Recarregue o documento para abrir a versão atual.";
                return;
            }
            if (trustParentFolder && Path.GetDirectoryName(viewer.FilePath) is { Length: > 0 } folder)
            {
                if (History is not null &&
                    History.UpdateProtectedView(s => ProtectedViewPreferences.WithTrustedFolder(s, folder)))
                {
                    ProtectedViewDefaults = History.Read().ProtectedView;
                }
                else
                {
                    ProtectedViewDefaults = ProtectedViewPreferences.WithTrustedFolder(ProtectedViewDefaults, folder);
                }
            }
            if (await OpenDocumentAsync(viewer.FilePath, bypassProtectedView: true) && Viewer is { } unlocked)
            {
                ApplyView(unlocked, view);
                ReadingMode = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText = ex.Message; }
        finally { IsBusy = false; }
    }

    private async Task<bool> OpenDocumentAsync(string path, string? revisionPath = null, bool preserveSessionCheckpoint = false,
        bool publishedCheckpoint = true, string? entryEdit = null, SessionSegment? restore = null, bool enableArchiveEditing = false,
        bool bypassProtectedView = false)
    {
        var alreadyBusy = IsBusy;
        IsBusy = true;
        StatusText = $"Abrindo {Path.GetFileName(path)}...";
        PdfViewerViewModel? candidate = null;
        ThumbnailsViewModel? thumbnails = null;
        IPdfDocument? document = null;
        PdfDocumentSession? preparedSession = null;
        try
        {
            string? protectedReason = null;
            if (!bypassProtectedView && revisionPath is null && !IsFormPreview)
            {
                var decision = ProtectedViewPolicy.Evaluate(path, ProtectedViewDefaults);
                if (decision.IsProtected) protectedReason = decision.Reason;
            }
            string? archiveLevel = null;
            if (!enableArchiveEditing && protectedReason is null && revisionPath is null && !IsFormPreview)
            {
                try { archiveLevel = await Task.Run(() => PdfXmpPacket.ReadArchiveLevel(path)); }
                catch (Exception ex) { Log.Debug(ex, "Identificação PDF/A indisponível em {Arquivo}.", path); }
            }
            bool isRestricted = protectedReason is not null || archiveLevel is not null;
            var (caminho, aviso) = revisionPath is null && !isRestricted
                ? await OferecerCopiaEditavelAsync(path) : (path, (string?)null);
            path = caminho;
            if (aviso is null && DocumentHistory.Same(path, _viewer?.FilePath)) aviso = EditableCopyNotice;
            if (EditableCopyPreparer.EhCopiaTemporaria(path))
                aviso = "Cópia editável temporária. Ao salvar, escolha onde guardar o PDF.";
            var fileStamp = publishedCheckpoint ? ReadFileStamp(path) : null;
            document = await Task.Run(() => revisionPath is null
                ? _documentService.OpenSnapshot(path) : _documentService.OpenImmutableRevision(path, revisionPath));
            if (document.IsEncrypted)
            {
                var protection = await Task.Run(() => new PDFStudio.Security.PdfProtectionInspector().Inspect(path));
                if (!protection.SomenteAnexosCriptografados)
                    return !IsFormPreview && OpenProtectedDocument(path);
            }
            var stack = restore?.Stack ?? new CommandStack();
            var pages = restore?.Pages ?? new PageSequence(document.PageCount);
            candidate = new PdfViewerViewModel(document, new PageRenderService(document))
                { ArchiveReadLevel = archiveLevel, ProtectedViewReason = protectedReason, Stack = stack, ImageDialogs = _imageDialogs, TransferDraggedText = MoveTextBetweenPagesAsync,
                    TransferPageGeometry = PageInCurrentRevision, TransferTextToPosition = PositionTextOnPageAsync, PlaceTextAtPoint = PlaceTextAtPointAsync,
                    ResizeExistingParagraph = ResizeExistingParagraphAsync,
                    ShowComments = ShowComments, ShowConnectorLines = ShowConnectorLines, CommentStyles = CommentStyles };
            if (IsFormPreview) candidate.HighlightFormFields = _viewer?.HighlightFormFields ?? true;
            await candidate.OpenAsync();
            if (!IsFormPreview && !isRestricted)
            {
                thumbnails = new ThumbnailsViewModel(candidate, document, document.SourceSha256, pages);
                await thumbnails.LoadAsync();
            }
            var sourceForInspection = document.SourcePath;
            var (availability, signature, navigation) = await Task.Run(() =>
                (OcrModelLocator.Localizar(), DetectarAssinatura(sourceForInspection),
                 ReadDocumentNavigation(sourceForInspection, !preserveSessionCheckpoint && !IsFormPreview)));
            var (bookmarks, formFields, openingView) = navigation;

            var preSaveModel = (_viewer?.ObjectProvider as PdfDocumentObjectProvider)?.Document ?? _openReport?.Model;
            var preSavePages = _pages;
            var savedSourcePath = document.SourcePath;
            var savedDiskSha = publishedCheckpoint ? document.SourceSha256 : _lastKnownDiskSha256;
            var immutableSource = document.OwnsImmutableSnapshot;
            if (!preserveSessionCheckpoint || _session is null)
                preparedSession = await Task.Run(() => new PdfDocumentSession(savedSourcePath, path, stack, immutableSource));

            // Commit the new session only after all candidate resources are ready.
            var previousViewer = _viewer;
            var previousView = previousViewer is { } previous ? CaptureView(previous) : null;
            if (previousView is not null) History?.Remember(previousView);
            await CloseViewerAsync();
            if (_disposed) return false;
            _armazemS20c.LimparTudo();
            if (_stack is not null) _stack.Changed -= OnSessionChanged;
            _stack = stack;
            _stack.Changed += OnSessionChanged;
            _pages = pages;
            _lastKnownDiskSha256 = savedDiskSha;
            if (restore is not null && _session?.ActiveSegment == restore)
            {
                if (_activeTab is not null) _activeTab.JournaledText = null;
            }
            else if (preserveSessionCheckpoint && _session is not null)
            {
                _session.CommitSaveCheckpoint(savedSourcePath, path, preSaveModel, preSavePages, stack, immutableSource, publishedCheckpoint, entryEdit);
                if (publishedCheckpoint) _sessionRecovery?.MarkClean(_session.SessionId);
                if (_activeTab is not null) _activeTab.JournaledText = null;
            }
            else
            {
                if (_session is not null)
                {
                    _sessionRecovery?.RemoveSession(_session.SessionId);
                    _session.Dispose();
                }
                _session = preparedSession!;
                preparedSession = null;
            }
            _session.ActiveSegment.Pages = pages;
            _session.ActiveSegment.BaselinePageCount = candidate.PageCount;
            _session.ActiveSegment.BaselinePageSizes = candidate.PageSizes;
            _session.ActiveSegment.BaselinePageLabels = candidate.PageLabels;
            _assinatura = signature;
            _assinaturaConfirmada = false;
            EditableCopyNotice = aviso;
            _ocrDisponibilidade = availability;
            Viewer = candidate;
            Thumbnails = thumbnails;
            _ocrDocumento = document;
            if (_activeTab is null)
            {
                var tab = new DocumentTabItem(candidate.FilePath) { Viewer = candidate };
                Tabs.Add(tab);
                SetProperty(ref _activeTab, tab, nameof(ActiveTab));
            }
            else
            {
                _activeTab.Viewer = candidate;
                _activeTab.SyncMetadata(candidate.FilePath, HasUnsavedEdits);
            }
            if (publishedCheckpoint)
            {
                _activeTab.LastFileStamp = fileStamp;
                _activeTab.DiskChangeNotice = string.Empty;
            }
            candidate.PropertyChanged += OnViewerPropertyChanged;
            candidate.ScannedPagePointClicked += OnViewerScannedPagePointClicked;
            candidate.ScannedRegions = _painelRegioes;
            candidate.FormFieldInvoked += OnFormFieldInvoked;
            if (preserveSessionCheckpoint && previousView is not null) ApplyView(candidate, previousView);
            else if (!IsFormPreview)
            {
                PageDisplayPreferences.Read(History?.Read()).Apply(candidate, openingView);
                candidate.UseHandTool = GeneralDefaults.DefaultHandTool;
                candidate.DetectTextAddresses = GeneralDefaults.DetectTextAddresses;
            }
            var lastView = History?.Opened(CaptureView(candidate));
            if (!(preserveSessionCheckpoint && previousView is not null) && lastView is not null) ApplyView(candidate, lastView);
            candidate.RestoreNavigationHistory(preserveSessionCheckpoint ? previousViewer : null);
            var openedViewer = candidate;
            candidate = null;
            thumbnails = null;
            document = null;
            OnPropertyChanged(nameof(OcrTooltip));
            ActiveShellView = "Documento";
            _session.ActiveSegment.OriginalBookmarks = bookmarks;
            FormFields.Clear();
            foreach (var field in formFields) FormFields.Add(field);
            SelectedFormField = FormFields.FirstOrDefault();
            RefreshPageAnnotationsList();
            if (!IsFormPreview) StartSearchIndex(openedViewer.SourcePath, openedViewer.PageCount, openedViewer);
            if (restore?.Model is { } restoredModel)
            {
                openedViewer.RestoreSessionState(new PdfDocumentObjectProvider(restoredModel), stack);
                _activeTab.SegmentReports.TryGetValue(restore, out _openReport);
                if (_openReport is not null) Diagnostics.Load(_openReport.Classifications);
                IsClassifying = false;
                RefreshFormFieldsList();
                RefreshPageAnnotationsList();
                UpdateCurrentPageClassification();
            }
            else StartClassification(openedViewer.SourcePath, formFields);
            if (!IsFormPreview) CheckSignatureOnOpen();
            OnPropertyChanged(nameof(FaixaAssinatura));
            OnPropertyChanged(nameof(TemAssinatura));
            StatusText = BuildStatus();
            SyncZoomPreset();
            NotifySessionCommands();
            return true;
        }
        catch (PdfPasswordException ex)
        {
            Log.Warning(ex, "PDF protegido por senha: {Arquivo}", path);
            return !IsFormPreview && OpenProtectedDocument(path);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao abrir {Arquivo}", path);
            _dialogs.Show($"Não foi possível abrir “{Path.GetFileName(path)}”.\n\n{ex.Message}",
                "PDF Studio Local", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText = _viewer is null ? "Falha ao abrir o arquivo." : "O documento anterior continua aberto.";
            return false;
        }
        finally
        {
            preparedSession?.Dispose();
            thumbnails?.Dispose();
            if (candidate is not null) candidate.Dispose();
            else document?.Dispose();
            IsBusy = alreadyBusy;
        }
    }

    // ------------------------------------------------- S26b: copia editavel ----

    /// <summary>
    /// Mede o arquivo antes de abrir e, quando o gravador incremental o
    /// recusaria, oferece preparar a copia editavel com o qpdf embarcado.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que a pergunta vem na abertura.</b> O PDF com objetos comprimidos
    /// ABRE, deixa editar e deixa inserir texto; a recusa so aparecia no
    /// primeiro <c>Ctrl+S</c>, com o trabalho ja feito. A pergunta custa um
    /// dialogo uma vez; descobrir no Salvar custa o trabalho.
    /// </para>
    /// <para>
    /// <b>Nunca bloqueia a abertura.</b> Medicao impossivel (arquivo sumiu entre
    /// o dialogo e a leitura, permissao, qpdf ausente) devolve o caminho
    /// original: um passo OPCIONAL de preparo nao pode impedir de abrir um PDF.
    /// </para>
    /// <para>
    /// <b>Recusar tambem e resposta valida.</b> Quem diz "nao" continua lendo,
    /// exportando e imprimindo o original — mas a barra de status diz desde ja
    /// que o Salvar vai recusar, em vez de deixar a descoberta para o fim.
    /// </para>
    /// </remarks>
    /// <param name="path">Caminho pedido pelo usuario.</param>
    /// <returns>
    /// O caminho a abrir (a copia, quando preparada) e o aviso para a barra de
    /// status, ou <c>null</c> quando nao ha o que avisar.
    /// </returns>
    private async Task<(string Caminho, string? Aviso)> OferecerCopiaEditavelAsync(string path)
    {
        try
        {
            // Fora da thread de UI: a varredura le o arquivo inteiro, e num PDF
            // grande isso e dezenas de megabytes.
            var suporte = await Task.Run(() => _copiaEditavel.Avaliar(path)).ConfigureAwait(true);
            if (!suporte.TemCopiaEditavel)
            {
                return (path, null);
            }

            // Como no Acrobat: o usuário abre e edita, sem pergunta técnica no meio.
            // A cópia editável é preparada automaticamente; o original não é tocado.
            StatusText = $"Preparando a copia editavel de {Path.GetFileName(path)}...";
            var resultado = await Task.Run(() => _copiaEditavel.Preparar(path)).ConfigureAwait(true);
            if (!resultado.Preparada)
            {
                Log.Warning(
                    "Copia editavel nao preparada para {Arquivo}: {Motivo}", path, resultado.Motivo);
                _dialogs.Show(
                    $"Nao foi possivel preparar a copia editavel:\n\n{resultado.Motivo}\n\n" +
                    "O arquivo original sera aberto; editar nele funciona, mas o Salvar vai recusa-lo.",
                    "PDF Studio Local",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return (path, null);
            }

            return (resultado.Caminho,
                $"Cópia editável de {Path.GetFileName(path)}. Ctrl+S salva em {resultado.Caminho}.");
        }
        catch (Exception ex)
        {
            // Um preparo opcional nao pode derrubar a abertura. O original segue
            // sendo aberto, e a recusa do Salvar continua sendo a rede embaixo.
            Log.Warning(ex, "Falha ao oferecer a copia editavel de {Arquivo}.", path);
            return (path, null);
        }
    }

    // ------------------------------------------------------ S25: seguranca ----

    private bool OpenProtectedDocument(string path)
    {
        try
        {
            bool opened = _protectedEditor.OpenProtectedDocument(path);
            StatusText = opened ? "Editor do documento protegido fechado." : "Abertura cancelada.";
            return opened;
        }
        catch (Exception ex)
        {
            StatusText = "Falha ao abrir o documento protegido.";
            _dialogs.Show(ex.Message, "Documento protegido", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>
    /// Detecta assinatura no arquivo aberto e atualiza a faixa.
    /// </summary>
    /// <param name="path">Caminho do PDF aberto.</param>
    private static SignatureInfo? DetectarAssinatura(string path)
    {
        try
        {
            return new SignatureDetector().Detect(path);
        }
        catch (Exception ex)
        {
            // Nao detectar nao pode impedir de abrir: o arquivo ja esta na tela.
            // Fica registrado e a faixa simplesmente nao aparece.
            Log.Warning(ex, "Nao foi possivel verificar assinatura de {Arquivo}", path);
            return null;
        }
    }

    /// <summary>
    /// Antes de gravar: se o documento é assinado, exige confirmação explícita
    /// de que a assinatura será invalidada.
    /// </summary>
    /// <returns>Verdadeiro quando a gravação pode seguir.</returns>
    /// <remarks>
    /// Este é o ponto em que o <c>SignatureGate</c> do motor é consultado pela
    /// interface. O portão decide; a ViewModel só mostra o texto e devolve a
    /// escolha — a ordem "aviso antes de salvar" está no motor, não aqui, e por
    /// isso continua valendo para qualquer outro caminho de gravação que
    /// apareça.
    /// </remarks>
    private bool ConfirmarPerdaDeAssinatura()
    {
        var decisao = SignatureGate.Avaliar(_assinatura, _assinaturaConfirmada);
        if (decisao.PodeEditar)
        {
            return true;
        }

        var resposta = _dialogs.Show(
            (decisao.Aviso ?? "Este documento é assinado.") +
            "\n\nDeseja salvar as alterações?",
            "Documento assinado",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (resposta != MessageBoxResult.Yes)
        {
            StatusText = "Gravação cancelada: a assinatura seria invalidada";
            return false;
        }

        // Confirmou uma vez para ESTE documento. Reabrir zera (ver
        // OpenFileAsync), então confirmar aqui não vira licença permanente.
        _assinaturaConfirmada = true;
        return true;
    }

    /// <summary>
    /// S20c (pendência 2): confirmação para região editada sobre XObject
    /// compartilhado — a mesma invariante do portão do
    /// <see cref="PDFStudio.Core.Editing.IncrementalPatchWriter"/>, mas na
    /// interface: antes de fechar o viewer e gravar, pergunta se a troca deve
    /// valer para todas as páginas que desenham a mesma imagem.
    /// </summary>
    /// <param name="patchesS20c">Patches já montados a partir do armazém (com
    /// <c>AllowShared</c> falso) — usados aqui só para medir o maior fator de
    /// compartilhamento; a remontagem com a confirmação fica no chamador.</param>
    /// <returns>Verdadeiro quando a gravação pode seguir (com os patches
    /// possivelmente remontados).</returns>
    private MessageBoxResult EscolherAlcanceDaEdicao(IReadOnlyList<ScannedEditPatch> patchesS20c)
    {
        var quantas = patchesS20c.Where(p => p.SharedReferenceCount > 1).Max(p => p.SharedReferenceCount);
        return _dialogs.Show(
            $"A imagem aparece {quantas} vezes no documento. Aplicar a edição em todas as ocorrências?\n\n" +
            "Escolha Sim para alterar todas ou Não para alterar apenas a ocorrência editada.",
            "Imagem compartilhada entre páginas",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
    }

    // ------------------------------------------------- S08: classificacao ----

    /// <summary>
    /// Roda o pipeline de abertura (<b>integridade → segurança → varredura →
    /// classificação</b>) em background.
    /// </summary>
    /// <remarks>
    /// Em background porque o usuario ja pode rolar o documento enquanto a
    /// classificacao acontece. Falha aqui <b>nao</b> derruba o viewer: o
    /// documento continua navegavel e so o "OCR: ..." fica indefinido — que e o
    /// que o item 3 da S08 exige ("falha em uma etapa nao derruba as outras").
    /// </remarks>
    private void StartClassification(string path, IReadOnlyList<PdfFormField> formFields)
    {
        _classificationCancellation?.Cancel();
        _classificationCancellation?.Dispose();

        var cancellation = new CancellationTokenSource();
        _classificationCancellation = cancellation;

        _openReport = null;
        CurrentPageClassification = null;
        Diagnostics.Clear();
        IsClassifying = true;
        var ownerTab = _activeTab;
        if (ownerTab is not null)
        {
            ownerTab.IsClassifying = true;
        }

        _classificationTask = ClassifyInBackgroundAsync(path, ownerTab, _session?.ActiveSegment, formFields, cancellation.Token);
    }

    private async Task ClassifyInBackgroundAsync(string path, DocumentTabItem? ownerTab, SessionSegment? ownerSegment,
        IReadOnlyList<PdfFormField> formFields, CancellationToken cancellationToken)
    {
        try
        {
            var pipeline = new DocumentOpenPipeline();
            var report = await Task.Run(() => pipeline.Run(path, cancellationToken), cancellationToken)
                .ConfigureAwait(true);

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            if (report.Model is { } parsed)
                foreach (var field in formFields)
                    if (field.PageIndex >= 0 && field.PageIndex < parsed.Pages.Count)
                        parsed.Pages[field.PageIndex].FormFields.Add(field);

            if (ownerSegment is not null)
            {
                ownerSegment.Model = report.Model;
                ownerTab?.SegmentReports.AddOrUpdate(ownerSegment, report);
                var visibleSegment = ReferenceEquals(ownerTab, _activeTab) ? _session?.ActiveSegment : ownerTab?.Session?.ActiveSegment;
                if (!ReferenceEquals(ownerSegment, visibleSegment)) return;
            }

            if (!ReferenceEquals(ownerTab, _activeTab))
            {
                if (ownerTab is not null && Tabs.Contains(ownerTab))
                {
                    ownerTab.OpenReport = report;
                    if (report.Model is { } parkedModel)
                    {
                        if (ownerTab.Viewer is not null)
                        {
                            ownerTab.Viewer.ObjectProvider = new PdfDocumentObjectProvider(parkedModel);
                        }
                    }
                }

                return;
            }

            _openReport = report;

            // A analise chegou: o dialogo de compressao passa a ter sobre o que
            // estimar. Sem este aviso o item de menu ficaria desabilitado ate
            // algum outro evento mexer no CanExecute.
            CompressCommand.NotifyCanExecuteChanged();
            Diagnostics.Load(report.Classifications);
            UpdateCurrentPageClassification();

            // S09: o overlay de objetos precisa do modelo da analise. Ele chega
            // depois do documento ja estar na tela (a classificacao roda em
            // segundo plano), entao o provider e publicado aqui — ligar o modo
            // "Editar PDF" antes disso simplesmente nao desenha nada, e passa a
            // desenhar assim que o modelo fica pronto.
            if (_viewer is not null && report.Model is { } model)
            {
                _viewer.ObjectProvider = new PdfDocumentObjectProvider(model);
                PrepareScannedPageForEditing();
                RefreshPageAnnotationsList();
                RefreshFormFieldsList();
                NotifySessionCommands();
            }

            foreach (var stage in report.Stages)
            {
                Log.Information(
                    "Abertura de {Arquivo} — {Etapa}: {Status} ({Detalhe}).",
                    Path.GetFileName(path), stage.Stage, stage.Status, stage.Detail);
            }
        }
        catch (OperationCanceledException)
        {
            // Outro documento foi aberto: caminho normal.
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao classificar {Arquivo}.", path);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                if (ownerTab is not null)
                {
                    ownerTab.IsClassifying = false;
                }

                if (ReferenceEquals(ownerTab, _activeTab))
                {
                    IsClassifying = false;
                    StatusText = BuildStatus();
                }
            }
        }
    }

    private void UpdateCurrentPageClassification()
    {
        if (_viewer is null || _openReport is null)
        {
            CurrentPageClassification = null;
            return;
        }

        var index = _viewer.CurrentPage - 1;
        Diagnostics.CurrentPageIndex = index;

        CurrentPageClassification = index >= 0 && index < _openReport.Classifications.Count
            ? _openReport.Classifications[index]
            : null;

        // S27: a página corrente mudou (ou a classificação dela chegou). Se for
        // ambígua e o Jev estiver ativo, consulta em background; sem Jev é
        // no-op. A decisão chega depois e reescreve o trecho de OCR da barra.
        DespacharTriagemDaPaginaCorrente();
    }

    /// <summary>O trecho "OCR: ..." da barra de status (item 4 da S08).</summary>
    private string DescribeOcr()
    {
        if (IsClassifying)
        {
            return "OCR: analisando…";
        }

        var classification = _currentPageClassification;
        if (classification is null || classification.Kind == PageKind.Unknown)
        {
            return "OCR: indefinido";
        }

        // A confianca e uma razao medida (0..1) e sai como "92%". Nao usar ":P0":
        // a cultura invariante do .NET escreve "92 %" com espaco antes do sinal, e
        // o zoom logo ao lado e escrito "107%" — os dois lado a lado ficavam
        // inconsistentes. Medido com probe de cultura: invariant -> "92 %",
        // pt-BR -> "92%". O DoD da S08 pede literalmente "confiança 91%".
        // S27: quando o Jev afinou a decisão, o status diz — e mostra a
        // probabilidade calibrada dele, não a da heurística.
        if (_triagemAtual is { JevConsultado: true, Source: "jev" } decisao &&
            decisao.PageIndex == classification.PageIndex)
        {
            return decisao.RequiresOcr
                ? $"OCR recomendado (Jev, {decisao.Confidence * 100:0}%)"
                : $"OCR: não necessário (Jev, {decisao.Confidence * 100:0}%)";
        }

        return classification.RequiresOcr
            ? $"OCR recomendado (confiança {classification.Confidence * 100:0}%)"
            : "OCR: não necessário";
    }

    /// <summary>
    /// S27: consulta a triagem da página corrente em segundo plano. O resultado
    /// só sobrescreve a barra se a página ainda for a mesma (o usuário pode ter
    /// rolado enquanto o Jev respondia). Sem Jev configurado isto é um no-op
    /// barato — a decisão sai sincronamente da heurística.
    /// </summary>
    private async void DespacharTriagemDaPaginaCorrente()
    {
        var classificacao = _currentPageClassification;
        if (classificacao is null || !PageTriageService.Ambigua(classificacao))
        {
            return;
        }

        _triagemCancellation?.Cancel();
        _triagemCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _triagemCancellation = cancellation;

        try
        {
            var decisao = await _triagem.DecidirAsync(classificacao, cancellation.Token)
                .ConfigureAwait(true);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            _triagemAtual = decisao;
            StatusText = BuildStatus();
        }
        catch (OperationCanceledException)
        {
            // Página trocou ou documento fechou: caminho normal.
        }
    }

    internal Task ActivateFormButtonAsync(PdfFormField field)
    {
        if (Viewer is not { } active || !field.CanFill || !field.IsVisibleOnPage ||
            active.GetPageModel(field.PageIndex)?.FormFields.Contains(field) != true) return Task.CompletedTask;
        if (field.ButtonAction is not (PdfFormActionKind.HideFields or PdfFormActionKind.ShowFields))
        {
            active.ActivateFormButton(field);
            return Task.CompletedTask;
        }
        bool hide = field.ButtonAction == PdfFormActionKind.HideFields;
        string title = hide ? "Ocultar campos" : "Mostrar campos";
        return WithCurrentRevisionAsync(title, async (source, viewer) =>
        {
            if (!ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                int changed = await Task.Run(() => FormFieldVisibility.Apply(source, field.VisibilityTargets, hide, revision, default));
                if (changed == 0) { StatusText = "Nenhum campo precisou mudar de visibilidade."; return; }
                if (await AdoptEditedRevisionAsync(viewer, revision, title))
                    StatusText = hide ? $"Campos ocultados: {changed}." : $"Campos exibidos: {changed}.";
            }
            finally { DiscardRevision(revision); }
        });
    }

    private async void OnFormFieldInvoked(object? sender, (PdfFormField Field, bool Activate) e)
    {
        if (!ReferenceEquals(sender, Viewer) || !e.Field.CanFill) return;
        SelectedFormField = e.Field;
        IsFormsPaneOpen = true;
        ActiveInspectorTabIndex = 5;
        if (!e.Activate) return;
        if (e.Field.IsActionButton) await ActivateFormButtonAsync(e.Field);
        else if (e.Field.IsToggle)
        {
            FormFieldEditChecked = e.Field.NoToggleToOff || !e.Field.IsChecked;
        }
        else FocusFormValueRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnViewerScannedPagePointClicked(object? sender, (int PageIndex, double NormalizedX, double NormalizedY) e)
    {
        if (_disposed || _armazemS20c.Estado(e.PageIndex) is null)
        {
            return;
        }

        if (_painelRegioes.SelecionarPorPontoNormalizado(e.PageIndex, e.NormalizedX, e.NormalizedY))
        {
            ActiveInspectorTabIndex = 3;
            OnPropertyChanged(nameof(IsRightInspectorVisible));
        }
    }

    private void OnViewerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfViewerViewModel.HasUnsavedEdits))
        {
            InvalidateValidationResult();
            JournalPendingText();
        }
        if (e.PropertyName == nameof(PdfViewerViewModel.HasPendingScannedLayers))
            ScheduleLivePreview();
        if (e.PropertyName is nameof(PdfViewerViewModel.CurrentPage)
            or nameof(PdfViewerViewModel.Zoom)
            or nameof(PdfViewerViewModel.PageCount))
        {
            StatusText = BuildStatus();
            SyncZoomPreset();
            OnPropertyChanged(nameof(ZoomDisplayText));

            if (e.PropertyName == nameof(PdfViewerViewModel.CurrentPage) && _viewer is not null)
            {
                if (IsFormPreview && SelectedFormField?.PageIndex != _viewer.CurrentPage - 1)
                    SelectedFormField = FormFields.FirstOrDefault(f => f.PageIndex == _viewer.CurrentPage - 1 && f.IsVisibleOnPage && !f.IsFlattened);
                // O campo de pagina acompanha o documento quando ele rola.
                _targetPage = _viewer.CurrentPage;
                OnPropertyChanged(nameof(CurrentBookmark));
                OnPropertyChanged(nameof(TargetPage));
                _enteredPageAddress = null;
                OnPropertyChanged(nameof(PageAddress));

                // A barra de status e o painel F8 seguem a pagina que esta na tela.
                UpdateCurrentPageClassification();

                // S20c: as regiões são da página que o OCR leu — o painel
                // fecha (armadilha 6: pendência de uma página não pode ser
                // editada como se fosse da outra).
                _painelRegioes.Fechar();
                RefreshPageAnnotationsList();
                PrepareScannedPageForEditing();
            }
        }

        if (e.PropertyName is nameof(PdfViewerViewModel.MatchCount)
            or nameof(PdfViewerViewModel.CurrentMatchNumber)
            or nameof(PdfViewerViewModel.HasSelection))
        {
            // O contador "3 de 27" e o Ctrl+C dependem desses tres.
            OnPropertyChanged(nameof(MatchCount));
            OnPropertyChanged(nameof(CurrentMatchNumber));
            OnPropertyChanged(nameof(MatchSummary));
            OnPropertyChanged(nameof(HasSelection));

            NextMatchCommand.NotifyCanExecuteChanged();
            PreviousMatchCommand.NotifyCanExecuteChanged();
            CopyCommand.NotifyCanExecuteChanged();
        }

        // S11: a mensagem de edicao (aceito, recusado e por que) vai para a
        // barra de status, e um commit mexe na pilha de undo/redo.
        //
        // <b>`StatusText` e campo, nao propriedade calculada.</b> Ate a S11c o
        // caminho aqui era so `OnPropertyChanged(nameof(StatusText))`, que
        // <b>reexibe o valor antigo</b>: quem compoe a mensagem e `BuildStatus`,
        // e ela so era chamada na abertura, na busca e no zoom. Medido na
        // evidencia visual: depois de "Aplicar estilo" a barra continuava sem
        // mensagem nenhuma — e a pagina tambem nao muda (a gravacao e a S12),
        // entao o usuario aplicava uma cor e nao via nada acontecer em lugar
        // algum. Recalcular e o que faz o aviso aparecer.
        if (e.PropertyName is nameof(PdfViewerViewModel.EditMessage)
            or nameof(PdfViewerViewModel.HasUnsavedEdits)
            or nameof(PdfViewerViewModel.HasPendingScannedLayers))
        {
            StatusText = BuildStatus();
            NotifySessionCommands();
        }

        if (e.PropertyName is nameof(PdfViewerViewModel.IsEditMode)
            or nameof(PdfViewerViewModel.IsInsertMode))
        {
            OnPropertyChanged(nameof(IsRightInspectorVisible));
            if (_viewer?.IsInsertMode == true)
            {
                ActiveInspectorTabIndex = 1;
            }
            else if (_viewer?.IsEditMode == true)
            {
                ActiveInspectorTabIndex = 0;
                PrepareScannedPageForEditing();
            }
        }

        if (e.PropertyName is nameof(PdfViewerViewModel.EditMessage)
            or nameof(PdfViewerViewModel.IsEditingObject))
        {
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            SaveCommand.NotifyCanExecuteChanged();
            SaveAsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(NextUndoDescription));
            OnPropertyChanged(nameof(NextRedoDescription));
        }
    }

    // --------------------------------------------------------- S06: busca ----

    /// <summary>
    /// Cria o indice de busca do documento e comeca a construi-lo em background.
    /// </summary>
    /// <remarks>
    /// A indexacao nao bloqueia a abertura: o usuario ja ve e ja rola o
    /// documento enquanto as paginas sao lidas. Se ele buscar antes do fim, o
    /// <see cref="SearchAsync"/> espera a conclusao.
    /// </remarks>
    private void StartSearchIndex(string path, int pageCount, PdfViewerViewModel viewer)
    {
        try
        {
            var search = SearchFactoryForTest?.Invoke(path, pageCount) ?? CreateSearchService(path, pageCount, viewer);
            _search = search;
            if (_activeTab is not null) _activeTab.SearchRevision = viewer.SourceSha256;
            viewer.TextProvider = search;

            if (search.IsReady)
            {
                IsIndexing = false;
                IndexProgress = string.Empty;
                OnPropertyChanged(nameof(MatchSummary));
                return;
            }

            var cancellation = new CancellationTokenSource();
            _indexCancellation = cancellation;

            var progress = new Progress<(int Done, int Total)>(report =>
            {
                if (cancellation.IsCancellationRequested) return;
                if (ReferenceEquals(_search, search))
                {
                    IndexProgress = $"indexando {report.Done}/{report.Total}";
                    OnPropertyChanged(nameof(MatchSummary));
                }
                else
                {
                    var ownerTab = Tabs.FirstOrDefault(t => ReferenceEquals(t.Search, search));
                    if (ownerTab is not null)
                    {
                        ownerTab.IndexProgress = $"indexando {report.Done}/{report.Total}";
                    }
                }
            });

            IsIndexing = true;
            IndexProgressForTest?.Invoke(progress);
            _indexTask = IndexInBackgroundAsync(search, progress, cancellation.Token);
        }
        catch (Exception ex)
        {
            // Sem indice o documento continua utilizavel: so a busca fica
            // indisponivel. Nao e motivo para derrubar a janela.
            Log.Error(ex, "Nao foi possivel preparar a busca de {Arquivo}.", path);
            IsIndexing = false;
            IndexProgress = string.Empty;
        }
    }

    private static DocumentSearchService CreateSearchService(string path, int pageCount, PdfViewerViewModel viewer)
    {
        var extractor = new PdfPigTextExtractor(path, viewer.RetainCurrentRevision());
        SearchIndex? index = null;
        try
        {
            index = SearchIndex.OpenOrCreate(viewer.SourceSha256);
            return new DocumentSearchService(extractor, index, pageCount);
        }
        catch { index?.Dispose(); extractor.Dispose(); throw; }
    }

    private async Task IndexInBackgroundAsync(
        DocumentSearchService search,
        IProgress<(int Done, int Total)> progress,
        CancellationToken cancellationToken)
    {
        try
        {
            await search.BuildIndexAsync(progress, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Outro documento foi aberto: caminho normal.
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao indexar o documento para busca.");
        }
        finally
        {
            if (ReferenceEquals(_search, search) && !cancellationToken.IsCancellationRequested)
            {
                IsIndexing = false;
                IndexProgress = string.Empty;
                OnPropertyChanged(nameof(MatchSummary));
            }
            else if (!cancellationToken.IsCancellationRequested)
            {
                var ownerTab = Tabs.FirstOrDefault(t => ReferenceEquals(t.Search, search));
                if (ownerTab is not null)
                {
                    ownerTab.IsIndexing = false;
                    ownerTab.IndexProgress = string.Empty;
                }
            }
        }
    }

    /// <summary>
    /// Executa a busca. Espera o indice ficar pronto quando ele ainda esta
    /// sendo construido.
    /// </summary>
    public async Task SearchAsync()
    {
        if (_disposed || _viewer is null || _search is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SearchText))
        {
            _viewer.ClearSearchResults();
            OnPropertyChanged(nameof(MatchSummary));
            return;
        }

        var search = _search;
        var viewer = _viewer;
        try
        {
            IsBusy = true;
            StatusText = "Buscando...";

            if (!viewer.CommitPendingText()) { StatusText = "Revise o texto em edição antes de pesquisar."; return; }
            if (HasUnsavedEdits || viewer.SourceSha256 != viewer.BaselineSha256)
            {
                if (!await RefreshLivePreviewAsync(allowWhileBusy: true))
                {
                    StatusText = "Não foi possível pesquisar a revisão atual.";
                    return;
                }
            }
            if (_activeTab?.SearchRevision != viewer.SourceSha256)
            {
                _indexCancellation?.Cancel();
                await _indexTask;
                if (!ReferenceEquals(viewer, _viewer) || _disposed) return;
                _indexCancellation?.Dispose();
                _indexCancellation = null;
                viewer.TextProvider = null;
                await search.DisposeAsync();
                if (!ReferenceEquals(viewer, _viewer) || _disposed) return;
                _search = null;
                StartSearchIndex(viewer.SourcePath, viewer.PageCount, viewer);
                search = _search;
                if (search is null) { StatusText = "Não foi possível abrir a pesquisa da revisão atual."; return; }
            }
            await _indexTask.ConfigureAwait(true);
            if (!ReferenceEquals(_search, search) || _disposed) return;
            if (!search.IsReady) await search.BuildIndexAsync().ConfigureAwait(true);
            if (!ReferenceEquals(_search, search) || _disposed) return;
            var query = SearchText;
            var options = SearchDefaults;
            var hits = await Task.Run(() => search.Search(query, options.Limit, options.MatchCase, options.WholeWords));
            if (!ReferenceEquals(_search, search) || _disposed) return;
            viewer.SetSearchResults(hits);

            OnPropertyChanged(nameof(MatchCount));
            OnPropertyChanged(nameof(CurrentMatchNumber));
            OnPropertyChanged(nameof(MatchSummary));

            NextMatchCommand.NotifyCanExecuteChanged();
            PreviousMatchCommand.NotifyCanExecuteChanged();

            StatusText = hits.Count == options.Limit
                ? $"A busca atingiu o limite configurado de {options.Limit} ocorrência(s)."
                : BuildStatus();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha na busca do documento.");
            if (ReferenceEquals(_search, search) && !_disposed) StatusText = "Falha na busca";
        }
        finally
        {
            if (ReferenceEquals(_viewer, viewer) && !_disposed) IsBusy = false;
        }
    }

    internal Task TagSelectedTextAsync(string role)
    {
        if (IsReadOnlyDocument || _viewer is not { HasSelection: true } selected || _pages == null) return Task.CompletedTask;
        var bounds = selected.SelectedWordBounds();
        string expected = selected.SelectedText;
        var slices = selected.SelectedCharacterRanges();
        return WithCurrentRevisionAsync("Criar tag da seleção", async (path, viewer) =>
        {
            if (viewer != selected || selected.SelectedText != expected || !ConfirmarPerdaDeAssinatura()) return;
            var stack = _stack;
            var version = stack?.CurrentVersion;
            var (visible,visibleSlices) = MapSelectionToRevision(bounds,slices);
            var revision = TemporaryEditPath();
            try
            {
                await Task.Run(() => TextSelectionTags.Apply(path,revision,role,visible,expected,default,visibleSlices));
                if (_viewer == selected && _stack == stack && stack?.CurrentVersion == version &&
                    await AdoptEditedRevisionAsync(viewer,revision,"Criar tag da seleção"))
                    StatusText = $"Tag {role} criada. Use Salvar para gravá-la no PDF.";
            }
            finally { DiscardRevision(revision); }
        });
    }

    internal Task CopySelectionWithLayoutAsync(Action<FormattedSelection> copy)
    {
        if (_viewer is not { HasSelection: true } selected) return Task.CompletedTask;
        var bounds = selected.SelectedWordBounds();
        var slices = selected.SelectedCharacterRanges();
        string? cursorText = slices == null ? null : selected.SelectedText;
        return WithCurrentRevisionAsync("Copiar mantendo o layout", async (path, viewer) =>
        {
            if (viewer != selected) return;
            var (visible,visibleSlices) = MapSelectionToRevision(bounds,slices);
            var formatted = await Task.Run(() => FormattedSelection.Read(path,visible,default,visibleSlices,cursorText));
            if (formatted.Text.Length == 0) { StatusText = "A seleção não contém texto na revisão atual."; return; }
            copy(formatted);
            StatusText = "Texto copiado com a formatação e as colunas.";
        });
    }

    private (IReadOnlyDictionary<int,HashSet<PdfRect>>? Bounds, IReadOnlyDictionary<(int Page,PdfRect Bounds),WordSlice>? Slices)
        MapSelectionToRevision(IReadOnlyDictionary<int,HashSet<PdfRect>>? bounds,IReadOnlyDictionary<(int Page,PdfRect Bounds),WordSlice>? slices)
    {
        if (bounds == null || _pages == null) return (bounds,slices);
        var visible = new Dictionary<int,HashSet<PdfRect>>();
        Dictionary<(int Page,PdfRect Bounds),WordSlice>? visibleSlices = slices == null ? null : new();
        var pages = _pages.Visible;
        int current = SelectedPagePosition();
        foreach (var (source,words) in bounds)
        {
            var indexes = Enumerable.Range(0,pages.Count).Where(i => pages[i].SourceIndex == source).ToArray();
            int index = indexes.Length == 1 ? indexes[0] : indexes.Contains(current) ? current : -1;
            if (index < 0) throw new InvalidOperationException("Selecione as palavras na página de destino.");
            visible.Add(index,words);
            if (slices == null) continue;
            foreach (var rect in words)
                if (slices.TryGetValue((source,rect),out var part)) visibleSlices!.Add((index,rect),part);
        }
        return (visible,visibleSlices);
    }

    /// <summary>Ctrl+C: poe o texto selecionado na area de transferencia.</summary>
    private void CopySelection()
    {
        var text = _viewer?.SelectedText ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            StatusText = $"{text.Length} caractere(s) copiado(s)";
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            // A area de transferencia pode estar travada por outro processo.
            Log.Warning(ex, "Nao foi possivel acessar a area de transferencia.");
            StatusText = "Nao foi possivel copiar";
        }
    }

    private void GoToTargetPage()
    {
        if (_enteredPageAddress is { } input && _viewer is { } viewer)
        {
            string address = input.Trim();
            var label = viewer.PageLabels.FirstOrDefault(p => p.Value.Equals(address, StringComparison.OrdinalIgnoreCase));
            int page;
            if (!address.StartsWith('#') && label.Value is not null) page = label.Key + 1;
            else if (!int.TryParse(address.TrimStart('#'), out page) || page < 1 || page > viewer.PageCount)
            { StatusText = "Número ou rótulo de página não encontrado."; return; }
            _enteredPageAddress = null;
            viewer.GoToPage(page);
            OnPropertyChanged(nameof(PageAddress));
            return;
        }
        if (_targetPage is null || _viewer is null)
        {
            return;
        }

        _viewer.GoToPage(_targetPage.Value);
    }

    private void SyncZoomPreset()
    {
        if (_viewer is null)
        {
            return;
        }

        var percent = _viewer.ExactZoomPercent;
        var match = ZoomPresets.FirstOrDefault(preset => Math.Abs(preset - percent) < .005);
        SetProperty(ref _selectedZoomPreset, match == 0 ? null : match, nameof(SelectedZoomPreset));
    }

    private string BuildStatus()
    {
        if (_viewer is null)
        {
            return "Pronto";
        }

        // Formato do item 4 da S08: pagina, zoom e a decisao de OCR — o arquivo
        // vai no fim porque com varias janelas abertas ele ainda ajuda.
        var status = $"Página {_viewer.CurrentPage}/{_viewer.PageCount}" +
                     $"  ·  {_viewer.ZoomPercent}%" +
                     $"  ·  {DescribeOcr()}" +
                     $"  ·  {Path.GetFileName(_viewer.FilePath)}";

        // S11: a mensagem de edicao vem no fim, onde ha espaco. E ela que diz
        // se o commit foi aceito e, quando nao foi, por que — sem isso o
        // usuario digita, a pagina nao muda (a gravacao e a S12) e parece
        // que nada aconteceu.
        status = string.IsNullOrEmpty(_viewer.EditMessage)
            ? status
            : $"{status}  ·  {_viewer.EditMessage}";

        // S28 (orientacao de pagina escaneada, laudo do usuario 2026-09-22): o
        // modo "Editar PDF" nao tem objeto nenhum para oferecer numa pagina que
        // e uma fotografia — e o usuario conclui "o programa nao consegue ler".
        // A orientacao fica na barra, sempre que a pagina pede OCR, e diz os DOIS
        // caminhos: o OCR para editar o texto que existe (S20b/c) e o "Inserir
        // texto" para escrever num espaco livre (S11d, que funciona em qualquer
        // pagina). Some sozinha quando a pagina deixa de pedir OCR (depois do
        // salvar, o reanalise ve a camada pesquisavel).
        if (_currentPageClassification?.RequiresOcr == true)
        {
            status +=
                "  ·  Página escaneada/foto: rode o OCR para editar o texto existente, " +
                "ou arme \"Inserir texto\" e arraste a caixa num espaço livre";
        }

        return status;
    }

    private async Task CloseViewerAsync()
    {
        _signatureCheckCancellation?.Cancel();
        CancelLivePreview();
        var search = _search;
        var indexTask = _indexTask;
        var classificationTask = _classificationTask;
        _classificationTask = Task.CompletedTask;
        _search = null; // Late progress/completion belongs to the old session.
        _indexTask = Task.CompletedTask;
        // A indexacao escreve no banco do documento antigo: cancela antes de
        // soltar o objeto, senao ela continua rodando sobre um indice fechado.
        if (_indexCancellation is not null)
        {
            _indexCancellation.Cancel();
            _indexCancellation.Dispose();
            _indexCancellation = null;
        }

        IsIndexing = false;
        IndexProgress = string.Empty;

        // S20b: o OCR renderiza pelo documento antigo — cancela e solta a
        // referencia antes de o viewer ser descartado.
        if (_ocrCancellation is not null)
        {
            _ocrCancellation.Cancel();
            _ocrCancellation.Dispose();
            _ocrCancellation = null;
            OnPropertyChanged(nameof(IsOcrEmAndamento));
        }
        _ocrDocumento = null;
        OcrProgresso = string.Empty;

        // S20c: o painel mantém uma sessão com bitmap da página renderizada
        // pelo documento que acabou de fechar — descarta antes de soltar.
        _painelRegioes.Fechar();

        // S27: a triagem da página antiga não pode reescrever a barra do novo.
        if (_triagemCancellation is not null)
        {
            _triagemCancellation.Cancel();
            _triagemCancellation.Dispose();
            _triagemCancellation = null;
        }
        _triagemAtual = null;

        // A classificacao do documento antigo nao pode vazar para o novo.
        if (_classificationCancellation is not null)
        {
            _classificationCancellation.Cancel();
            _classificationCancellation.Dispose();
            _classificationCancellation = null;
        }

        _openReport = null;
        CurrentPageClassification = null;
        Diagnostics.Clear();
        IsClassifying = false;

        if (search is not null)
        {
            await search.DisposeAsync();
        }
        await Task.WhenAll(indexTask, classificationTask);

        if (_thumbnails is not null)
        {
            _thumbnails.Dispose();
            _thumbnails = null;
            Thumbnails = null;
        }

        if (_viewer is null)
        {
            return;
        }

        _viewer.PropertyChanged -= OnViewerPropertyChanged;
        _viewer.ScannedPagePointClicked -= OnViewerScannedPagePointClicked;
        _viewer.FormFieldInvoked -= OnFormFieldInvoked;
        var closing = _viewer;
        _viewer = null;
        await closing.DisposeAsync();

        OnPropertyChanged(nameof(MatchCount));
        OnPropertyChanged(nameof(CurrentMatchNumber));
        OnPropertyChanged(nameof(MatchSummary));
        SearchCommand.NotifyCanExecuteChanged();
    }

    public void Dispose() => _ = DisposeAsync();

    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null)
        {
            _disposed = true;
            IsBusy = true;
            _disposeTask = DisposeCoreAsync();
            _ = _disposeTask.ContinueWith(t => Log.Error(t.Exception, "Falha ao encerrar o documento."),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        return new ValueTask(_disposeTask);
    }

    private async Task DisposeCoreAsync()
    {
        if (History != null) History.DocumentPreferencesChanged -= ApplyDocumentPreferences;
        if (_appearance is not null) _appearance.Changed -= AppearanceChanged;
        _objectClipboard.Changed -= ClipboardChanged;
        if (_ownsClipboard) _objectClipboard.Dispose();
        await CloseSecondarySplitViewerAsync();
        if (_activeTab is not null)
        {
            Tabs.Remove(_activeTab);
            SetProperty(ref _activeTab, null, nameof(ActiveTab));
        }

        _publishedRevision?.Protection.Dispose();
        CancelLivePreview();
        if (_session is not null)
        {
            _sessionRecovery?.RemoveSession(_session.SessionId);
            _session.Dispose();
            _session = null;
        }
        await CloseViewerAsync();

        var remainingTabs = Tabs.ToArray();
        Tabs.Clear();
        foreach (var parked in remainingTabs)
        {
            await DisposeParkedTabAsync(parked);
        }

        // S20b: o motor carregou tres .onnx e ocupa memoria nativa — solta
        // quando a janela fecha (armadilha 4: "Lazy, unica, descartada com a
        // janela").
        if (_ocrMotor is not null && _ocrMotor.IsValueCreated)
        {
            (_ocrMotor.Value as IDisposable)?.Dispose();
        }
        _ocrMotor = null;
    }

    private async Task ExecuteSessionStep(SessionStepResult result, bool undo)
    {
        if (!result.Executed)
        {
            NotifySessionCommands();
            return;
        }

        InvalidateValidationResult();
        if (result.SwitchedSegment && _viewer is not null)
        {
            var segment = result.ActiveSegment;
            if (segment.BaselinePageCount > 0 && (!segment.BaselinePageSizes.SequenceEqual(_viewer.PageSizes) ||
                segment.BaselinePageLabels.Count != _viewer.PageLabels.Count ||
                segment.BaselinePageLabels.Any(pair => _viewer.PageLabels.GetValueOrDefault(pair.Key) != pair.Value)))
            {
                if (!await OpenDocumentAsync(_viewer.FilePath, segment.BaselinePdfPath, preserveSessionCheckpoint: true,
                    publishedCheckpoint: false, restore: segment))
                {
                    if (undo) _session?.Redo(); else _session?.Undo();
                    NotifySessionCommands();
                    return;
                }
                await RefreshLivePreviewAsync();
                NotifySessionCommands();
                return;
            }
            _suppressSessionChange = true;
            try
            {
                if (_stack is not null)
                {
                    _stack.Changed -= OnSessionChanged;
                }

                _stack = result.ActiveSegment.Stack;
                _stack.Changed += OnSessionChanged;
                _openReport = null;
                _activeTab?.SegmentReports.TryGetValue(result.ActiveSegment, out _openReport);
                if (_openReport is not null) Diagnostics.Load(_openReport.Classifications);
                else Diagnostics.Clear();
                UpdateCurrentPageClassification();
                CompressCommand.NotifyCanExecuteChanged();

                if (result.ActiveSegment.Pages is { } segPages && segPages.VisibleCount == _viewer.PageCount)
                {
                    _pages = segPages;
                    _thumbnails?.RestorePageSequence(segPages);
                }

                if (result.ActiveSegment.Model is { } model && model.PageCount == _viewer.PageCount)
                {
                    _viewer.RestoreSessionState(new PdfDocumentObjectProvider(model), _stack);
                }
                else
                {
                    _viewer.RestoreSessionState(null, _stack);
                }
            }
            finally
            {
                _suppressSessionChange = false;
            }

            RefreshFormFieldsList();
            RefreshPageAnnotationsList();
            OnPropertyChanged(nameof(Bookmarks));
            await RefreshLivePreviewAsync();
        }

        OnPropertyChanged(nameof(NextUndoDescription));
        OnPropertyChanged(nameof(NextRedoDescription));
        NotifySessionCommands();
    }

    /// <summary>
    /// Abre um rascunho recuperado do journal SQLite WAL após queda abrupta, mantendo
    /// o arquivo original intacto até que o usuário escolha salvar explicitamente.
    /// </summary>
    public async Task<bool> OpenRecoveredSessionAsync(SessionRecoveryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_disposed || IsBusy || !File.Exists(entry.SnapshotPdfPath))
        {
            return false;
        }

        string recovered;
        using var fallback = _sessionRecovery is null ? new SessionRecoveryStore(Path.GetDirectoryName(Path.GetDirectoryName(entry.SnapshotPdfPath))) : null;
        var store = _sessionRecovery ?? fallback!;
        IsBusy = true;
        try
        {
            recovered = await Task.Run(() => store.CreateRecoveredCopy(entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            StatusText = $"O rascunho continua disponível para recuperação. {ex.Message}";
            return false;
        }
        finally { IsBusy = false; }
        var opened = await OpenInNewTabCoreAsync(recovered, enableArchiveEditing: entry.PendingTextJson is not null);
        if (opened)
        {
            if (entry.PendingTextJson is { } json)
            {
                IsBusy = true;
                try
                {
                    await _classificationTask;
                    var draft = JsonSerializer.Deserialize<PendingTextDraft>(json);
                    if (draft is null) return false;
                    if (_viewer?.RestorePendingText(draft) != true || _activeTab?.JournaledText is null)
                    {
                        var textPath = Path.ChangeExtension(recovered, ".txt");
                        using var output = new FileStream(textPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                        using var writer = new StreamWriter(output);
                        writer.Write(draft.Text);
                        writer.Flush();
                        output.Flush(flushToDisk: true);
                        _dialogs.Show($"A cópia do PDF foi aberta. O texto digitado está em {textPath}. O rascunho permanece disponível no menu Arquivo.",
                            "Recuperar digitação", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK);
                        return true;
                    }
                }
                finally { IsBusy = false; }
            }
            store.RemoveSession(entry.SessionId);
            StatusText = $"Cópia recuperada em {recovered}";
        }

        return opened;
    }

    private void JournalPendingText(bool revisionPersisted = false)
    {
        if (_sessionRecovery is null || _viewer is null || _session is null || _activeTab is null) return;
        var draft = _viewer.CapturePendingText();
        var json = draft is null ? null : JsonSerializer.Serialize(draft);
        if (json == _activeTab.JournaledText) return;
        // Keep the last keystrokes until their applied PDF revision reaches disk.
        if (json is null && !revisionPersisted && _session.IsDirtyRelativeToDisk) return;
        try
        {
            _sessionRecovery.SetPendingText(_session.SessionId, _viewer.FilePath, _session.ActiveBaselinePath, json);
            if (json is null && !HasUnsavedEdits) _sessionRecovery.MarkClean(_session.SessionId);
            _activeTab.JournaledText = json;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning(ex, "Falha ao guardar digitação para recuperação.");
            StatusText = "O rascunho não pôde ser guardado para recuperação. Salve o documento.";
        }
    }

    private void ScheduleLivePreview(bool immediate = false)
    {
        if (_disposed || _viewer is null || _session is null || _publishedRevision is not null)
        {
            return;
        }

        if (immediate)
        {
            StopPreviewTimers();
            _ = RefreshLivePreviewAsync();
            return;
        }

        if (_livePreviewTimer is null)
        {
            _livePreviewTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            _livePreviewTimer.Tick += OnPreviewDue;
            _recoveryDeadline = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(_recoverySeconds) };
            _recoveryDeadline.Tick += OnPreviewDue;
        }

        _livePreviewTimer.Stop();
        _livePreviewTimer.Start();
        // Further edits postpone the idle preview, but keep the first edit's recovery deadline.
        _recoveryDeadline!.Start();
    }

    private PageGridSettings _gridSettings;
    private SpellingPreferences _spelling;
    public SpellingPreferences Spelling => _spelling;
    internal SearchPreferences SearchDefaults { get; private set; }
    internal MeasuringPreferences MeasuringDefaults { get; private set; }
    internal GeneralPreferences GeneralDefaults { get; private set; }
    internal UserIdentityPreferences UserIdentity { get; private set; }
    internal SignaturePreferences SignatureDefaults { get; private set; }
    internal ProtectedViewSettings ProtectedViewDefaults { get; private set; }
    internal ColorManagementPreferences ColorManagementDefaults { get; private set; }
    private bool _isRightToLeftUi;
    public bool IsRightToLeftUi
    {
        get => _isRightToLeftUi;
        private set => SetProperty(ref _isRightToLeftUi, value);
    }
    internal LanguagePreferences LanguageDefaults { get; private set; }
    internal ConvertPreferences ConvertDefaults { get; private set; }
    internal CatalogPreferences CatalogDefaults { get; private set; }

    private OcrRecognitionProfile MatchOcrProfile(string code)
    {
        var targetId = string.Equals(code, "eng", StringComparison.OrdinalIgnoreCase) ? "en" : "latin-fast";
        return OcrLanguages.FirstOrDefault(p => string.Equals(p.Id, targetId, StringComparison.OrdinalIgnoreCase))
            ?? OcrLanguages.FirstOrDefault(p => string.Equals(p.Id, "latin", StringComparison.OrdinalIgnoreCase))
            ?? OcrRecognitionProfile.Default;
    }
    private FullScreenPreferences _fullScreenDefaults;
    internal FullScreenPreferences FullScreenDefaults
    {
        get => _fullScreenDefaults;
        private set => SetProperty(ref _fullScreenDefaults, value);
    }
    private bool _offerSanitizedCopyOnClose, _sanitizeEmailAttachment;

    internal void ApplyDocumentPreferences(DocumentHistory.State state)
    {
        ApplyKeyboardCursor(state.KeyboardCursor);
        SetProperty(ref _singleKeyTools,state.SingleKeyTools,nameof(SingleKeyTools));
        ApplyReadingColors(ReadingPreferences.Read(state.ReadingOptions).Colors);
        ShowPageShadows = state.ShowPageShadows;
        _gridSettings = state.GridSettings;
        SetProperty(ref _spelling, state.Spelling, nameof(Spelling));
        SearchDefaults = SearchPreferences.Read(state.SearchOptions);
        MeasuringDefaults = state.Measuring;
        var previousGeneral = GeneralDefaults;
        GeneralDefaults = state.General;
        if (GeneralDefaults.DetectTextAddresses != previousGeneral.DetectTextAddresses)
        {
            if (_viewer != null) _viewer.DetectTextAddresses = GeneralDefaults.DetectTextAddresses;
            if (SecondaryViewer != null) SecondaryViewer.DetectTextAddresses = GeneralDefaults.DetectTextAddresses;
        }
        var previousIdentity = UserIdentity;
        UserIdentity = state.Identity;
        if (UserIdentity != previousIdentity)
        {
            if (string.IsNullOrWhiteSpace(_signatureContact) || _signatureContact == previousIdentity.Email)
                SignatureContact = UserIdentity.Email;
            if (string.IsNullOrWhiteSpace(state.CommentAuthor) && !string.IsNullOrWhiteSpace(UserIdentity.Name) &&
                (_commentAuthor == previousIdentity.Name || _commentAuthor == Environment.UserName))
                SetProperty(ref _commentAuthor, UserIdentity.Name, nameof(CommentAuthor));
        }
        var previousSignatures = SignatureDefaults;
        SignatureDefaults = state.Signatures;
        if (!Equals(SignatureDefaults, previousSignatures))
        {
            VerifySignaturesOnOpen = SignatureDefaults.VerifyOnOpen;
            SignatureDigest = SignatureDefaults.Digest;
            UseCompatibilitySignature = SignatureDefaults.UseCompatibilityFormat;
            if (_signatureReason == previousSignatures.DefaultReason || string.IsNullOrWhiteSpace(_signatureReason))
                SignatureReason = SignatureDefaults.DefaultReason;
            if (_signatureLocation == previousSignatures.DefaultLocation || string.IsNullOrWhiteSpace(_signatureLocation))
                SignatureLocation = SignatureDefaults.DefaultLocation;
            SignatureTimestampServerUrl = !string.IsNullOrWhiteSpace(SignatureDefaults.TimestampServerUrl)
                ? SignatureDefaults.TimestampServerUrl
                : SignatureDefaults.EffectiveTimestampUrl;
            IncludeSignatureTimestamp = SignatureDefaults.IncludeTimestampOnSign;
            SignatureVerificationTimeMode = SignatureDefaults.VerificationTimeMode;
        }
        ProtectedViewDefaults = state.ProtectedView;
        ColorManagementDefaults = state.ColorManagement;
        var previousLanguage = LanguageDefaults;
        LanguageDefaults = state.Language;
        PDFStudio.Core.Localization.LocalizationCatalog.SetLocale(LanguageDefaults.UiLanguage);
        IsRightToLeftUi = LanguageDefaults.IsRightToLeft;
        if (LanguageDefaults.DefaultOcrLanguage != previousLanguage.DefaultOcrLanguage)
            OcrLanguage = MatchOcrProfile(LanguageDefaults.DefaultOcrLanguage);
        ConvertDefaults = state.Convert;
        CatalogDefaults = state.Catalog;
        FullScreenDefaults = state.FullScreen;
        _offerSanitizedCopyOnClose = state.OfferSanitizedCopyOnClose;
        _sanitizeEmailAttachment = state.SanitizeEmailAttachment;
        BlockRiskyAttachments = state.TrustBlockRiskyAttachments;
        var fallbackAuthor = !string.IsNullOrWhiteSpace(UserIdentity.Name) ? UserIdentity.Name : Environment.UserName;
        var author = string.IsNullOrWhiteSpace(state.CommentAuthor) ? fallbackAuthor : state.CommentAuthor.Trim();
        SetProperty(ref _commentAuthor, author, nameof(CommentAuthor));
        SetProperty(ref _keepCommentTool, state.KeepCommentTool?.ValueKind == System.Text.Json.JsonValueKind.True, nameof(KeepCommentTool));
        if (SetProperty(ref _showConnectorLines, state.ShowConnectorLines, nameof(ShowConnectorLines)))
        {
            if (_viewer != null) _viewer.ShowConnectorLines = _showConnectorLines;
            if (SecondaryViewer != null) SecondaryViewer.ShowConnectorLines = _showConnectorLines;
        }
        if (_viewer != null) _viewer.GridSettings = _gridSettings;
        if (SecondaryViewer != null) SecondaryViewer.GridSettings = _gridSettings;
        int seconds = state.RecoverySeconds;
        if (seconds == _recoverySeconds) return;
        _recoverySeconds = seconds;
        if (_recoveryDeadline != null) _recoveryDeadline.Interval = TimeSpan.FromSeconds(seconds);
    }

    private void OnPreviewDue(object? sender, EventArgs e)
    {
        if (IsBusy || !_scheduledPreview.IsCompleted) return;
        StopPreviewTimers();
        _scheduledPreview = RefreshLivePreviewAsync();
    }

    private void StopPreviewTimers()
    {
        _livePreviewTimer?.Stop();
        _recoveryDeadline?.Stop();
    }

    private void CancelLivePreview()
    {
        StopPreviewTimers();
        if (_livePreviewCts is not null)
        {
            _livePreviewCts.Cancel();
            _livePreviewCts.Dispose();
            _livePreviewCts = null;
        }
    }

    private static int[] ResolveDirtyPageIndices(
        IReadOnlyList<TextEditPlan> plans,
        IReadOnlyList<PageModel> overlayPages,
        PageSequence? pages)
    {
        if (pages is { HasChanges: true })
        {
            return Array.Empty<int>();
        }

        if (plans.Count == 0 && overlayPages.Count == 0)
        {
            return Array.Empty<int>();
        }

        var result = new HashSet<int>();
        foreach (var overlay in overlayPages)
        {
            result.Add(overlay.PageIndex);
        }

        foreach (var plan in plans)
        {
            var pageIndex = plan.Insertion?.PageIndex
                ?? plan.Image?.Image.PageIndex
                ?? TryParsePageIndexFromId(plan.State.SourceStreamId);
            if (pageIndex < 0)
            {
                pageIndex = TryParsePageIndexFromId(plan.State.ObjectId);
            }

            if (pageIndex < 0)
            {
                return Array.Empty<int>();
            }

            result.Add(pageIndex);
        }

        return result.ToArray();
    }

    private static int TryParsePageIndexFromId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id[0] != 'p')
        {
            return -1;
        }

        var end = 1;
        while (end < id.Length && id[end] >= '0' && id[end] <= '9')
        {
            end++;
        }

        return end > 1 && int.TryParse(id.AsSpan(1, end - 1), out var pageIndex)
            ? pageIndex
            : -1;
    }

    private bool TryGetEditPlans(PdfViewerViewModel viewer, out IReadOnlyList<TextEditPlan> plans)
    {
        try { plans = viewer.GetDirtyEditPlans(); return true; }
        catch (InvalidOperationException ex)
        {
            plans = [];
            StatusText = $"As edições continuam abertas. {ex.Message}";
            return false;
        }
    }

    private async Task<bool> RefreshLivePreviewAsync(bool allowWhileBusy = false)
    {
        if (_disposed || (IsBusy && !allowWhileBusy) || _viewer is null || _session is null || _publishedRevision is not null)
        {
            return false;
        }

        var viewer = _viewer;
        var session = _session;
        var filePath = viewer.FilePath;
        CancelLivePreview();
        if (!TryGetEditPlans(viewer, out var plans)) return false;
        var overlayPages = viewer.GetOverlayPages();
        var pages = _pages;
        var dirtyPages = ResolveDirtyPageIndices(plans, overlayPages, pages);
        var bookmarks = HasBookmarkEdits ? Bookmarks.ToArray() : null;
        var layers = viewer.GetPendingScannedLayers();
        var scans = new ScannedEditStore();
        scans.Restore(_armazemS20c.Snapshot());
        var tab = _activeTab;
        var appliedDraft = viewer.CapturePendingText() is null ? tab?.JournaledText : null;

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _livePreviewCts = cts;

        try
        {
            var shouldPersistAutosave = plans.Count > 0 || overlayPages.Count > 0 || pages is { HasChanges: true } ||
                session.IsDirtyRelativeToDisk || bookmarks is not null || layers.Count > 0 || scans.TemDecisoes;
            var version = viewer.Stack?.CurrentVersion;
            var requests = CaptureWrittenShapeRequests(viewer,plans);
            var (previewDoc,shapes) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var raster = scans.TemDecisoes ? _documentService.Open(session.ActiveBaselinePath) : null;
                var changedScans = scans.MontarPatches((page, scale) => raster!.RenderPage(page, scale, token))
                    .Select(p => p with { IsolateImage = p.SharedReferenceCount > 1 }).ToArray();
                var revisionPath = session.MaterializeWorkingRevision(plans, allowSignatureLoss: true, overlayPages, pages,
                    RedactedPdfPublication.Rewrite, MergeScannedPatches(layers, changedScans), bookmarks);
                token.ThrowIfCancellationRequested();
                if (shouldPersistAutosave)
                {
                    _sessionRecovery?.UpsertAutosave(
                        session.SessionId,
                        filePath,
                        session.ActiveBaselinePath,
                        revisionPath, immutableRevision: true, appliedDraft, token);
                }
                else
                {
                    _sessionRecovery?.MarkClean(session.SessionId, preservePendingText: true, token);
                }

                Dictionary<TextObject,ModelQuad[]> shapes;
                try { shapes = ReadWrittenShapes(revisionPath,requests,token); }
                catch (Exception error) when (error is not OperationCanceledException && error is not OutOfMemoryException)
                {
                    System.Diagnostics.Trace.TraceWarning("Não foi possível medir os contornos da prévia: {0}",error.Message);
                    shapes = [];
                }
                return (_documentService.OpenImmutableRevision(filePath, revisionPath),shapes);
            }, token).ConfigureAwait(true);

            if (!token.IsCancellationRequested && tab is not null && tab.JournaledText == appliedDraft)
                tab.JournaledText = null;
            if (cts.IsCancellationRequested || _disposed || !ReferenceEquals(_viewer, viewer) || !ReferenceEquals(_session, session))
            {
                previewDoc.Dispose();
                return false;
            }

            viewer.SwapRenderDocument(previewDoc, scans.TemDecisoes ? null : dirtyPages);
            viewer.SetWrittenTextShapes(version,shapes);
            JournalPendingText(revisionPersisted: true);
            return true;
        }
        catch (OperationCanceledException)
        {
            // Prévia cancelada por nova edição ou salvamento — comportamento esperado.
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Prévia ao vivo ignorada para {Arquivo}.", filePath);
        }
        return false;
    }

    // ----------------------------------------- Fase 2: Impressão, Paleta, Abas, Split View & Dark Mode ----

    internal async Task<PdfViewerViewModel?> PrepareTextSearchAsync()
    {
        if (IsBusy || (_publishedRevision is not null && !await RetryPublishedOpenAsync()) ||
            _viewer is not { } viewer || !viewer.CommitPendingText()) return null;
        if (_pages?.HasChanges == true && _session is { } session)
        {
            // Each duplicate now gets its own text objects and search hits, even before Save.
            // The existing segment still owns its page commands for Undo.
            var position = SelectedPagePosition();
            string? revision = null;
            IsBusy = true;
            try
            {
                revision = await CreateCurrentRevisionAsync(viewer);
                if (revision is null) return null;
                var appliedDraft = _activeTab?.JournaledText;
                await Task.Run(() => _sessionRecovery?.UpsertAutosave(session.SessionId, viewer.FilePath,
                    session.ActiveBaselinePath, revision, immutableRevision: true, appliedDraft));
                if (!await OpenDocumentAsync(viewer.FilePath, revision, preserveSessionCheckpoint: true, publishedCheckpoint: false))
                    return null;
                viewer = _viewer!;
                viewer.GoToPage(Math.Clamp(position + 1, 1, viewer.PageCount));
            }
            catch (Exception ex) { StatusText = ex.Message; return null; }
            finally { DiscardRevision(revision); IsBusy = false; }
        }
        await _classificationTask;
        return _viewer == viewer && viewer.ObjectProvider is not null ? viewer : null;
    }

    private async Task<string?> CreateCurrentRevisionAsync(PdfViewerViewModel viewer)
    {
        var scanned = PrepareScannedPatches();
        if (scanned is null) return null;
        if (!TryGetEditPlans(viewer, out var plans)) return null;
        var overlays = viewer.GetOverlayPages();
        var baseline = _session?.ActiveBaselinePath ?? viewer.SourcePath;
        var pages = _pages;
        var bookmarks = Bookmarks.ToList();
        var writeOutlines = HasBookmarkEdits;
        var path = Path.Combine(Path.GetTempPath(), $"pdfstudio-preview-{Guid.NewGuid():N}.pdf");
        try
        {
            await Task.Run(() => new DocumentSaveTransaction().Save(baseline, path, plans, pages,
                scanned, permitirPerdaDeAssinatura: true, overlayPages: overlays, bookmarks: bookmarks, writeOutlines: writeOutlines,
                publishRedactions: RedactedPdfPublication.Rewrite));
            return path;
        }
        catch
        {
            DiscardRevision(path);
            throw;
        }
    }

    internal async Task<IReadOnlyList<PDFStudio.UI.Merge.CreatePdfItemViewModel>> CaptureOpenPdfsForMergeAsync(
        DirectoryInfo folder, CancellationToken token)
    {
        if (IsBusy) throw new InvalidOperationException("Aguarde a operação em andamento.");
        var initial = ActiveTab;
        var tabs = Tabs.Where(t => t == initial ? HasDocument : t.Viewer is not null).ToArray();
        var inputs = new List<PDFStudio.UI.Merge.CreatePdfItemViewModel>(tabs.Length);
        try
        {
            foreach (var tab in tabs)
            {
                token.ThrowIfCancellationRequested();
                SelectTab(tab);
                if (ActiveTab != tab || !CanInteract || _viewer is not { } viewer || !viewer.CommitPendingText())
                    throw new InvalidOperationException($"Revise a edição em andamento em {tab.Title}.");
                string path = Path.Combine(folder.FullName, $"{Guid.NewGuid():N}.pdf");
                string? revision = null;
                try
                {
                    if (HasUnsavedEdits)
                        revision = await CreateCurrentRevisionAsync(viewer) ?? throw new IOException($"Falha ao preparar {tab.Title}.");
                    using var lease = viewer.RetainCurrentRevision();
                    await using var source = File.OpenRead(revision ?? viewer.SourcePath);
                    await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                    await source.CopyToAsync(target, token);
                    inputs.Add(new() { Path = path, OriginalPath = viewer.FilePath, Kind = PDFStudio.Core.Merge.MergeItemKind.Pdf });
                }
                catch { File.Delete(path); throw; }
                finally { DiscardRevision(revision); }
            }
            token.ThrowIfCancellationRequested();
            return inputs;
        }
        catch
        {
            foreach (var input in inputs) File.Delete(input.Path);
            throw;
        }
        finally { SelectTab(initial); }
    }

    internal async Task EditInPdfCraftAsync(Func<string?, string?, string?> edit)
    {
        if (IsBusy || (_publishedRevision is not null && !await RetryPublishedOpenAsync()) ||
            (_viewer is not null && !_viewer.CommitPendingText())) return;
        string? temporary = null;
        string? saved;
        IsBusy = true;
        try
        {
            if (_viewer is { } viewer && HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
            }
            saved = edit(temporary ?? _session?.ActiveBaselinePath ?? _viewer?.SourcePath, _viewer?.FilePath);
        }
        catch (Exception ex) { _dialogs.Show(ex.Message, "Editar no PdfCraft"); return; }
        finally { DiscardRevision(temporary); IsBusy = false; }
        if (saved is not null) await OpenInNewTabAsync(saved);
    }

    internal Task ViewCurrentRevisionAsync(string title, Action<string, PdfViewerViewModel> view) =>
        WithCurrentRevisionAsync(title, (path, viewer) => { view(path, viewer); return Task.CompletedTask; });

    internal Task ReviewPrintCorrectionsAsync(Func<string,string,string,Task<bool>> review) =>
        WithCurrentRevisionAsync("Verificação de impressão",async (source,viewer) =>
        {
            var revision = TemporaryEditPath();
            try
            {
                var version = viewer.Stack?.CurrentVersion;
                if (!await review(source,viewer.FilePath,revision) || viewer != _viewer ||
                    version != viewer.Stack?.CurrentVersion || !ConfirmarPerdaDeAssinatura()) return;
                if (await AdoptEditedRevisionAsync(viewer,revision,"Corrigir para impressão")) StatusText = "Correções de impressão aplicadas.";
            }
            finally { DiscardRevision(revision); }
        });

    internal async Task<DocumentVersion?> SaveNamedVersionAsync(DocumentVersions store, string name, CancellationToken token)
    {
        DocumentVersion? captured = null;
        await WithCurrentRevisionAsync("Guardar versão", async (path, _) =>
            captured = await store.CaptureAsync(path, name, token));
        return captured;
    }

    internal IReadOnlyList<string> ReadUndoHistory() => _session?.UndoHistory() ?? [];

    internal async Task UndoThroughAsync(int count)
    {
        for (int i = 0; i < count && UndoCommand.CanExecute(null); i++)
            await UndoCommand.ExecuteAsync(null);
    }

    internal async Task<bool> RestoreNamedVersionAsync(DocumentVersions store, DocumentVersion version, CancellationToken token)
    {
        bool restored = false;
        await WithCurrentRevisionAsync("Restaurar versão", async (_, viewer) =>
        {
            if (!ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await store.ExtractAsync(version.Id, revision, token);
                restored = await AdoptEditedRevisionAsync(viewer, revision, $"Restaurar versão: {version.Name}");
            }
            finally { DiscardRevision(revision); }
        });
        return restored;
    }

    internal Task RemoveStandardIdentificationAsync(string standard) =>
        WithCurrentRevisionAsync("Remover identificação " + standard, async (source, viewer) =>
        {
            if (!ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await PdfXmpPacket.RemoveStandardIdentificationAsync(source, revision, standard, default);
                if (await AdoptEditedRevisionAsync(viewer, revision, "Remover identificação " + standard))
                    PdfAStatusText = StatusText = "Identificação " + standard + " removida.";
            }
            finally { DiscardRevision(revision); }
        });

    private int PageIndexInCurrentRevision(int original)
    {
        if (_pages?.HasChanges != true) return original;
        if (_thumbnails is not { } thumbnails) return -1;
        int selected = thumbnails.SelectedIndex;
        if (selected >= 0 && selected < thumbnails.Items.Count && thumbnails.Items[selected].PageIndex == original)
            return selected;
        return (thumbnails.Items.FirstOrDefault(p => p.PageIndex == original)?.DisplayNumber ?? 0) - 1;
    }

    internal async Task WithCurrentRevisionAsync(string title, Func<string, PdfViewerViewModel, Task> use, bool useViewerSnapshotWhenClean = false)
    {
        if (IsBusy || (_publishedRevision is not null && !await RetryPublishedOpenAsync()) ||
            _viewer is not { } viewer || !viewer.CommitPendingText()) return;
        string? temporary = null;
        IsBusy = true;
        try
        {
            if (HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
            }
            var baseline = useViewerSnapshotWhenClean ? viewer.SourcePath : _session?.ActiveBaselinePath ?? viewer.SourcePath;
            await use(temporary ?? baseline, viewer);
        }
        catch (Exception ex) { _dialogs.Show(ex.Message, title); }
        finally { DiscardRevision(temporary); IsBusy = false; }
    }

    private static string TemporaryEditPath() => Path.Combine(Path.GetTempPath(), $"pdfstudio-edicao-{Guid.NewGuid():N}.pdf");

    internal async Task<bool> SaveSanitizedCopyAsync()
    {
        if (IsBusy || _viewer == null || _fileDialog.SavePdfAs(SuggestCopyPath("-higienizado")) is not { Length: > 0 } destination) return false;
        if (Tabs.Any(tab => tab.FilePath is not null && DocumentHistory.Same(tab.FilePath, destination)))
        {
            StatusText = "Escolha outro nome. O arquivo de destino está aberto no editor.";
            return false;
        }
        bool saved = false;
        await WithCurrentRevisionAsync("Remover informações ocultas", async (source, _) =>
        {
            if (!ConfirmarPerdaDeAssinatura()) return;
            await PdfSanitization.SaveCopyAsync(source, destination, default);
            StatusText = $"Cópia higienizada e verificada em {destination}.";
            saved = true;
        });
        return saved;
    }

    internal Task ComposePdfEmailAsync(Func<string, string, Task<bool>> compose) => WithCurrentRevisionAsync("Anexar PDF ao e-mail", async (source, viewer) =>
    {
        if ((_sanitizeEmailAttachment || HasUnsavedEdits) && !ConfirmarPerdaDeAssinatura()) return;
        var name = Path.GetFileName(viewer.FilePath);
        var attachment = source;
        string? cleaned = null;
        try
        {
            if (_sanitizeEmailAttachment)
            {
                cleaned = TemporaryEditPath();
                await PdfSanitization.SaveCopyAsync(source, cleaned, default);
                attachment = cleaned;
                name = Path.GetFileNameWithoutExtension(name) + "-higienizado.pdf";
            }
            StatusText = await compose(attachment, name) ? "PDF anexado à mensagem." : "Composição de e-mail cancelada.";
        }
        finally { DiscardRevision(cleaned); }
    });

    internal Task SaveOptimizedCopyAsync(PdfOptimizationOptions options) => WithCurrentRevisionAsync("Salvar cópia otimizada", async (source, viewer) =>
    {
        if (_fileDialog.SavePdfAs(SuggestCopyPath("-otimizado")) is not { Length: > 0 } destination) return;
        if (Tabs.Any(tab => tab.FilePath is not null && DocumentHistory.Same(tab.FilePath, destination)))
        {
            StatusText = "Escolha outro nome para a cópia. O destino está aberto no editor.";
            return;
        }
        if (!ConfirmarPerdaDeAssinatura()) return;
        await PdfOptimizedCopy.WriteAsync(source, destination, options, default);
        StatusText = $"Cópia otimizada salva em {destination}.";
    });

    private Task ReduceFileSizeAsync() => WithCurrentRevisionAsync("Reduzir tamanho do PDF", async (source, viewer) =>
    {
        var destination = _fileDialog.SavePdfAs(Compression.CompressionOutput.SugerirCaminho(SuggestSavePath()));
        if (string.IsNullOrWhiteSpace(destination)) return;
        destination = Path.GetFullPath(destination);
        if (Tabs.Any(tab => tab.FilePath != null && string.Equals(Path.GetFullPath(tab.FilePath), destination, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = "Escolha outro nome para a cópia reduzida. O destino está aberto no editor.";
            return;
        }
        if (!ConfirmarPerdaDeAssinatura()) return;
        var staged = Path.Combine(Path.GetDirectoryName(destination)!, $".pdfstudio-compress-{Guid.NewGuid():N}.pdf");
        try
        {
            var result = await Task.Run(() =>
            {
                var model = new PdfAnalyzer().Analyze(source);
                var written = new Compression.CompressionWriter().Write(source, staged, model.Pages,
                    Compression.CompressionProfile.Balanced, compact: true);
                if (!written.Compacted) throw new IOException(written.CompactionNote);
                if (written.FileBytesSaved > 0) _documentService.Validate(staged);
                return written;
            });
            if (result.FileBytesSaved <= 0)
            {
                StatusText = "O perfil equilibrado não reduziu este arquivo. Nenhuma cópia criada.";
                return;
            }
            File.Move(staged, destination, overwrite: true);
            StatusText = $"Cópia reduzida em {result.FileReductionRatio:P0}, salva em {destination}.";
        }
        finally { DiscardRevision(staged); }
    });

    internal Task CopyPageSnapshotAsync(Func<BitmapSource, BitmapSource?> select, Action<BitmapSource> copy) =>
        WithSelectedPageAsync("Copiar área da página", (frame, _, _, _) =>
        {
            if (select(frame) is not { } selection) return;
            copy(selection);
            StatusText = $"Área copiada como imagem de {selection.PixelWidth} × {selection.PixelHeight} pixels.";
        });

    internal Task CreateHeadingBookmarksAsync(Func<IReadOnlyList<HeadingStyle>, IReadOnlyList<HeadingStyle>?>? selectStyles) =>
        WithCurrentRevisionAsync("Criar marcadores", async (source, viewer) =>
        {
            IReadOnlyList<HeadingStyle>? levels = null;
            if (selectStyles is not null)
            {
                var choices = await HeadingBookmarks.StylesAsync(source, default);
                if (choices.Count == 0) { StatusText = "A página não contém texto com estilos identificáveis."; return; }
                levels = selectStyles(choices);
                if (levels is null || levels.Count == 0) return;
            }
            if (!ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await HeadingBookmarks.GenerateAsync(source, revision, levels, default);
                if (await AdoptEditedRevisionAsync(viewer, revision, "Criar marcadores de títulos"))
                    StatusText = "Marcadores criados na seção Títulos.";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task PrintPageAreaAsync(Func<BitmapSource, Rect?> select) =>
        WithSelectedPageAsync("Imprimir área da página", (frame, document, page, viewer) =>
        {
            if (select(frame) is not { } fraction || fraction.IsEmpty || fraction.Width <= 0 || fraction.Height <= 0) return;
            var title = Path.GetFileName(viewer.FilePath);
            var request = new PrintRequest(title, PrintPageScope.CurrentPage, page + 1, Dpi: 300,
                Area: new PagePrintArea(fraction, viewer.ViewRotation));
            if (_printService.Print(document, request)) StatusText = $"Área da página {page + 1} enviada para impressão.";
        });

    internal Task EditXmpAsync(Func<string?, string?> edit) =>
        EditCatalogEntryAsync("Editar metadados XMP", edit, PdfXmpPacket.Read, PdfXmpPacket.Write);

    internal Task EditBaseAddressAsync(Func<string?, string?> edit) =>
        EditCatalogEntryAsync("Editar endereço base", edit, PdfBaseAddress.Read, PdfBaseAddress.Write);

    internal Task ShowDocumentPropertiesAsync(Func<string, string, Task<PdfPrintPreferences?>> show) =>
        WithCurrentRevisionAsync("Propriedades do documento", async (source, viewer) =>
        {
            if (await show(source, viewer.FilePath) is not { } settings || !ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await Task.Run(() => PdfPrintPreferences.Write(source, revision, settings, default));
                if (await AdoptEditedRevisionAsync(viewer, revision, "Editar preferências de impressão"))
                    StatusText = "Preferências de impressão aplicadas ao documento.";
            }
            finally { DiscardRevision(revision); }
        });

    private Task EditCatalogEntryAsync(string title, Func<string?, string?> edit, Func<string, string?> read,
        Action<string, string, string, CancellationToken> write) =>
        WithCurrentRevisionAsync(title, async (source, viewer) =>
        {
            string? current = await Task.Run(() => read(source));
            if (edit(current) is not { } next || next == (current ?? "") || !ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await Task.Run(() => write(source, revision, next, default));
                if (await AdoptEditedRevisionAsync(viewer, revision, title)) StatusText = title + " · alteração aplicada.";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task ChangePagePaperAsync(Func<PdfSize, int, int, PagePaper?> choose) =>
        WithCurrentRevisionAsync("Alterar tamanho da página", async (source, viewer) =>
        {
            int page = SelectedPagePosition();
            if (page < 0) return;
            using var document = _documentService.Open(source);
            var paper = choose(document.GetPageSize(page), page + 1, document.PageCount);
            if (paper is null || !ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await Task.Run(() => PdfPageResizing.Apply(source, revision, paper, default));
                if (await AdoptEditedRevisionAsync(viewer, revision, "Alterar tamanho da página"))
                    StatusText = $"Papel alterado para {paper.WidthMm:0.##} × {paper.HeightMm:0.##} mm em {paper.Pages.Count} página(s).";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task CropPageBySelectionAsync(Func<BitmapSource, Rect?> select) =>
        WithSelectedPageAsync("Recortar página", (frame, document, page, viewer) =>
        {
            if (_pages is not { } sequence || _stack is not { } stack) return;
            int id = sequence.Visible[page].Id;
            long version = stack.CurrentVersion;
            int rotation = viewer.ViewRotation;
            if (select(frame) is not { } choice || viewer != _viewer || stack.CurrentVersion != version) return;
            var area = Rect.Intersect(choice, new Rect(0, 0, 1, 1));
            if (area.IsEmpty || area.Width <= 0 || area.Height <= 0 || area == new Rect(0, 0, 1, 1)) return;
            var size = document.GetPageSize(page);
            var from = TextObjectHitTester.FromDisplayFraction(size, rotation, area.Left, area.Top);
            var to = TextObjectHitTester.FromDisplayFraction(size, rotation, area.Right, area.Bottom);
            var crop = document.DisplayToPage(page).TransformBounds(ModelBounds.FromEdges(from.X, from.Y, to.X, to.Y));
            stack.Push(new CropPageCommand(sequence, [id], crop));
            StatusText = $"Recorte aplicado à página {page + 1}.";
        });

    internal Task PlaceLibraryStampAsync(CustomStamp stamp, Func<BitmapSource, Rect?> select) =>
        WithSelectedRevisionPageAsync("Aplicar carimbo", async (frame, document, page, viewer) =>
        {
            var version = viewer.Stack?.CurrentVersion;
            if (select(frame) is not { } choice) return;
            var rect = Rect.Intersect(choice, new Rect(0, 0, 1, 1));
            if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0 || !ConfirmarPerdaDeAssinatura()) return;
            var size = document.GetPageSize(page);
            var a = TextObjectHitTester.FromDisplayFraction(size, viewer.ViewRotation, rect.Left, rect.Top);
            var b = TextObjectHitTester.FromDisplayFraction(size, viewer.ViewRotation, rect.Right, rect.Bottom);
            var revision = TemporaryEditPath();
            try
            {
                await stamp.PlaceAsync(document.SourcePath, page + 1, Math.Min(a.X,b.X), size.Height - Math.Max(a.Y,b.Y),
                    Math.Abs(b.X-a.X), Math.Abs(b.Y-a.Y), CommentAuthor, revision, default);
                if (viewer == _viewer && version == viewer.Stack?.CurrentVersion && await AdoptEditedRevisionAsync(viewer,revision,"Aplicar carimbo"))
                    StatusText = $"Carimbo “{stamp.Name}” aplicado à página {page+1}.";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task AddNavigationLinkAsync(Func<BitmapSource, (Rect Area, NamedPageAction Action)?> select) =>
        WithSelectedRevisionPageAsync("Criar link de navegação", async (frame, document, position, viewer) =>
        {
            if (select(frame) is { } selection)
                await SavePageLinkAsync(viewer, document, position, selection.Area, "Criar link de navegação",
                    (bounds, revision) => NamedPageLinks.Add(document.SourcePath, position, bounds, selection.Action, revision, default));
        });

    internal Task AddLayerLinkAsync(Func<BitmapSource, IReadOnlyList<PdfLayerChoice>, (Rect Area, PdfLayerAction Action)?> select) =>
        WithSelectedRevisionPageAsync("Criar link de camadas", async (frame, document, position, viewer) =>
        {
            var version = viewer.Stack?.CurrentVersion;
            var rotation = viewer.ViewRotation;
            var layers = await Task.Run(() => PdfLayerActions.List(document.SourcePath, default));
            if (viewer != _viewer || rotation != viewer.ViewRotation || version != viewer.Stack?.CurrentVersion || position != SelectedPagePosition()) return;
            if (layers.Count == 0) { StatusText = "Este documento não contém camadas."; return; }
            if (select(frame, layers) is { } choice)
                await SavePageLinkAsync(viewer, document, position, choice.Area, "Criar link de camadas",
                    (bounds, revision) => NamedPageLinks.AddLayers(document.SourcePath, position, bounds, choice.Action, revision, default));
        });

    internal Task AddArticleLinkAsync(Func<BitmapSource, IReadOnlyList<PdfArticle>, (Rect Area, ArticleLocation Location)?> select, string? articleFile = null) =>
        WithSelectedRevisionPageAsync("Criar link para artigo", async (frame, document, position, viewer) =>
        {
            var version = viewer.Stack?.CurrentVersion;
            int rotation = viewer.ViewRotation;
            if (articleFile != null && DocumentHistory.Same(articleFile, viewer.FilePath)) articleFile = null;
            var articles = await Task.Run(() => PdfArticles.Read(articleFile ?? document.SourcePath, default));
            if (viewer != _viewer || rotation != viewer.ViewRotation || version != viewer.Stack?.CurrentVersion || position != SelectedPagePosition()) return;
            if (articles.Count == 0) { StatusText = "O PDF não contém artigos com trechos de leitura."; return; }
            if (select(frame, articles) is { } selection)
            {
                string? relative = articleFile == null ? null : Path.GetRelativePath(Path.GetDirectoryName(viewer.FilePath)!, articleFile).Replace('\\', '/');
                if (relative?.Length > 2 && relative[1] == ':') relative = "/" + relative[0] + relative[2..];
                await SavePageLinkAsync(viewer, document, position, selection.Area, "Criar link para artigo",
                    (bounds, revision) => NamedPageLinks.Add(document.SourcePath, position, bounds, selection.Location, revision, default, articleFile, relative));
            }
        });

    internal async Task FollowArticleFileAsync(LinkedArticleFile link, string file)
    {
        if (IsBusy) return;
        var tab = Tabs.FirstOrDefault(t => DocumentHistory.Same(t.FilePath, file));
        if (tab is not null) SelectTab(tab);
        else if (!await OpenInNewTabAsync(file)) return;
        if (_viewer is not { } viewer || !DocumentHistory.Same(viewer.FilePath, file)) return;
        using var lease = viewer.RetainCurrentRevision();
        string source = viewer.SourcePath;
        var target = await Task.Run(() =>
        {
            var articles = PdfArticles.Read(source, default);
            var article = articles.FirstOrDefault(a => link.ThreadIndex is int index ? a.ThreadIndex == index : a.Title == link.Title);
            var passage = article?.Passages.FirstOrDefault(p => p.BeadIndex == link.BeadIndex);
            if (passage is null) return null;
            var box = PdfArticles.VisibleRegion(source, passage);
            if (box.Right <= box.Left || box.Bottom <= box.Top) return null;
            return new PdfLinkTarget(passage.Page - 1, 5, box.Left, box.Top, RegionWidth: box.Right - box.Left, RegionHeight: box.Bottom - box.Top);
        });
        if (viewer != _viewer || viewer.SourcePath != source) return;
        if (target is null) StatusText = "O trecho indicado pelo link não foi encontrado neste PDF.";
        else viewer.FollowDestination(target);
    }

    internal Task AddEmbeddedLinkAsync(Func<BitmapSource, IReadOnlyList<PdfPortfolio.Member>, (Rect Area, PdfPortfolio.Member Member, int Page)?> select) =>
        WithSelectedRevisionPageAsync("Criar link para PDF anexado", async (frame, document, position, viewer) =>
        {
            var version = viewer.Stack?.CurrentVersion;
            int rotation = viewer.ViewRotation;
            bool SamePage() => viewer == _viewer && position == SelectedPagePosition() &&
                version == viewer.Stack?.CurrentVersion && rotation == viewer.ViewRotation;
            var members = await Task.Run(() => PdfPortfolio.ListMembers(document.SourcePath, default)
                .Where(m => m.IsNamedAttachment && m.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToArray());
            if (!SamePage()) return;
            if (members.Length == 0) { StatusText = "O documento não contém PDFs na lista de anexos."; return; }
            if (select(frame, members) is not { } choice || !members.Contains(choice.Member)) return;
            string temp = TemporaryEditPath();
            try
            {
                await PdfPortfolio.ExtractAsync(document.SourcePath, choice.Member, temp, default);
                var count = await Task.Run(() =>
                {
                    using var attachment = _documentService.Open(temp);
                    return attachment.PageCount;
                });
                if (!SamePage()) return;
                if (choice.Page < 1 || choice.Page > count)
                {
                    StatusText = $"O anexo tem {count} página(s). Escolha uma página desse intervalo.";
                    return;
                }
                await SavePageLinkAsync(viewer, document, position, choice.Area, "Criar link para PDF anexado",
                    (bounds, revision) => NamedPageLinks.AddEmbedded(document.SourcePath, position, bounds, choice.Member.Key, choice.Page - 1, revision, default));
            }
            finally { DiscardRevision(temp); }
        });

    private async Task SavePageLinkAsync(PdfViewerViewModel viewer, IPdfDocument document, int position, Rect selection,
        string description, Action<ModelBounds, string> write)
    {
        var area = Rect.Intersect(selection, new Rect(0, 0, 1, 1));
        if (area.IsEmpty || area.Width <= 0 || area.Height <= 0 || !ConfirmarPerdaDeAssinatura()) return;
        var size = document.GetPageSize(position);
        var from = TextObjectHitTester.FromDisplayFraction(size, viewer.ViewRotation, area.Left, area.Top);
        var to = TextObjectHitTester.FromDisplayFraction(size, viewer.ViewRotation, area.Right, area.Bottom);
        var bounds = document.DisplayToPage(position).TransformBounds(ModelBounds.FromEdges(from.X, from.Y, to.X, to.Y));
        var revision = TemporaryEditPath();
        try
        {
            var version = viewer.Stack?.CurrentVersion;
            await Task.Run(() => write(bounds, revision));
            if (viewer == _viewer && version == viewer.Stack?.CurrentVersion && await AdoptEditedRevisionAsync(viewer, revision, description))
                StatusText = $"Link criado na página {position + 1}.";
        }
        finally { DiscardRevision(revision); }
    }

    internal Task MeasureDrawingAsync(Func<BitmapSource, string, int, PageGeometry, DrawingMeasurement?> select) =>
        WithSelectedRevisionPageAsync("Medir desenho", async (frame, document, position, viewer) =>
        {
            var size = document.GetPageSize(position);
            var version = viewer.Stack?.CurrentVersion;
            var geometry = viewer.GetRenderedPageGeometry(size);
            var measurement = select(frame, document.SourcePath, position + 1, geometry);
            if (measurement?.CanSave != true || viewer != _viewer || version != viewer.Stack?.CurrentVersion || !ConfirmarPerdaDeAssinatura()) return;
            string revision = TemporaryEditPath();
            try
            {
                await measurement.WriteAsync(document.SourcePath, position + 1, revision, CommentAuthor, default);
                bool calibration = measurement.Type is MeasurementType.Calibration or MeasurementType.ScaleRatio;
                if (viewer == _viewer && version == viewer.Stack?.CurrentVersion &&
                    await AdoptEditedRevisionAsync(viewer, revision, calibration ? "Calibrar escala da página" : "Inserir medida"))
                    StatusText = calibration ? $"Escala calibrada na página {position + 1}." : $"Medida inserida na página {position + 1}.";
            }
            finally { DiscardRevision(revision); }
        });

    private Task WithSelectedPageAsync(string title, Action<BitmapSource, IPdfDocument, int, PdfViewerViewModel> use) =>
        WithSelectedRevisionPageAsync(title, (frame, document, position, viewer) =>
        {
            use(frame, document, position, viewer);
            return Task.CompletedTask;
        });

    private Task WithSelectedRevisionPageAsync(string title, Func<BitmapSource, IPdfDocument, int, PdfViewerViewModel, Task> use) =>
        WithCurrentRevisionAsync(title, async (source, viewer) =>
        {
            int position = SelectedPagePosition();
            int rotation = viewer.ViewRotation;
            var stack = _stack;
            long? version = stack?.CurrentVersion;
            if (position < 0) return;
            using var document = _documentService.Open(source);
            using var layerPreview = viewer.RetainLayerPreview(document, out var preview);
            var frame = await Task.Run(() => PdfPrintService.Rotate(RenderRevisionPage(preview, position), rotation));
            if (viewer == _viewer && stack == _stack && version == stack?.CurrentVersion && position == SelectedPagePosition() && rotation == viewer.ViewRotation)
                await use(frame, document, position, viewer);
        });

    private static BitmapSource RenderRevisionPage(IPdfDocument document, int position)
    {
        var size = document.GetPageSize(position);
        double scale = Math.Min(2, 3600 / Math.Max(size.Width, size.Height));
        using var bitmap = document.RenderPage(position, scale);
        return SkiaBitmapConverter.ToBitmapSource(bitmap, 72 * scale, 72 * scale);
    }

    internal Task EditLinksAsync(LinkBatchAction action) =>
        WithCurrentRevisionAsync("Links do documento", async (source, viewer) =>
        {
            if (!ConfirmarPerdaDeAssinatura()) return;
            string revision = TemporaryEditPath();
            try
            {
                int count = await PdfLinkEditing.ApplyAsync(source, action, viewer.CurrentPage, revision, default);
                bool create = action == LinkBatchAction.DetectAddresses;
                if (count == 0)
                {
                    StatusText = create ? "Nenhum endereço novo para converter em link." : "Nenhum link para remover.";
                    return;
                }
                if (await AdoptEditedRevisionAsync(viewer, revision, create ? "Criar links de endereços" : "Remover links"))
                    StatusText = create ? $"Links criados: {count}." : $"Links removidos: {count}.";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task ReplacePagesAsync(string incoming, Func<int, int, int, PDFStudio.Core.Merge.PageReplacement?> select) =>
        WithCurrentRevisionAsync("Substituir páginas", async (source, viewer) =>
        {
            string file = DocumentHistory.Same(incoming, viewer.FilePath) ? source : incoming;
            int count = await Task.Run(() => { using var pdf = new PdfiumDocumentService().Open(file); return pdf.PageCount; });
            var edit = select(viewer.PageCount, viewer.CurrentPage, count);
            if (edit is null || !ConfirmarPerdaDeAssinatura()) return;
            string revision = TemporaryEditPath();
            try
            {
                await edit.WriteAsync(source, file, viewer.PageCount, count, revision, default);
                if (await AdoptEditedRevisionAsync(viewer, revision, "Substituir páginas")) StatusText = "Conteúdo das páginas substituído.";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task RecognizePagesAsync(Func<int, int, OcrPageSelection?> select,
        Batch.ReviewOcrPage? review = null) =>
        WithCurrentRevisionAsync("Reconhecer texto em páginas", async (source, viewer) =>
        {
            int count = _thumbnails?.Items.Count ?? viewer.PageCount;
            if (select(count, Math.Clamp(SelectedPagePosition() + 1, 1, count)) is not { } selection ||
                !ConfirmarPerdaDeAssinatura()) return;
            using var cancel = new CancellationTokenSource();
            string revision = TemporaryEditPath();
            _ocrCancellation = cancel;
            OnPropertyChanged(nameof(IsOcrEmAndamento));
            OcrCancelCommand.NotifyCanExecuteChanged();
            var progress = new Progress<int>(p =>
            {
                if (ReferenceEquals(_ocrCancellation, cancel)) OcrProgresso = $"Reconhecendo a página {p} de {count}…";
            });
            try
            {
                var result = await Batch.BatchOcr.RecognizePagesAsync(source, revision, selection.Pages, selection.Language, progress, cancel.Token,
                    selection.SkipTextPages, review, selection.RecognitionDpi, selection.Treatment);
                cancel.Token.ThrowIfCancellationRequested();
                if (result.Added == 0)
                {
                    StatusText = result.Searchable ? "As páginas selecionadas já contêm texto pesquisável." : "Nenhum texto reconhecido nas páginas selecionadas.";
                    return;
                }
                _ocrCancellation = null;
                if (await AdoptEditedRevisionAsync(viewer, revision, "Reconhecer texto em páginas"))
                    StatusText = $"OCR concluído. Páginas com novo texto pesquisável: {result.Added}.";
            }
            catch (OperationCanceledException) { StatusText = "Reconhecimento de texto cancelado."; }
            finally
            {
                if (ReferenceEquals(_ocrCancellation, cancel)) _ocrCancellation = null;
                OcrProgresso = string.Empty;
                OnPropertyChanged(nameof(IsOcrEmAndamento));
                OcrCancelCommand.NotifyCanExecuteChanged();
                DiscardRevision(revision);
            }
        });

    internal Task MigrateReviewCommentsAsync(string previous, Func<ReviewMigration,IReadOnlyDictionary<int,CommentDestination>?> choose) =>
        WithCurrentRevisionAsync("Transferir comentários", async (current, viewer) =>
        {
            if (IsReadOnlyDocument || !ConfirmarPerdaDeAssinatura()) return;
            if (DocumentHistory.Same(previous, viewer.FilePath))
                throw new IOException("Escolha a versão anterior. A aba aberta recebe os comentários.");
            using var held = File.OpenRead(previous);
            var plan = await Task.Run(() => new ReviewMigration(previous,current,default));
            if (plan.Pages.Count == 0) { StatusText = "A versão anterior não contém comentários para transferir."; return; }
            if (choose(plan) is not { } mapping) return;
            string revision = TemporaryEditPath();
            try
            {
                var result = await Task.Run(() => plan.Write(mapping,revision,default));
                if (result.Added > 0 && !await AdoptEditedRevisionAsync(viewer,revision,"Transferir comentários")) return;
                StatusText = $"{result.Added} comentário(s) transferido(s). {result.Existing} já presente(s).";
                if (result.WithoutTextAnchor > 0) StatusText += $" Confira a posição de {result.WithoutTextAnchor} comentário(s) sem texto correspondente.";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task ReviewCommentsAsync(Func<string, Task<int?>> select) =>
        WithCurrentRevisionAsync("Filtrar comentários", async (source, viewer) =>
        {
            if (await select(source) is int page) NavigateToRevisionPage(viewer, page);
        });

    internal Task ReadArticlesAsync(Func<string, IReadOnlyList<PdfArticle>, int?> choose) =>
        WithCurrentRevisionAsync("Ler artigos do PDF", async (source, viewer) =>
        {
            var articles = await Task.Run(() => PdfArticles.Read(source, default));
            if (choose(source, articles) is int page) NavigateToRevisionPage(viewer, page);
        });

    private void NavigateToRevisionPage(PdfViewerViewModel viewer, int page)
    {
        if (_thumbnails is { } panel && page > 0 && page <= panel.Items.Count)
        {
            panel.SelectedIndex = page - 1;
            if (panel.Items[page - 1].PageIndex >= 0) viewer.GoToPage(panel.Items[page - 1].PageIndex + 1);
        }
        else viewer.GoToPage(page);
    }

    internal Task FindDocumentContentAsync(Func<string, Task<DocumentContentSearch.Hit?>> select) =>
        WithCurrentRevisionAsync("Pesquisar no documento", async (source, viewer) =>
        {
            if (await select(source) is { Page: int page } hit)
            {
                NavigateToRevisionPage(viewer, page);
                StatusText = $"{hit.Source} na página {page} · {hit.Excerpt}";
            }
        });

    internal Task ManageAttachmentsAsync(Func<IReadOnlyList<PdfPortfolio.Member>, PdfPortfolio.AttachmentChange?> select) =>
        WithCurrentRevisionAsync("Gerenciar anexos", async (source, viewer) =>
        {
            var members = await Task.Run(() => PdfPortfolio.ListMembers(source, default));
            if (select(members) is not { } edit || !ConfirmarPerdaDeAssinatura()) return;
            string revision = TemporaryEditPath();
            try
            {
                await Task.Run(() => PdfPortfolio.EditAttachment(source, revision, edit, default));
                if (await AdoptEditedRevisionAsync(viewer, revision, "Gerenciar anexos")) StatusText = "Anexos atualizados.";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task FormatTextSelectionAsync(Func<IReadOnlyList<FormatParagraph>, string?, ParagraphFormatSelection?> select) =>
        WithCurrentRevisionAsync("Formatar trecho", async (source, viewer) =>
        {
            int page = viewer.CurrentPage;
            var paragraphs = await ParagraphFormatting.ReadAsync(source, page, default);
            if (paragraphs.Count == 0) { StatusText = "A página não tem parágrafos de texto editáveis."; return; }
            var selection = select(paragraphs, viewer.SelectedObject?.CurrentText ?? (viewer.HasSelection ? viewer.SelectedText : null));
            if (selection is null || !ConfirmarPerdaDeAssinatura()) return;
            string revision = TemporaryEditPath();
            try
            {
                await ParagraphFormatting.ApplyAsync(source, page, selection, revision, default);
                if (await AdoptEditedRevisionAsync(viewer, revision, "Formatar trecho")) StatusText = "Formatação aplicada ao trecho selecionado.";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task SelectAllDocumentTextAsync() =>
        WithCurrentRevisionAsync("Selecionar todo o texto", (path, viewer) => viewer.SelectAllTextAsync(path));

    private bool _recognizeScansOnExport;
    public bool RecognizeScansOnExport
    {
        get => _recognizeScansOnExport;
        set { if (SetProperty(ref _recognizeScansOnExport, value)) History?.SetExportOcr(value); }
    }
    internal int CurrentRevisionPageCount => _pages?.VisibleCount ?? _viewer?.PageCount ?? 0;

    private async Task<T> ExportWithOcrAsync<T>(string source, IReadOnlyList<int> pages, bool editable,
        Func<string, CancellationToken, Task<T>> export, CancellationToken token, Action<string> reportWarning)
    {
        token.ThrowIfCancellationRequested();
        if (!editable || !RecognizeScansOnExport) return await export(source, token);
        if (IsOcrEmAndamento) throw new InvalidOperationException("Aguarde o reconhecimento em andamento para exportar.");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        string revision = TemporaryEditPath();
        _ocrCancellation = cancel;
        OnPropertyChanged(nameof(IsOcrEmAndamento));
        OcrCancelCommand.NotifyCanExecuteChanged();
        try
        {
            var progress = new Progress<int>(page =>
            {
                if (ReferenceEquals(_ocrCancellation, cancel)) OcrProgresso = $"Preparando a página {page} para exportação…";
            });
            var recognized = await Batch.BatchOcr.PrepareExportCopyAsync(source, revision, pages, OcrLanguage, progress, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (recognized.UnreadPages.Count > 0)
                reportWarning("O OCR não encontrou texto nas páginas " + string.Join(", ", recognized.UnreadPages) + ".");
            return await export(recognized.Added > 0 ? revision : source, cancel.Token);
        }
        finally
        {
            _ocrCancellation = null;
            OcrProgresso = string.Empty;
            OnPropertyChanged(nameof(IsOcrEmAndamento));
            OcrCancelCommand.NotifyCanExecuteChanged();
            DiscardRevision(revision);
        }
    }

    internal Task ExportDocumentPagesAsync(PdfPageExportOptions options, string directory, CancellationToken token = default) =>
        WithCurrentRevisionAsync("Exportar páginas", async (source, viewer) =>
        {
            string? warning = null;
            int count = CurrentRevisionPageCount;
            var range = PDFStudio.Core.Split.PageRangeParser.Parse(string.IsNullOrWhiteSpace(options.Pages) ? $"1-{count}" : options.Pages, count);
            if (range.HasErrors) throw new ArgumentException(string.Join(Environment.NewLine, range.Errors));
            try
            {
                var folder = await ExportWithOcrAsync(source, range.Pages, PdfPageExport.IsTextFormat(options.Format),
                    (path, ct) => PdfPageExport.ExportAsync(path, viewer.FilePath, count, directory, options, ct, message => warning = message),
                    token, message => warning = message);
                StatusText = options.Format == "images" ? $"Imagens extraídas em {folder}" : $"Páginas exportadas em {folder}";
                if (warning != null) StatusText += ". " + warning;
            }
            catch (OperationCanceledException) { StatusText = "Exportação cancelada."; }
        });

    private async Task<bool> AdoptEditedRevisionAsync(PdfViewerViewModel viewer, string revision, string description)
    {
        if (IsReadOnlyDocument || _session is not { } session || viewer != _viewer) return false;
        var baseline = session.ActiveBaselinePath;
        var displayPath = viewer.FilePath;
        var pageNumber = viewer.CurrentPage;
        var draft = _activeTab?.JournaledText;
        if (!await OpenDocumentAsync(displayPath, revision, preserveSessionCheckpoint: true, publishedCheckpoint: false, entryEdit: description))
            return false;
        await Task.Run(() => _sessionRecovery?.UpsertAutosave(session.SessionId, displayPath, baseline, revision,
            immutableRevision: true, draft));
        await _classificationTask;
        _viewer?.GoToPage(pageNumber);
        return true;
    }

    private static void DiscardRevision(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Log.Warning(ex, "Não foi possível excluir a revisão temporária."); }
    }

    private async Task PrintCurrentDocumentAsync()
    {
        if (_viewer is null || _ocrDocumento is null || IsBusy) return;
        if (_publishedRevision is not null && !await RetryPublishedOpenAsync()) return;
        if (_viewer is not { } viewer || _ocrDocumento is not { } original || !viewer.CommitPendingText()) return;

        string? temporary = null;
        try
        {
            var title = Path.GetFileName(viewer.FilePath);
            var current = _pages is { HasChanges: true } && _thumbnails is { SelectedIndex: >= 0 } thumbs
                ? thumbs.SelectedIndex + 1 : viewer.CurrentPage;
            var request = new PrintRequest(title, PrintPageScope.All, current);
            IsBusy = true;
            bool printed;
            if (HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
                using var revision = _documentService.Open(temporary);
                printed = _printService.Print(revision, request);
            }
            else printed = _printService.Print(original, request);
            if (printed) StatusText = $"Impressão enviada: {title}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao imprimir {Arquivo}.", viewer.FilePath);
            _dialogs.Show($"Não foi possível imprimir o documento:\n\n{ex.Message}",
                "PDF Studio Local", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            DiscardRevision(temporary);
        }
    }

    private IReadOnlyList<CommandPaletteItem> BuildCommandPaletteItems() =>
    [
        new("open", "Abrir PDF...", "Arquivo", "Ctrl+O", OpenCommand),
        new("reload", "Recarregar a versão salva do PDF", "Arquivo", string.Empty, ReloadFileCommand),
        new("close-all", "Fechar todos os documentos", "Arquivo", string.Empty, CloseAllTabsCommand),
        new("open-tab", "Abrir em nova aba...", "Arquivo", "Ctrl+T", OpenNewTabCommand),
        new("save", "Salvar", "Arquivo", "Ctrl+S", SaveCommand),
        new("save-as", "Salvar como...", "Arquivo", string.Empty, SaveAsCommand),
        new("print", "Imprimir...", "Arquivo", "Ctrl+P", PrintCommand),
        new("undo", "Desfazer", "Editar", "Ctrl+Z", UndoCommand),
        new("redo", "Refazer", "Editar", "Ctrl+Y", RedoCommand),
        new("search", "Buscar no documento", "Exibir", "Ctrl+F", FocusSearchCommand),
        new("zoom-in", "Ampliar zoom", "Exibir", "Ctrl++", ZoomInCommand),
        new("zoom-out", "Reduzir zoom", "Exibir", "Ctrl+-", ZoomOutCommand),
        new("fit-width", "Ajustar à largura", "Exibir", string.Empty, FitWidthCommand),
        new("fit-height", "Ajustar à altura", "Exibir", string.Empty, FitHeightCommand),
        new("fit-page", "Ajustar à página", "Exibir", string.Empty, FitPageCommand),
        new("split-view", "Alternar visualização dividida (Split View)", "Exibir", string.Empty, ToggleSplitViewCommand),
        new("left-rail", "Alternar painel lateral de miniaturas", "Exibir", string.Empty, ToggleLeftRailCommand),
        new("dark-mode", "Alternar modo escuro da interface", "Exibir", string.Empty, ToggleDarkModeCommand),
        new("smart-dark", "Alternar modo escuro inteligente nas páginas", "Exibir", string.Empty, ToggleSmartPageInvertCommand),
        new("diagnostics", "Diagnóstico por página", "Exibir", "F8", ToggleDiagnosticsCommand),
        new("ocr-page", "Reconhecer texto da página (OCR)", "Documento", string.Empty, OcrPageCommand),
        new("ocr-regions", "Regiões da página escaneada", "Documento", "F9", AbrirPainelRegioesCommand),
        new("split-pdf", "Dividir PDF...", "Ferramentas", string.Empty, SplitCommand),
        new("create-pdf", "Criar / Juntar PDF...", "Ferramentas", string.Empty, CreatePdfCommand),
        new("compress-pdf", "Comprimir PDF...", "Ferramentas", string.Empty, CompressCommand),
        new("reduce-file-size", "Reduzir tamanho do PDF", "Ferramentas", string.Empty, ReduceFileSizeCommand),
        new("protect-pdf", "Proteger com senha...", "Ferramentas", string.Empty, ProtectPdfCommand),
        new("unprotect-pdf", "Remover senha...", "Ferramentas", string.Empty, UnprotectPdfCommand),
        new("batch", "Processar em lote...", "Ferramentas", string.Empty, BatchCommand),
        new("export-word-edit", "Exportar para Word (.docx) — Editável", "Exportar", string.Empty, ExportWordCommand),
        new("export-word-fidelity", "Exportar para Word (.docx) — Alta fidelidade", "Exportar", string.Empty, ExportWordFidelityCommand),
        new("export-excel", "Exportar tabelas para Excel (.xlsx)", "Exportar", string.Empty, ExportExcelCommand),
        new("export-ppt-fidelity", "Exportar para PowerPoint (.pptx) — Alta fidelidade", "Exportar", string.Empty, ExportPowerPointCommand),
        new("export-ppt-edit", "Exportar para PowerPoint (.pptx) — Editável", "Exportar", string.Empty, ExportPowerPointEditableCommand),
        new("view-home", "Início", "Navegação", string.Empty, ShowHomeViewCommand),
        new("view-tools", "Central de Ferramentas", "Navegação", string.Empty, ShowToolsCenterCommand),
        new("ann-highlight", "Destacar seleção / trecho", "Anotações", string.Empty, AddHighlightCommand),
        new("ann-underline", "Sublinhar seleção / trecho", "Anotações", string.Empty, AddUnderlineCommand),
        new("ann-strikeout", "Tachar seleção / trecho", "Anotações", string.Empty, AddStrikeOutCommand),
        new("ann-note", "Inserir Nota Adesiva", "Anotações", string.Empty, AddStickyNoteCommand),
        new("ann-freetext", "Adicionar caixa de comentário na página", "Anotações", string.Empty, AddFreeTextCommand),
        new("ann-stamp", "Carimbar página (Aprovado / Confidencial)", "Anotações", string.Empty, AddStampCommand),
        new("ann-rect", "Desenhar caixa de anotação", "Anotações", string.Empty, AddRectangleAnnotationCommand),
        new("bookmark-add", "Adicionar Marcador na página atual", "Marcadores", string.Empty, AddBookmarkCommand),
        new("stamp-headerfooter", "Aplicar Cabeçalho e Rodapé...", "Páginas", string.Empty, ApplyHeaderFooterCommand),
        new("stamp-watermark", "Aplicar Marca d'Água...", "Páginas", string.Empty, ApplyWatermarkCommand),
        new("stamp-bates", "Aplicar Numeração Bates...", "Páginas", string.Empty, ApplyBatesNumberingCommand),
        new("remove-bates", "Remover numeração Bates", "Páginas", string.Empty, RemoveBatesNumberingCommand),
        new("page-crop", "Recortar página (CropBox)", "Páginas", string.Empty, ApplyCropCurrentPageCommand),
        new("remove-white-margins", "Remover margens brancas da página", "Páginas", string.Empty, RemoveWhiteMarginsCommand),
        new("form-prepare", "Preparar Formulário (detectar campos)", "Formulários", string.Empty, PrepareFormCommand),
        new("form-add-text", "Adicionar campo de texto interativo", "Formulários", string.Empty, AddTextFormFieldCommand),
        new("form-add-rich-text", "Adicionar campo de texto formatado", "Formulários", string.Empty, AddRichFormFieldCommand),
        new("form-add-check", "Adicionar caixa de seleção (CheckBox)", "Formulários", string.Empty, AddCheckBoxFormFieldCommand),
        new("form-flatten", "Achatar formulário (Flatten)", "Formulários", string.Empty, FlattenFormsCommand),
        new("form-reset", "Restaurar valores padrão", "Formulários", string.Empty, ResetFormsCommand),
        new("fillsign-sig", "Preencher e Assinar: Inserir Rubrica", "Formulários", string.Empty, FillSignSignatureCommand),
        new("fillsign-check", "Preencher e Assinar: Marca ✓", "Formulários", string.Empty, FillSignCheckCommand),
        new("sec-sign-pfx", "Assinar Digitalmente com Certificado A1 (.pfx)", "Segurança", string.Empty, SignWithPfxCommand),
        new("sec-verify-sig", "Verificar Assinaturas Digitais (PAdES)", "Segurança", string.Empty, VerifyDigitalSignaturesCommand),
        new("sec-compare", "Comparar Documento com outro PDF...", "Ferramentas", string.Empty, CompareWithAnotherPdfCommand),
        new("print-separations", "Exportar chapas CMYK e cores especiais", "Impressão", string.Empty, ExportSeparationsCommand),
        new("sec-audit", "Verificar tarjas falsas", "Segurança", string.Empty, AuditRedactionsCommand),
        new("sec-pdfa-check", "Validar conformidade PDF/A ou PDF/UA", "Conformidade", string.Empty, ValidatePdfAComplianceCommand),
        new("sec-pdfa-convert", "Aplicar metadados PDF/A-2b", "Conformidade", string.Empty, ConvertToPdfAComplianceCommand),
        new("auto-wizard", "Executar Action Wizard (Fluxo Automatizado)", "Automação", string.Empty, RunActionWizardCommand),
        new("auto-summary", "Resumo & Assistente Local Offline (IA)", "Automação", string.Empty, GenerateLocalSummaryCommand),
        new("icon-customize", "Aplicar Ícone Personalizado na Janela", "Personalização", string.Empty, ApplyCustomIconCommand),
        new("quick-install", "Executar Instalador Rápido Local", "Instalação", string.Empty, RunQuickInstallerCommand),
    ];

    private void ToggleCommandPalette()
    {
        IsCommandPaletteOpen = !IsCommandPaletteOpen;
    }

    private void RefreshCommandPaletteFilter()
    {
        var items = CommandPaletteFilter.Filter(_allPaletteItems, _commandPaletteQuery);
        FilteredCommandPaletteItems = items;
        SelectedCommandPaletteItem = items.Count > 0 ? items[0] : null;
    }

    private void ExecuteCommandPaletteItem(CommandPaletteItem? item)
    {
        var target = item ?? SelectedCommandPaletteItem ?? _filteredPaletteItems.FirstOrDefault();
        if (target is null || !target.Command.CanExecute(null))
        {
            return;
        }

        IsCommandPaletteOpen = false;
        target.Command.Execute(null);
    }

    private async Task OpenNewTabFromDialogAsync()
    {
        var path = _fileDialog.OpenPdf();
        if (!string.IsNullOrEmpty(path))
        {
            await OpenInNewTabAsync(path);
        }
    }

    /// <summary>Abre um PDF em uma nova aba preservando as abas já abertas e suas sessões vivas.</summary>
    public Task<bool> OpenInNewTabAsync(string path) => OpenInNewTabCoreAsync(path, enableArchiveEditing: false);

    private async Task<bool> OpenInNewTabCoreAsync(string path, bool enableArchiveEditing)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_disposed || IsBusy)
        {
            return false;
        }

        var previousTab = _activeTab;
        if (previousTab is not null)
        {
            ParkActiveTab(previousTab);
        }

        var opened = await OpenDocumentAsync(path, enableArchiveEditing: enableArchiveEditing);
        if (previousTab is not null && Tabs.Contains(previousTab) && _activeTab is null)
        {
            ActivateTab(previousTab);
        }

        return opened;
    }

    internal async Task OpenDroppedPdfFilesAsync(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            if (_disposed || IsBusy) return;
            var open = Tabs.FirstOrDefault(tab => DocumentHistory.Same(tab.FilePath, path));
            if (open is not null) SelectTab(open);
            else await OpenInNewTabAsync(path);
        }
    }

    internal async Task<bool> MoveTabToWindowAsync(DocumentTabItem tab, MainViewModel destination)
    {
        if (_disposed || destination._disposed || IsBusy || destination.IsBusy ||
            ReferenceEquals(this, destination) || !Tabs.Contains(tab)) return false;
        if (tab != _activeTab) SelectTab(tab);
        if (tab != _activeTab || _viewer is null) return false;
        IsBusy = destination.IsBusy = true;
        try
        {
            await Task.WhenAll(_classificationTask, _indexTask);
            if (_disposed || destination._disposed || _activeTab != tab) return false;
            if (IsSplitViewActive) await CloseSecondarySplitViewerAsync();
            if (!await FlushPreviewForTransferAsync() || !await destination.FlushPreviewForTransferAsync())
            {
                StatusText = "Não foi possível preparar as alterações para mover a aba. Tente novamente.";
                return false;
            }
            if (_disposed || destination._disposed || _activeTab != tab) return false;
            var index = Tabs.IndexOf(tab);
            if (destination._activeTab is { } other) destination.ParkActiveTab(other);
            ParkActiveTab(tab);
            Tabs.Remove(tab);
            destination.Tabs.Add(tab);
            destination.ActivateTab(tab);
            destination.ActiveShellView = "Documento";
            if (Tabs.Count > 0) ActivateTab(Tabs[Math.Min(index, Tabs.Count - 1)]);
            else
            {
                OnPropertyChanged(nameof(Viewer));
                OnPropertyChanged(nameof(HasDocument));
                OnPropertyChanged(nameof(Thumbnails));
                OnPropertyChanged(nameof(IsLeftRailVisible));
                OnPropertyChanged(nameof(IsRightInspectorVisible));
                OnPropertyChanged(nameof(Bookmarks));
                FormFields.Clear();
                SelectedFormField = null;
                ActiveShellView = "Inicio";
                StatusText = "Documento movido para outra janela.";
                NotifySessionCommands();
            }
            return true;
        }
        finally { IsBusy = destination.IsBusy = false; }
    }

    private async Task<bool> FlushPreviewForTransferAsync()
    {
        await _scheduledPreview;
        if (_livePreviewTimer?.IsEnabled != true) return true;
        if (await RefreshLivePreviewAsync(allowWhileBusy: true)) return true;
        ScheduleLivePreview();
        return false;
    }

    private void SelectTab(DocumentTabItem? target)
    {
        if (target is null || _disposed || IsBusy || ReferenceEquals(target, _activeTab) || !Tabs.Contains(target))
        {
            return;
        }

        var previous = _activeTab;
        if (previous is not null)
        {
            ParkActiveTab(previous);
        }

        if (_isSplitViewActive && !_ownsSecondaryViewer && ReferenceEquals(_secondaryViewer, target.Viewer))
        {
            SecondaryViewer = previous?.Viewer;
            if (_secondaryViewer is null)
            {
                IsSplitViewActive = false;
            }
        }

        ActivateTab(target);
    }

    private static DocumentView CaptureView(PdfViewerViewModel viewer) =>
        new(viewer.FilePath, viewer.CurrentPage, viewer.Zoom, viewer.ZoomMode, viewer.DisplayMode, !viewer.ShowPageGaps,
            viewer.UseHandTool, viewer.ShowGrid, viewer.SnapToGrid, viewer.ShowRulers, viewer.ShowPointerCoordinates, viewer.ViewRotation,
            viewer.Guides.Count == 0 ? null : viewer.Guides.ToArray(), viewer.ShowGuides, viewer.SnapToGuides, viewer.DetectTextAddresses, viewer.ShowCoverPage);

    private static void ApplyView(PdfViewerViewModel viewer, DocumentView view)
    {
        viewer.DisplayMode = view.Display;
        viewer.ShowCoverPage = view.ShowCoverPage;
        viewer.ViewRotation = view.Rotation;
        viewer.ShowPageGaps = !view.HidePageGaps;
        viewer.UseHandTool = view.HandTool;
        viewer.SnapToGrid = view.SnapToGrid;
        viewer.ShowGrid = view.Grid;
        viewer.ShowRulers = view.Rulers;
        viewer.SetGuides(view.Guides ?? []);
        viewer.ShowGuides = view.ShowGuides;
        viewer.SnapToGuides = view.SnapToGuides;
        viewer.ShowPointerCoordinates = view.Coordinates;
        viewer.DetectTextAddresses = view.DetectTextAddresses;
        switch (view.Mode)
        {
            case PdfZoomMode.FitWidth: viewer.FitWidth(); break;
            case PdfZoomMode.FitHeight: viewer.FitHeight(); break;
            case PdfZoomMode.FitPage: viewer.FitPage(); break;
            default: if (double.IsFinite(view.Zoom)) viewer.SetZoom(view.Zoom, rebuildNow: true); break;
        }
        viewer.GoToPage(view.Page);
    }

    internal void RememberOpenTabs(string? selected = null)
    {
        History?.RememberSession(Tabs.Where(tab => tab.Viewer is not null).Select(tab => CaptureView(tab.Viewer!)).ToList(),
            selected ?? ActiveTab?.FilePath);
    }

    internal async Task RestoreOpenTabsAsync(DocumentHistory.State history)
    {
        if (IsBusy || !history.Enabled) return;
        var skipped = 0;
        foreach (var view in history.Tabs)
        {
            if (_disposed) return;
            if (Tabs.Any(t => DocumentHistory.Same(t.FilePath, view.Path))) continue;
            if (!File.Exists(view.Path) || !await OpenInNewTabAsync(view.Path)) { skipped++; continue; }
            if (_viewer is { } viewer && DocumentHistory.Same(viewer.FilePath, view.Path)) ApplyView(viewer, view);
        }
        var selected = Tabs.FirstOrDefault(t => DocumentHistory.Same(t.FilePath, history.Selected));
        if (selected is not null) SelectTab(selected);
        if (skipped > 0) StatusText = $"Última sessão aberta. {skipped} arquivo(s) indisponível(is).";
    }

    private static (long Length, DateTime ModifiedUtc)? ReadFileStamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.Length, file.LastWriteTimeUtc) : null;
    }

    internal async Task CheckOpenFileOnDiskAsync()
    {
        if (_disposed || IsBusy || _activeTab is not { } tab || _viewer is not { } viewer ||
            _lastKnownDiskSha256 is not { } expected || _publishedRevision is not null) return;
        var path = viewer.FilePath;
        try
        {
            var stamp = ReadFileStamp(path);
            if (stamp == tab.LastFileStamp) return;
            string notice;
            if (stamp is null) notice = "O arquivo foi removido ou está indisponível. Você pode salvar esta aba como uma cópia.";
            else
            {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var digest = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(input));
                notice = string.Equals(digest, expected, StringComparison.OrdinalIgnoreCase) ? string.Empty :
                    "O arquivo mudou no disco. Suas edições continuam nesta aba.";
            }
            if (viewer != _viewer || IsBusy || expected != _lastKnownDiskSha256 || ReadFileStamp(path) != stamp) return;
            tab.LastFileStamp = stamp;
            tab.DiskChangeNotice = notice;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (viewer == _viewer && !IsBusy) tab.DiskChangeNotice = "O arquivo está indisponível. Você pode salvar esta aba como uma cópia.";
        }
    }

    private async Task ReloadFileAsync()
    {
        if (_disposed || IsBusy || _viewer is not { } viewer) return;
        if (_publishedRevision is not null) { await RetryPublishedOpenAsync(); return; }
        var path = viewer.FilePath;
        if (HasUnsavedEdits && _dialogs.Show($"Descartar as alterações desta aba e recarregar “{Path.GetFileName(path)}” do disco?",
            "Recarregar versão salva", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var view = CaptureView(viewer);
        if (await OpenDocumentAsync(path) && _viewer is { } loaded && DocumentHistory.Same(path, loaded.FilePath))
        {
            ApplyView(loaded, view);
            StatusText = "Versão salva recarregada.";
        }
    }

    private async Task CloseAllTabsAsync()
    {
        if (_disposed || IsBusy || !await ConfirmWindowCloseAsync()) return;
        IsBusy = true;
        try
        {
            foreach (var tab in Tabs.OrderBy(t => ReferenceEquals(t, _activeTab)).ToArray())
                await CloseTabAsync(tab, confirmed: true);
        }
        finally { IsBusy = false; }
    }

    private Task CloseTabAsync(DocumentTabItem? target) => CloseTabAsync(target, confirmed: false);

    private async Task CloseTabAsync(DocumentTabItem? target, bool confirmed)
    {
        if (target is null || _disposed || (IsBusy && !confirmed) || !Tabs.Contains(target)) return;

        if (!confirmed && (_offerSanitizedCopyOnClose || target.PublishedRevision != null) && !ReferenceEquals(target, _activeTab))
        {
            var previous = ActiveTab;
            SelectTab(target);
            try
            {
                if (ActiveTab != target || !await ConfirmCurrentTabCloseAsync()) return;
                confirmed = true;
            }
            finally { if (previous != null) SelectTab(previous); }
        }
        var idx = Tabs.IndexOf(target);
        if (ReferenceEquals(target, _activeTab))
        {
            if (!confirmed && !await ConfirmCurrentTabCloseAsync())
            {
                return;
            }

            if (_isSplitViewActive)
            {
                await CloseSecondarySplitViewerAsync();
            }

            if (target.Viewer is { } closingView) History?.Remember(CaptureView(closingView));
            Tabs.RemoveAt(idx);
            SetProperty(ref _activeTab, null, nameof(ActiveTab));

            if (_session is not null)
            {
                _sessionRecovery?.RemoveSession(_session.SessionId);
                _session.Dispose();
                _session = null;
            }
            if (_stack is not null)
            {
                _stack.Changed -= OnSessionChanged;
                _stack = null;
            }
            _pages = null;
            _publishedRevision?.Protection.Dispose();
            _publishedRevision = null;
            await CloseViewerAsync();

            if (Tabs.Count > 0)
            {
                var nextIdx = Math.Clamp(idx, 0, Tabs.Count - 1);
                ActivateTab(Tabs[nextIdx]);
            }
            else
            {
                StatusText = "Pronto";
                OnPropertyChanged(nameof(FaixaAssinatura));
                OnPropertyChanged(nameof(TemAssinatura));
                NotifySessionCommands();
            }
            return;
        }

        if (!confirmed && target.IsDirty)
        {
            var answer = _dialogs.Show(
                $"A aba '{target.Title}' tem alterações não salvas. Fechar sem salvar?",
                "PDF Studio Local",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        if (!_ownsSecondaryViewer && ReferenceEquals(_secondaryViewer, target.Viewer))
        {
            SecondaryViewer = null;
            IsSplitViewActive = false;
        }

        Tabs.RemoveAt(idx);
        if (target.Viewer is { } parkedView) History?.Remember(CaptureView(parkedView));
        await DisposeParkedTabAsync(target);
    }

    private void ParkActiveTab(DocumentTabItem tab)
    {
        if (_viewer is { } parked) History?.Remember(CaptureView(parked));
        if (_livePreviewTimer?.IsEnabled == true) ScheduleLivePreview(immediate: true);
        tab.PreviewCancellation = _livePreviewCts;
        _livePreviewCts = null;
        tab.Viewer = _viewer;
        tab.Thumbnails = _thumbnails;
        tab.OcrDocument = _ocrDocumento;
        tab.Session = _session;
        tab.Stack = _stack;
        tab.Pages = _pages;
        tab.OpenReport = _openReport;
        tab.Assinatura = _assinatura;
        tab.AssinaturaConfirmada = _assinaturaConfirmada;
        tab.AvisoCopiaEditavel = _avisoCopiaEditavel;
        tab.LastKnownDiskSha256 = _lastKnownDiskSha256;
        tab.Search = _search;
        tab.IndexCancellation = _indexCancellation;
        tab.IndexTask = _indexTask;
        tab.ClassificationTask = _classificationTask;
        tab.ClassificationCancellation = _classificationCancellation;
        tab.TriagemCancellation = _triagemCancellation;
        tab.TriagemAtual = _triagemAtual;
        tab.OcrCancellation = _ocrCancellation;
        tab.CurrentPageClassification = _currentPageClassification;
        tab.OcrDisponibilidade = _ocrDisponibilidade;
        tab.PublishedRevision = _publishedRevision;
        tab.LastSaveOutcome = LastSaveOutcome;
        tab.SearchText = _searchText;
        tab.TargetPage = _targetPage;
        tab.IsDiagnosticsVisible = _isDiagnosticsVisible;
        tab.IsClassifying = _isClassifying;
        tab.IsIndexing = _isIndexing;
        tab.IndexProgress = _indexProgress;
        tab.ScannedStates = _armazemS20c.Snapshot();
        tab.SyncMetadata(_viewer?.FilePath, HasUnsavedEdits);

        if (_stack is not null)
        {
            _stack.Changed -= OnSessionChanged;
        }
        if (_viewer is not null)
        {
            _viewer.PropertyChanged -= OnViewerPropertyChanged;
            _viewer.ScannedPagePointClicked -= OnViewerScannedPagePointClicked;
            _viewer.FormFieldInvoked -= OnFormFieldInvoked;
        }
        _painelRegioes.Fechar();
        PageAnnotations.Clear();

        _viewer = null;
        _thumbnails = null;
        _ocrDocumento = null;
        _session = null;
        _stack = null;
        _pages = null;
        _openReport = null;
        _assinatura = null;
        _signatureCheckCancellation?.Cancel();
        _verifiedSignatureSummary = null;
        SignatureStatusText = "";
        InvalidateValidationResult();
        _assinaturaConfirmada = false;
        EditableCopyNotice = null;
        _lastKnownDiskSha256 = null;
        _search = null;
        _indexCancellation = null;
        _indexTask = Task.CompletedTask;
        _classificationCancellation = null;
        _classificationTask = Task.CompletedTask;
        _triagemCancellation = null;
        _triagemAtual = null;
        _ocrCancellation = null;
        _publishedRevision = null;
        SetProperty(ref _activeTab, null, nameof(ActiveTab));
    }

    private void ActivateTab(DocumentTabItem tab)
    {
        _livePreviewCts = tab.PreviewCancellation;
        tab.PreviewCancellation = null;
        _armazemS20c.Restore(tab.ScannedStates);
        _viewer = tab.Viewer;
        if (_viewer is not null)
        {
            _viewer.TransferDraggedText = MoveTextBetweenPagesAsync;
            _viewer.TransferTextToPosition = PositionTextOnPageAsync;
            _viewer.PlaceTextAtPoint = PlaceTextAtPointAsync;
            _viewer.ResizeExistingParagraph = ResizeExistingParagraphAsync;
            _viewer.TransferPageGeometry = PageInCurrentRevision;
            _viewer.CommentStyles = CommentStyles;
        }
        _thumbnails = tab.Thumbnails;
        _ocrDocumento = tab.OcrDocument;
        _session = tab.Session;
        _stack = tab.Stack;
        _pages = tab.Pages;
        _openReport = tab.OpenReport;
        _assinatura = tab.Assinatura;
        _assinaturaConfirmada = tab.AssinaturaConfirmada;
        EditableCopyNotice = tab.AvisoCopiaEditavel;
        _lastKnownDiskSha256 = tab.LastKnownDiskSha256;
        _search = tab.Search;
        _indexCancellation = tab.IndexCancellation;
        _indexTask = tab.IndexTask;
        _classificationTask = tab.ClassificationTask;
        _classificationCancellation = tab.ClassificationCancellation;
        _triagemCancellation = tab.TriagemCancellation;
        _triagemAtual = tab.TriagemAtual;
        _ocrCancellation = tab.OcrCancellation;
        _currentPageClassification = tab.CurrentPageClassification;
        _ocrDisponibilidade = tab.OcrDisponibilidade;
        _publishedRevision = tab.PublishedRevision;
        LastSaveOutcome = tab.LastSaveOutcome;
        _searchText = tab.SearchText;
        _targetPage = tab.TargetPage;
        _isDiagnosticsVisible = tab.IsDiagnosticsVisible;
        _isClassifying = tab.IsClassifying;
        _isIndexing = tab.IsIndexing;
        _indexProgress = tab.IndexProgress;
        RefreshPageAnnotationsList();
        RefreshFormFieldsList();
        ActiveShellView = "Documento";

        if (_stack is not null)
        {
            _stack.Changed += OnSessionChanged;
        }
        if (_viewer is not null)
        {
            _viewer.PropertyChanged += OnViewerPropertyChanged;
            _viewer.ScannedPagePointClicked += OnViewerScannedPagePointClicked;
            _viewer.FormFieldInvoked += OnFormFieldInvoked;
            _viewer.ReadingColors = ReadingColors;
            _viewer.GridSettings = _gridSettings;
            _viewer.KeyboardCursor = KeyboardCursor;
            _viewer.ShowComments = ShowComments;
        }

        if (_openReport is not null)
        {
            Diagnostics.Load(_openReport.Classifications);
            UpdateCurrentPageClassification();
        }
        else
        {
            Diagnostics.Clear();
        }

        SetProperty(ref _activeTab, tab, nameof(ActiveTab));
        OnPropertyChanged(nameof(Viewer));
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(IsLeftRailVisible));
        OnPropertyChanged(nameof(Thumbnails));
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(TargetPage));
        _enteredPageAddress = null;
        OnPropertyChanged(nameof(PageAddress));
        OnPropertyChanged(nameof(IsDiagnosticsVisible));
        OnPropertyChanged(nameof(IsClassifying));
        OnPropertyChanged(nameof(IsIndexing));
        OnPropertyChanged(nameof(IndexProgress));
        OnPropertyChanged(nameof(MatchCount));
        OnPropertyChanged(nameof(CurrentMatchNumber));
        OnPropertyChanged(nameof(MatchSummary));
        OnPropertyChanged(nameof(HasSelection));
        CheckSignatureOnOpen();
        OnPropertyChanged(nameof(FaixaAssinatura));
        OnPropertyChanged(nameof(TemAssinatura));
        OnPropertyChanged(nameof(OcrTooltip));
        OnPropertyChanged(nameof(IsRightInspectorVisible));

        StatusText = BuildStatus();
        SyncZoomPreset();
        SearchCommand.NotifyCanExecuteChanged();
        ToggleDiagnosticsCommand.NotifyCanExecuteChanged();
        NotifySessionCommands();
    }

    private async Task DisposeParkedTabAsync(DocumentTabItem tab)
    {
        if (tab.IndexCancellation is not null)
        {
            tab.IndexCancellation.Cancel();
            tab.IndexCancellation.Dispose();
            tab.IndexCancellation = null;
        }
        if (tab.ClassificationCancellation is not null)
        {
            tab.ClassificationCancellation.Cancel();
            tab.ClassificationCancellation.Dispose();
            tab.ClassificationCancellation = null;
        }
        if (tab.TriagemCancellation is not null)
        {
            tab.TriagemCancellation.Cancel();
            tab.TriagemCancellation.Dispose();
            tab.TriagemCancellation = null;
        }
        if (tab.OcrCancellation is not null)
        {
            tab.OcrCancellation.Cancel();
            tab.OcrCancellation.Dispose();
            tab.OcrCancellation = null;
        }

        tab.PreviewCancellation?.Cancel();
        tab.PreviewCancellation?.Dispose();
        tab.PublishedRevision?.Protection.Dispose();
        if (tab.Session is not null)
        {
            _sessionRecovery?.RemoveSession(tab.Session.SessionId);
            tab.Session.Dispose();
            tab.Session = null;
        }
        if (tab.Search is not null)
        {
            await tab.Search.DisposeAsync();
            tab.Search = null;
        }
        await Task.WhenAll(tab.IndexTask, tab.ClassificationTask);
        tab.Thumbnails?.Dispose();
        tab.Thumbnails = null;
        var viewer = tab.Viewer;
        tab.Viewer = null;
        if (viewer is not null) await viewer.DisposeAsync();
    }

    private async Task ToggleSplitViewAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (_isSplitViewActive)
        {
            await CloseSecondarySplitViewerAsync();
            return;
        }

        if (_viewer is null)
        {
            return;
        }

        var otherTab = Tabs.FirstOrDefault(t => !ReferenceEquals(t, _activeTab) && t.Viewer is not null);
        if (otherTab is not null)
        {
            _ownsSecondaryViewer = false;
            SecondaryViewer = otherTab.Viewer;
            if (SecondaryViewer is not null)
            {
                SecondaryViewer.ReadingColors = ReadingColors;
                SecondaryViewer.GridSettings = _gridSettings;
            }
            IsSplitViewActive = true;
            return;
        }

        IPdfDocument? doc = null;
        PdfViewerViewModel? secondary = null;
        try
        {
            var source = _viewer.SourcePath;
            doc = await Task.Run(() => _documentService.OpenSnapshot(source)).ConfigureAwait(true);
            secondary = new PdfViewerViewModel(doc, new PageRenderService(doc)) { ShowComments = ShowComments };
            doc = null; // Propriedade do RenderTarget do secondary a partir daqui.
            await secondary.OpenAsync().ConfigureAwait(true);
            if (_disposed)
            {
                secondary.Dispose();
                return;
            }

            secondary.ReadingColors = ReadingColors;
            secondary.GridSettings = _gridSettings;
            _ownsSecondaryViewer = true;
            SecondaryViewer = secondary;
            IsSplitViewActive = true;
        }
        catch (Exception ex)
        {
            secondary?.Dispose();
            doc?.Dispose();
            Log.Error(ex, "Falha ao abrir Split View.");
        }
    }

    private Task CloseSecondarySplitViewerAsync()
    {
        var owned = _ownsSecondaryViewer;
        var viewer = _secondaryViewer;
        _ownsSecondaryViewer = false;
        SecondaryViewer = null;
        IsSplitViewActive = false;
        return owned && viewer is not null ? viewer.DisposeAsync().AsTask() : Task.CompletedTask;
    }

    private void ToggleDarkMode()
    {
        IsDarkMode = !IsDarkMode;
    }

    private void ToggleSmartPageInvert()
    {
        IsSmartPageInvert = !IsSmartPageInvert;
    }

    private static void ApplyShellTheme(bool isDark)
    {
        var resources = Application.Current?.Resources;
        if (resources is null)
        {
            return;
        }

        resources["ShellBackgroundBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x25, 0x25, 0x26) : Color.FromRgb(0xF4, 0xF4, 0xF4));
        resources["ShellSurfaceBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x2D, 0x2D, 0x30) : Color.FromRgb(0xFF, 0xFF, 0xFF));
        resources["ShellCanvasBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x1E, 0x1F, 0x22) : Color.FromRgb(0x52, 0x56, 0x59));
        resources["ShellHeaderBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x18, 0x18, 0x1A) : Color.FromRgb(0x2C, 0x2C, 0x2C));
        resources["ShellHeaderForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xF5, 0xF5, 0xF5));
        resources["ShellForegroundBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xEA, 0xEA, 0xEA) : Color.FromRgb(0x1F, 0x1F, 0x1F));
        resources["ShellSecondaryTextBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xB0, 0xB0, 0xB8) : Color.FromRgb(0x5A, 0x5A, 0x62));
        resources["ShellBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0x3C, 0x3C, 0x44) : Color.FromRgb(0xD2, 0xD2, 0xD2));
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // ----------------------------------------- Adobe Acrobat Pro DC Shell & Fase 4 ----

    private void SelectLeftRailTab(object? parameter)
    {
        var index = parameter switch
        {
            int i => i,
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => 0,
        };

        index = Math.Clamp(index, 0, 2);
        if (_activeLeftRailTabIndex == index && IsLeftRailExpanded)
        {
            IsLeftRailExpanded = false;
            return;
        }

        ActiveLeftRailTabIndex = index;
        IsLeftRailExpanded = true;
    }

    private void OpenInspectorTab(string? target)
    {
        if (_viewer is null)
        {
            return;
        }

        ActiveShellView = "Documento";
        switch (target)
        {
            case "Objeto":
                _viewer.IsEditMode = true;
                ActiveInspectorTabIndex = 0;
                break;
            case "Inserir":
                _viewer.IsEditMode = true;
                _viewer.IsInsertMode = true;
                ActiveInspectorTabIndex = 1;
                break;
            case "Diagnostico":
                if (!IsDiagnosticsVisible)
                {
                    ToggleDiagnostics();
                }
                ActiveInspectorTabIndex = 2;
                break;
            case "OCR":
                _painelRegioes.Abrir((_viewer.CurrentPage) - 1);
                ActiveInspectorTabIndex = 3;
                break;
            case "Comentar":
                IsCommentsPaneOpen = true;
                ActiveInspectorTabIndex = 4;
                RefreshPageAnnotationsList();
                break;
            case "Formularios":
                IsFormsPaneOpen = true;
                ActiveInspectorTabIndex = 5;
                RefreshFormFieldsList();
                break;
            case "Seguranca":
                IsSecurityPaneOpen = true;
                ActiveInspectorTabIndex = 6;
                break;
            case "Automacao":
                IsAutomationPaneOpen = true;
                ActiveInspectorTabIndex = 7;
                break;
        }
    }

    private static (IReadOnlyList<PdfBookmarkNode>, IReadOnlyList<PdfFormField>, PdfOutlineReader.OpeningView?)
        ReadDocumentNavigation(string path, bool readOpeningView)
    {
        try
        {
            using var reader = PdfTextObjectReader.OpenForNavigation(path);
            T Read<T>(Func<PdfTextObjectReader, T> read, T fallback)
            {
                try { return read(reader); }
                catch (Exception ex)
                {
                    Log.Debug(ex, "Falha ao ler {Item} de {Arquivo}.", read.Method.Name, path);
                    return fallback;
                }
            }
            return (Read<IReadOnlyList<PdfBookmarkNode>>(PdfOutlineEngine.ReadBookmarks, []),
                Read<IReadOnlyList<PdfFormField>>(AcroFormEngine.ReadFields, []),
                readOpeningView ? Read<PdfOutlineReader.OpeningView?>(PdfOutlineReader.ReadOpeningView, null) : null);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Falha ao ler a navegação de {Arquivo}.", path);
            return ([], [], null);
        }
    }

    private void AddCurrentPageBookmark()
    {
        if (_viewer is null || IsReadOnlyDocument)
        {
            return;
        }

        var pageIndex = Math.Max(0, _viewer.CurrentPage - 1);
        var title = string.IsNullOrWhiteSpace(_newBookmarkTitle)
            ? $"Página {_viewer.CurrentPage}"
            : _newBookmarkTitle.Trim();

        var bookmark = new PdfBookmarkNode
        {
            Title = title,
            PageIndex = pageIndex,
            DestinationView = _viewer.CaptureBookmarkView(),
            Level = 1,
        };
        ChangeBookmarks([.. Bookmarks, bookmark], "Adicionar marcador");
        NewBookmarkTitle = string.Empty;
        ActiveLeftRailTabIndex = 1;
        IsLeftRailExpanded = true;
        StatusText = $"Marcador adicionado: '{title}' (Pág. {_viewer.CurrentPage})";
        NotifySessionCommands();
    }

    private void RemoveBookmark(PdfBookmarkNode? bookmark)
    {
        if (bookmark is null)
        {
            return;
        }

        var updated = Bookmarks.ToList();
        int first = updated.IndexOf(bookmark);
        if (first >= 0)
        {
            int end = first + 1;
            while (end < Bookmarks.Count && Bookmarks[end].Level > bookmark.Level) end++;
            updated.RemoveRange(first, end - first);
            ChangeBookmarks(updated, "Remover marcador");
            StatusText = $"Marcador removido: '{bookmark.Title}'";
            NotifySessionCommands();
        }
    }

    private void ChangeBookmarks(IReadOnlyList<PdfBookmarkNode> updated, string description)
    {
        if (CanInteract && _session is { } session)
            session.ActiveStack.Push(new EditBookmarksCommand(session.ActiveSegment, updated, description));
    }

    internal enum BookmarkPlacement { Keep, Before, After, Child }

    internal IReadOnlyList<PdfBookmarkNode> BookmarkMoveTargets(PdfBookmarkNode bookmark)
    {
        var items = Bookmarks.ToList();
        int first = items.IndexOf(bookmark);
        if (first < 0) return [];
        items.RemoveRange(first, BookmarkEnd(items, first) - first);
        return items;
    }

    private static int BookmarkEnd(IReadOnlyList<PdfBookmarkNode> items, int first)
    {
        int end = first + 1;
        while (end < items.Count && items[end].Level > items[first].Level) end++;
        return end;
    }

    internal bool EditBookmark(PdfBookmarkNode bookmark, string title, int? page,
        BookmarkPlacement placement, PdfBookmarkNode? target, bool captureView = false, Uri? address = null)
    {
        if (!CanInteract || _viewer is null || string.IsNullOrWhiteSpace(title) ||
            page is < 0 || page >= _viewer.PageCount) return false;
        if (address is not null && (page.HasValue || captureView || !address.IsAbsoluteUri ||
            address.Scheme is not ("http" or "https" or "mailto"))) return false;
        string? uriAction = address?.AbsoluteUri;
        if (address?.Host.Any(c => c > 127) == true)
        {
            try { uriAction = new UriBuilder(address) { Host = address.IdnHost }.Uri.AbsoluteUri; }
            catch (UriFormatException) { return false; }
        }
        title = title.Trim();
        string? view = null;
        if (captureView)
        {
            page = _viewer.CurrentPage - 1;
            view = _viewer.CaptureBookmarkView();
        }
        var items = Bookmarks.ToList();
        int first = items.IndexOf(bookmark);
        if (first < 0) return false;
        int count = BookmarkEnd(items, first) - first;
        var branch = items.GetRange(first, count);
        items.RemoveRange(first, count);
        int insert = first, level = bookmark.Level;
        if (placement != BookmarkPlacement.Keep)
        {
            int anchor = target is null ? -1 : items.IndexOf(target);
            if (anchor < 0) return false;
            level = items[anchor].Level + (placement == BookmarkPlacement.Child ? 1 : 0);
            insert = placement == BookmarkPlacement.Before ? anchor : BookmarkEnd(items, anchor);
        }
        if (insert == first && level == bookmark.Level && title == bookmark.Title &&
            (uriAction is null || uriAction == bookmark.UriAction) &&
            (page is null || page == bookmark.PageIndex && view == bookmark.DestinationView)) return true;
        branch[0] = bookmark.WithChanges(title, address is null ? page : -1, level);
        if (captureView) branch[0].DestinationView = view;
        if (address is not null)
        {
            branch[0].UriAction = uriAction;
            branch[0].ActionName = "URI";
        }
        for (int i = 1; i < branch.Count && level != bookmark.Level; i++)
            branch[i] = branch[i].WithChanges(branch[i].Title, null, branch[i].Level + level - bookmark.Level);
        items.InsertRange(insert, branch);
        ChangeBookmarks(items, "Editar marcador");
        return true;
    }

    private void NavigateToBookmark(PdfBookmarkNode? bookmark)
    {
        if (bookmark is null || _viewer is null) return;
        ActiveShellView = "Documento";
        if (!bookmark.HasPageDestination)
        {
            if (Uri.TryCreate(bookmark.UriAction, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "mailto")
                BookmarkLinkRequested?.Invoke(this, uri);
            else if (bookmark.FileDestination is { } file && file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                BookmarkFileRequested?.Invoke(this, file);
            else StatusText = bookmark.ActionName is { } name ? $"Ação do marcador indisponível: {name}." : "Este marcador está sem destino.";
            return;
        }
        _visitedBookmark = bookmark.Id;
        _viewer.FollowBookmarkPage(bookmark.PageIndex, bookmark.DestinationView, bookmark.TopY);
        OnPropertyChanged(nameof(CurrentBookmark));
    }

    private void RefreshPageAnnotationsList()
    {
        PageAnnotations.Clear();
        if (_viewer is null)
        {
            return;
        }

        for (var i = 0; i < _viewer.PageCount; i++)
        {
            var page = _viewer.GetPageModel(i);
            if (page is null)
            {
                continue;
            }

            foreach (var ann in page.ExistingComments.Where(a => !a.Removed).Concat(page.Annotations))
            {
                PageAnnotations.Add(ann);
            }
        }
    }

    private (PageModel? Page, ModelBounds TargetBounds) ResolveTargetAnnotationRegion()
    {
        if (_viewer is null)
        {
            return (null, default);
        }

        var pageIndex = Math.Max(0, _viewer.CurrentPage - 1);
        var page = _viewer.GetPageModel(pageIndex);
        if (page is null)
        {
            return (null, default);
        }

        if (_viewer.SelectedObject is { } selected && selected.PageIndex == pageIndex && selected.BoundingBox.Width > 0)
        {
            return (page, selected.BoundingBox);
        }

        var w = Math.Max(140, Math.Min(260, page.WidthPt * 0.45));
        var h = 24.0;
        var x = Math.Max(36, (page.WidthPt - w) * 0.5);
        var y = Math.Max(48, page.HeightPt * 0.65);
        return (page, new ModelBounds(x, y, w, h));
    }

    private bool AddNewComment(PdfAnnotationItem item, string description)
    {
        CommentStyles.Apply(item);
        item.Author = CommentAuthor;
        return _viewer?.AddAnnotationItem(item, description) == true;
    }

    private void AddHighlightAnnotation()
    {
        if (_viewer?.MarkSelectedWords(PdfAnnotationKind.Highlight,CommentAuthor)==true) return;
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var item = PdfAnnotationEngine.CreateHighlight(page.PageIndex, bounds);
        if (AddNewComment(item, "Destacar texto"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Destaque adicionado na pág. {page.PageIndex + 1}";
        }
    }

    private void AddUnderlineAnnotation()
    {
        if (_viewer?.MarkSelectedWords(PdfAnnotationKind.Underline,CommentAuthor)==true) return;
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var item = PdfAnnotationEngine.CreateUnderline(page.PageIndex, bounds);
        if (AddNewComment(item, "Sublinhar"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Sublinhado adicionado na pág. {page.PageIndex + 1}";
        }
    }

    private void AddStrikeOutAnnotation()
    {
        if (_viewer?.MarkSelectedWords(PdfAnnotationKind.StrikeOut,CommentAuthor)==true) return;
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var item = PdfAnnotationEngine.CreateStrikeOut(page.PageIndex, bounds);
        if (AddNewComment(item, "Tachar texto"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Tachado adicionado na pág. {page.PageIndex + 1}";
        }
    }

    private void AddStickyNoteAnnotation()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var note = string.IsNullOrWhiteSpace(_stickyNoteText) ? "Comentário" : _stickyNoteText;
        var item = PdfAnnotationEngine.CreateStickyNote(page.PageIndex, bounds.Left, bounds.Top + 6, note);
        if (AddNewComment(item, "Nota adesiva"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Nota adesiva adicionada na pág. {page.PageIndex + 1}";
        }
    }

    private void AddFreeTextAnnotation()
    {
        var (page, selection) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        if (string.IsNullOrWhiteSpace(_stickyNoteText))
        {
            OpenInspectorTabCommand.Execute("Comentar");
            StatusText = "Digite seu comentário e escolha Inserir caixa.";
            return;
        }
        var width = Math.Min(page.WidthPt, Math.Max(120, selection.Width));
        var height = Math.Min(page.HeightPt, Math.Max(42, selection.Height));
        var rect = new ModelBounds(Math.Clamp(selection.Left, 0, page.WidthPt - width),
            Math.Clamp(selection.Top - height, 0, page.HeightPt - height), width, height);
        if (AddNewComment(PdfAnnotationEngine.CreateFreeText(page.PageIndex, rect, _stickyNoteText), "Caixa de comentário"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Caixa de comentário adicionada na página {page.PageIndex + 1}.";
        }
    }

    private async Task AddImageCommentAsync()
    {
        var viewer = _viewer;
        var (page, region) = ResolveTargetAnnotationRegion();
        if (page is null || viewer is null || _imageDialogs.OpenImage() is not { } path) return;
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            var title = Path.GetFileNameWithoutExtension(path);
            var image = await Task.Run(() => ImageStreamBuilder.BuildFromBytes(bytes, Path.GetFileName(path)));
            if (!ReferenceEquals(_viewer, viewer)) return;
            if (!image.CanApply) { StatusText = image.Warning ?? "Não foi possível ler a imagem."; return; }
            var scale = Math.Min(Math.Min(page.WidthPt, Math.Max(40, region.Width)) / image.Width,
                page.HeightPt / image.Height);
            var w = image.Width * scale;
            var h = image.Height * scale;
            var bounds = new ModelBounds(Math.Clamp(region.Left, 0, Math.Max(0, page.WidthPt - w)),
                Math.Clamp(region.Top - h, 0, Math.Max(0, page.HeightPt - h)), w, h);
            var comment = new PdfAnnotationItem { Kind = PdfAnnotationKind.Stamp, PageIndex = page.PageIndex,
                Text = title, Bounds = bounds, Opacity = 1, StampImageData = bytes };
            if (AddNewComment(comment, "Comentário com imagem"))
                StatusText = $"Imagem adicionada aos comentários da página {page.PageIndex + 1}.";
        }
        catch (Exception ex) { StatusText = $"Falha ao inserir o comentário com imagem. {ex.Message}"; }
    }

    private void AddStampAnnotation(string? labelParameter)
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var label = !string.IsNullOrWhiteSpace(labelParameter) ? labelParameter : _stampText;
        double scale = Math.Min(1,Math.Min(page.WidthPt/150,page.HeightPt/40));
        if (scale <= 0) return;
        double width=Math.Min(page.WidthPt,150*scale), height=Math.Min(page.HeightPt,40*scale);
        bool atSelection = _viewer.SelectedObject?.PageIndex == page.PageIndex;
        var stampBounds = new ModelBounds(
            Math.Clamp(atSelection ? bounds.Left : Math.Max(36,page.WidthPt-190),0,page.WidthPt-width),
            Math.Clamp(atSelection ? bounds.Top-height : Math.Max(36,page.HeightPt-90),0,page.HeightPt-height),
            width,height);
        var item = PdfAnnotationEngine.CreateStamp(page.PageIndex, stampBounds, label);
        item.Bounds = stampBounds;
        item.FontSizePt *= scale;
        if (AddNewComment(item, $"Carimbo '{item.Text}'"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Carimbo '{item.Text}' aplicado na pág. {page.PageIndex + 1}";
        }
    }

    private void AddRectangleAnnotation()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var item = PdfAnnotationEngine.CreateRectangle(page.PageIndex, bounds);
        if (AddNewComment(item, "Retângulo de anotação"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Retângulo adicionado na pág. {page.PageIndex + 1}";
        }
    }

    private void RemoveAnnotationItem(PdfAnnotationItem? item)
    {
        if (item is null || _viewer is null)
        {
            return;
        }

        if (_viewer.RemoveAnnotationItem(item))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Anotação removida da pág. {item.PageIndex + 1}";
        }
    }

    internal void RemoveSelectedComments(IReadOnlyList<PdfAnnotationItem> items)
    {
        if (_viewer is null || items.Count == 0) return;
        if (!_viewer.RemoveAnnotationItems(items)) { StatusText = _viewer.EditMessage ?? "Não foi possível remover a seleção."; return; }
        RefreshPageAnnotationsList();
        StatusText = items.Count == 1 ? "Comentário removido." : $"{items.Count} comentários selecionados removidos.";
    }

    private IReadOnlyList<PageModel> CollectAllPageModels()
    {
        if (_viewer is null)
        {
            return [];
        }

        var list = new List<PageModel>(_viewer.PageCount);
        for (var i = 0; i < _viewer.PageCount; i++)
        {
            var page = _viewer.GetPageModel(i);
            if (page is not null)
            {
                list.Add(page);
            }
        }
        return list;
    }

    private bool _reserveHeaderSpace;
    public bool ReserveHeaderSpace
    {
        get => _reserveHeaderSpace;
        set => SetProperty(ref _reserveHeaderSpace, value);
    }

    internal void SaveDecorationProfile(string path) =>
        new DecorationProfile(HeaderCenterText, FooterCenterText, WatermarkText, ReserveHeaderSpace).Save(path);

    internal void LoadDecorationProfile(string path)
    {
        var profile = DecorationProfile.Load(path);
        HeaderCenterText = profile.Header;
        FooterCenterText = profile.Footer;
        WatermarkText = profile.Watermark;
        ReserveHeaderSpace = profile.ReserveSpace;
    }

    private async Task ApplyHeaderFooterAsync()
    {
        if (ReserveHeaderSpace && !(string.IsNullOrWhiteSpace(_headerCenterText) && string.IsNullOrWhiteSpace(_footerCenterText)))
        {
            await WithCurrentRevisionAsync("Cabeçalho e rodapé", async (source, viewer) =>
            {
                if (!ConfirmarPerdaDeAssinatura()) return;
                string revision = TemporaryEditPath();
                try
                {
                    await PageStampingEngine.WriteWithHeaderSpaceAsync(source, revision, _headerCenterText, _footerCenterText, viewer.PageCount, default);
                    if (await AdoptEditedRevisionAsync(viewer, revision, "Reservar espaço para cabeçalho e rodapé"))
                        StatusText = "Cabeçalho e rodapé aplicados com espaço reservado.";
                }
                finally { DiscardRevision(revision); }
            });
            return;
        }
        var pages = CollectAllPageModels();
        if (_viewer is null || pages.Count == 0) return;

        var items = PageStampingEngine.BuildHeaderFooterItems(
            pages,
            new HeaderFooterOptions(
                HeaderLeft: null,
                HeaderCenter: _headerCenterText,
                HeaderRight: null,
                FooterLeft: null,
                FooterCenter: _footerCenterText,
                FooterRight: null));
        if (items.Count == 0)
        {
            StatusText = "Informe texto de cabeçalho ou rodapé antes de aplicar.";
            return;
        }

        if (_viewer.AddAnnotationBatch(items, "Cabeçalho e Rodapé"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Cabeçalho/Rodapé aplicado em {pages.Count} página(s)";
        }
    }

    internal Task ApplyFileWatermarkAsync(FileWatermark options) => WithCurrentRevisionAsync("Marca d'água de arquivo", async (source, viewer) =>
    {
        if (!ConfirmarPerdaDeAssinatura()) return;
        string revision = TemporaryEditPath();
        try
        {
            if (DocumentHistory.Same(options.FilePath, viewer.FilePath)) options = options with { FilePath = source };
            await options.ApplyAsync(source, viewer.PageCount, revision, default);
            if (await AdoptEditedRevisionAsync(viewer, revision, "Marca d'água de arquivo"))
                StatusText = "Marca d'água aplicada às páginas escolhidas.";
        }
        finally { DiscardRevision(revision); }
    });

    private void ApplyWatermark()
    {
        var pages = CollectAllPageModels();
        if (_viewer is null || pages.Count == 0 || string.IsNullOrWhiteSpace(_watermarkText)) return;

        var items = PageStampingEngine.BuildWatermarkItems(
            pages,
            new WatermarkOptions(_watermarkText));
        if (_viewer.AddAnnotationBatch(items, $"Marca d'água '{_watermarkText.Trim()}'"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Marca d'água aplicada em {pages.Count} página(s)";
        }
    }

    private void ApplyBatesNumbering()
    {
        var pages = CollectAllPageModels();
        if (_viewer is null || pages.Count == 0) return;

        var items = PageStampingEngine.BuildBatesItems(
            pages,
            new BatesOptions(
                Prefix: _batesPrefix ?? string.Empty,
                StartNumber: Math.Max(1, _batesStartNumber)));
        if (_viewer.AddAnnotationBatch(items, "Numeração Bates"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Numeração Bates ({_batesPrefix}{_batesStartNumber:D6}) aplicada em {pages.Count} página(s)";
        }
    }

    internal sealed record FlatFormRequest(IReadOnlyList<FlatFormMark> Marks, bool Flatten);

    internal async Task FillFlatFormAsync(Func<string, PdfViewerViewModel, PageModel, FlatFormRequest?> select)
    {
        if (await PrepareTextSearchAsync() is null) return;
        await WithCurrentRevisionAsync("Preencher e assinar", async (path, viewer) =>
        {
            if (viewer.GetPageModel(viewer.CurrentPage - 1) is not { } page ||
                select(path, viewer, page) is not { Marks.Count: > 0 } chosen || !ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await FlatFormWriter.WriteAsync(path, page.PageIndex + 1, chosen.Marks, chosen.Flatten, revision, default);
                if (await AdoptEditedRevisionAsync(viewer, revision, "Preencher e assinar"))
                    StatusText = "Formulário preenchido.";
            }
            finally { DiscardRevision(revision); }
        });
    }

    internal Task InsertPageFilesAsync(IReadOnlyList<string> files, PDFStudio.Core.Merge.IMergePipeline converters, bool before, int? targetPage = null) =>
        WithCurrentRevisionAsync("Inserir páginas", (path, viewer) =>
            InsertIntoRevisionAsync(path, viewer, files, converters, before, targetPage));

    private async Task InsertIntoRevisionAsync(string path, PdfViewerViewModel viewer, IReadOnlyList<string> files,
        PDFStudio.Core.Merge.IMergePipeline converters, bool before, int? targetPage)
    {
        if (files.Count == 0 || !ConfirmarPerdaDeAssinatura()) return;
        int firstNewPage = (targetPage ?? viewer.CurrentPage) + (before ? 0 : 1);
        var revision = TemporaryEditPath();
        try
        {
            var warnings = await Task.Run(() => PDFStudio.Core.Merge.PageInsertion.InsertAsync(path, files, firstNewPage, converters, revision, default));
            if (await AdoptEditedRevisionAsync(viewer, revision, "Inserir páginas"))
            {
                _viewer?.GoToPage(firstNewPage);
                StatusText = warnings.Count == 0 ? "Páginas inseridas." : "Páginas inseridas. " + string.Join(" ", warnings);
            }
        }
        finally { DiscardRevision(revision); }
    }

    private Task RemoveBatesNumberingAsync() => WithCurrentRevisionAsync("Remover numeração Bates", async (path, viewer) =>
    {
        if (!ConfirmarPerdaDeAssinatura()) return;
        var revision = TemporaryEditPath();
        try
        {
            var pages = await Task.Run(() => new IncrementalPatchWriter().RemoveBatesNumbering(path, revision, allowSignatureLoss: true));
            if (pages == 0) { StatusText = "Nenhuma marca Bates identificada neste PDF."; return; }
            if (await AdoptEditedRevisionAsync(viewer, revision, "Remover numeração Bates"))
                StatusText = $"Numeração Bates removida de {pages} página(s).";
        }
        finally { DiscardRevision(revision); }
    });

    private int SelectedPagePosition()
    {
        if (_pages is null || _viewer is null) return -1;
        var source = _viewer.CurrentPage - 1;
        if (_thumbnails is { SelectedIndex: >= 0 } panel && panel.SelectedIndex < panel.Items.Count)
        {
            var item = panel.Items[panel.SelectedIndex];
            if (item.PageIndex == source || item.PageIndex < 0) return panel.SelectedIndex;
        }
        return _pages.Visible.ToList().FindIndex(entry => entry.SourceIndex == source);
    }

    private Task RemoveWhiteMarginsAsync() => WithCurrentRevisionAsync("Remover margens brancas", async (path, viewer) =>
    {
        int position = SelectedPagePosition();
        if (position < 0 || _pages is null || _stack is null) return;
        int id = _pages.Visible[position].Id;
        var stack = _stack;
        long version = stack.CurrentVersion;
        var crop = await Task.Run(() =>
        {
            using var document = _documentService.Open(path);
            return WhiteMarginCrop.Measure(document, position);
        });
        if (viewer != _viewer || stack != _stack || version != stack.CurrentVersion) return;
        if (crop is null) { StatusText = "A página já está ajustada ou está em branco."; return; }
        stack.Push(new CropPageCommand(_pages, [id], crop));
        StatusText = $"Margens brancas removidas da página {position + 1}.";
    });

    private void ApplyCropCurrentPage()
    {
        if (_viewer is null || _pages is null || _stack is null) return;
        var pageIndex = SelectedPagePosition();
        if (pageIndex < 0 || pageIndex >= _pages.VisibleCount) return;

        var entry = _pages.Visible[pageIndex];
        var page = entry.SourceIndex >= 0 ? _viewer.GetPageModel(entry.SourceIndex) : null;
        if (page is null) return;

        try
        {
            var cropBox = PageStampingEngine.ComputeCropBox(
                page,
                new CropMarginsOptions(_cropMarginPt, _cropMarginPt, _cropMarginPt, _cropMarginPt));
            var entryId = _pages.Visible[pageIndex].Id;
            _stack.Push(new CropPageCommand(_pages, [entryId], cropBox));
            StatusText = $"Página {_viewer.CurrentPage} recortada ({_cropMarginPt:0.#} pt por lado)";
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
    }

    private void ResetCropCurrentPage()
    {
        if (_viewer is null || _pages is null || _stack is null) return;
        var pageIndex = SelectedPagePosition();
        if (pageIndex < 0 || pageIndex >= _pages.VisibleCount) return;

        var entryId = _pages.Visible[pageIndex].Id;
        _stack.Push(new CropPageCommand(_pages, [entryId], null));
        StatusText = $"Recorte da página {_viewer.CurrentPage} restaurado";
    }

    // ----------------------------------------- Fase 5: Formulários AcroForm, Prepare Form, Fill & Sign e Flatten ----

    internal Task SetPageTabOrderAsync(IReadOnlyList<int> pages, Func<string?, string?> choose) =>
        WithCurrentRevisionAsync("Ordem de tabulação", async (source, viewer) =>
        {
            if (pages.Count == 0) { StatusText = "Selecione as páginas para definir a ordem de tabulação."; return; }
            var current = await AcroFormEngine.PageTabOrdersAsync(source, pages);
            var common = current.All(o => o == current[0]) ? current[0] : null;
            if (choose(common) is not { } order || common == order || !ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await AcroFormEngine.PageTabOrdersAsync(source, pages, order, revision);
                if (await AdoptEditedRevisionAsync(viewer, revision, "Ordem de tabulação"))
                    StatusText = $"Ordem de tabulação aplicada a {pages.Count} página(s).";
            }
            finally { DiscardRevision(revision); }
        });

    internal Task DuplicateFormFieldAsync(Func<int, int, IReadOnlyList<PdfFormField>, (PdfFormField Field, IReadOnlyList<int> Pages)?> choose) =>
        WithCurrentRevisionAsync("Repetir campo", async (source, viewer) =>
        {
            using var document = _documentService.Open(source);
            int page = PageIndexInCurrentRevision(viewer.CurrentPage - 1);
            var fields = await Task.Run(() => AcroFormEngine.ReadFields(source));
            var options = fields.Where(f => f.PageIndex == page && f.IsVisibleOnPage && f.CanChangeWidget).ToArray();
            if (document.PageCount < 2 || options.Length == 0) { StatusText = "Escolha uma página com campos em um PDF de duas ou mais páginas."; return; }
            if (choose(page + 1, document.PageCount, options) is not { } selection) return;
            var field = selection.Field;
            var existing = fields.Where(f => f.Name == field.Name && (!field.IsToggle || f.OnState == field.OnState))
                .Select(f => f.PageIndex).ToHashSet();
            var targets = selection.Pages.Select(n => n - 1).Distinct().Where(n => !existing.Contains(n)).ToArray();
            if (targets.Length == 0) { StatusText = "O campo já aparece nas páginas escolhidas."; return; }
            if (!ConfirmarPerdaDeAssinatura()) return;
            var origin = document.DisplayToPage(page);
            if (!origin.TryInvert(out var toDisplay)) throw new IOException("Não foi possível posicionar o campo.");
            var box = toDisplay.TransformBounds(field.Bounds);
            var originHeight = document.GetPageSize(page).Height;
            static int Angle(ModelMatrix m) => 90 * (int)Math.Round(Math.Atan2(m.B, m.A) / (Math.PI / 2));
            var placements = targets.Select(n =>
            {
                var matrix = document.DisplayToPage(n);
                var topAligned = box with { Bottom = box.Bottom + document.GetPageSize(n).Height - originHeight };
                return new FieldPlacement(n, matrix.TransformBounds(topAligned), (Angle(matrix) - Angle(origin) + 360) % 360);
            }).ToArray();
            string revision = TemporaryEditPath();
            try
            {
                await Task.Run(() => DuplicateFormField.Write(source, field, placements, revision, default));
                if (await AdoptEditedRevisionAsync(viewer, revision, "Repetir campo em outras páginas"))
                {
                    _viewer!.GoToPage(page + 1);
                    StatusText = $"Campo «{field.DisplayName}» repetido em {placements.Length} página(s).";
                }
            }
            finally { DiscardRevision(revision); }
        });

    internal Task PreviewFormAsync(Action<MainViewModel> show) =>
        WithCurrentRevisionAsync("Testar preenchimento", async (source, viewer) =>
        {
            int index = PageIndexInCurrentRevision(viewer.CurrentPage - 1);
            string path = TemporaryEditPath();
            try
            {
                await Task.Run(() => File.Copy(source, path));
                await using var trial = new MainViewModel(_documentService, _fileDialog, _imageDialogs, _protectedEditor,
                    _officeExport, _copiaEditavel, dialogs: _dialogs) { IsFormPreview = true };
                if (!await trial.OpenDocumentAsync(path, revisionPath: path) || trial.Viewer == null)
                { StatusText = "Não foi possível abrir a prévia do formulário."; return; }
                await trial._classificationTask;
                if (trial.Viewer.ObjectProvider == null)
                { StatusText = "Não foi possível preparar os campos para preenchimento."; return; }
                if (!trial.FormFields.Any(f => f.IsVisibleOnPage && !f.IsFlattened))
                { StatusText = "O documento não tem campos de formulário visíveis."; return; }
                trial.Viewer.IsEditMode = false;
                trial.Viewer.GoToPage(Math.Clamp(index + 1, 1, trial.Viewer.PageCount));
                var pageFields = trial.FormFields.Where(f => f.IsVisibleOnPage && !f.IsFlattened && f.PageIndex == index).ToArray();
                var matching = pageFields.Where(f => SelectedFormField is { } selected &&
                    f.Name == selected.Name && f.OnState == selected.OnState);
                trial.SelectedFormField = matching.FirstOrDefault(f => f.Bounds == SelectedFormField?.Bounds) ??
                    matching.FirstOrDefault() ?? pageFields.FirstOrDefault();
                show(trial);
                StatusText = "Prévia encerrada. Você pode continuar preparando o formulário.";
            }
            finally { DiscardRevision(path); }
        }, useViewerSnapshotWhenClean: true);

    internal Task CreateFieldGridAsync(Func<int, IReadOnlyList<PdfFormField>, ModelMatrix, ModelBounds, FieldGridSelection?> choose) =>
        WithCurrentRevisionAsync("Criar grade de campos", async (source, viewer) =>
        {
            int page = PageIndexInCurrentRevision(viewer.CurrentPage - 1);
            using var document = _documentService.Open(source);
            if ((uint)page >= document.PageCount) { StatusText = "Escolha uma página do documento."; return; }
            var fields = await Task.Run(() => AcroFormEngine.ReadFields(source)
                .Where(f => f.PageIndex == page && f.IsVisibleOnPage && f.CanChangeWidget).ToArray());
            if (fields.Length == 0) { StatusText = "Escolha uma página com campos de formulário."; return; }
            var size = document.GetPageSize(page);
            var view = ModelMatrix.DisplayToPage(new(0, 0, size.Width, size.Height), viewer.ViewRotation);
            var matrix = view.Multiply(document.DisplayToPage(page));
            var area = viewer.ViewRotation is 90 or 270 ? new ModelBounds(0, 0, size.Height, size.Width) : new(0, 0, size.Width, size.Height);
            if (choose(page + 1, fields, matrix, area) is not { } grid || !ConfirmarPerdaDeAssinatura()) return;
            string revision = TemporaryEditPath();
            try
            {
                await Task.Run(() => FormFieldGrid.Write(source, grid, matrix, area, revision, default));
                if (await AdoptEditedRevisionAsync(viewer, revision, "Criar grade de campos"))
                {
                    _viewer!.GoToPage(page + 1);
                    StatusText = $"Grade criada com {grid.Rows} linha(s) e {grid.Columns} coluna(s).";
                }
            }
            finally { DiscardRevision(revision); }
        });

    internal Task ArrangeFormFieldsAsync(Func<int, IReadOnlyList<PdfFormField>, FieldLayoutSelection?> choose) =>
        WithCurrentRevisionAsync("Alinhar e distribuir campos", async (source, viewer) =>
        {
            var position = PageIndexInCurrentRevision(viewer.CurrentPage - 1);
            using var document = _documentService.Open(source);
            if ((uint)position >= document.PageCount) return;
            var fields = await Task.Run(() => AcroFormEngine.ReadFields(source)
                .Where(f => f.PageIndex == position && f.IsVisibleOnPage && f.CanChangeWidget).ToArray());
            if (fields.Length < 2) { StatusText = "A página precisa de pelo menos dois campos visíveis."; return; }
            if (choose(position + 1, fields) is not { } selection || !ConfirmarPerdaDeAssinatura()) return;
            var size = document.GetPageSize(position);
            var displayToPage = ModelMatrix.DisplayToPage(new(0, 0, size.Width, size.Height), viewer.ViewRotation)
                .Multiply(document.DisplayToPage(position));
            string revision = TemporaryEditPath();
            try
            {
                int count = await Task.Run(() => FormFieldLayout.Apply(source, displayToPage, selection, revision, default));
                if (count == 0) { StatusText = "Os campos já estão na disposição escolhida."; return; }
                if (await AdoptEditedRevisionAsync(viewer, revision, "Organizar campos do formulário"))
                {
                    _viewer!.GoToPage(position + 1);
                    StatusText = $"Disposição atualizada na página {position + 1}. Campos alterados: {count}.";
                }
            }
            finally { DiscardRevision(revision); }
        });

    private void RefreshFormFieldsList()
    {
        var fields = _viewer is null ? [] : CollectAllPageModels().SelectMany(page => page.FormFields).ToArray();
        if (!FormFields.SequenceEqual(fields))
        {
            var previousId = SelectedFormField?.Id;
            FormFields.Clear();
            foreach (var field in fields) FormFields.Add(field);
            SelectedFormField = fields.FirstOrDefault(f => f.Id == previousId) ?? fields.FirstOrDefault();
        }
        SyncFormEditor();
    }

    private void PrepareFormOnDocument()
    {
        if (_viewer is null) return;
        var pages = CollectAllPageModels();
        if (pages.Count == 0) return;

        var candidates = AcroFormEngine.PrepareFormFields(pages);
        if (candidates.Count == 0)
        {
            StatusText = "Nenhum novo campo detectado automaticamente; use '+ Campo Texto' para adicionar.";
            OpenInspectorTab("Formularios");
            return;
        }

        var byPage = pages.ToDictionary(p => p.PageIndex);
        var entries = candidates
            .Where(c => byPage.ContainsKey(c.PageIndex))
            .Select(c => (byPage[c.PageIndex], c))
            .ToList();

        if (_viewer.AddFormFieldsBatch(entries))
        {
            RefreshFormFieldsList();
            IsFormsPaneOpen = true;
            ActiveInspectorTabIndex = 5;
            StatusText = $"Preparar Formulário: {entries.Count} campo(s) interativo(s) detectado(s)";
        }
    }

    internal void AddFormButton(string? action, IReadOnlyList<string>? targets = null)
    {
        if (!CanInteract || !Enum.TryParse<PdfFormActionKind>(action, out var kind)) return;
        var caption = kind switch
        {
            PdfFormActionKind.NextPage => "Próxima página",
            PdfFormActionKind.PreviousPage => "Página anterior",
            PdfFormActionKind.FirstPage => "Primeira página",
            PdfFormActionKind.LastPage => "Última página",
            PdfFormActionKind.ResetForm => "Restaurar formulário",
            PdfFormActionKind.HideFields => "Ocultar campos",
            PdfFormActionKind.ShowFields => "Mostrar campos",
            _ => null
        };
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (caption is null || page is null || Viewer is null) return;
        if (kind is PdfFormActionKind.HideFields or PdfFormActionKind.ShowFields && targets is not { Count: > 0 })
        {
            StatusText = "Selecione os campos que o botão deve mostrar ou ocultar.";
            return;
        }
        var field = new PdfFormField
        {
            PageIndex = page.PageIndex,
            Name = string.IsNullOrWhiteSpace(NewFormFieldName) ? $"botao_{FormFields.Count + 1}" : NewFormFieldName.Trim(),
            Kind = PdfFormFieldKind.PushButton,
            ButtonAction = kind,
            VisibilityTargets = targets ?? [],
            ButtonCaption = string.IsNullOrWhiteSpace(NewFormFieldName) ? caption : NewFormFieldName.Trim(),
            Bounds = page.DisplayToPage.TransformBounds(new(bounds.Left, bounds.Bottom, Math.Max(100, bounds.Width), 24)),
            AppearanceRotation = page.Rotation, TextAlignment = 1
        };
        if (!Viewer.AddFormField(field)) return;
        RefreshFormFieldsList();
        SelectedFormField = field;
        StatusText = $"Botão criado na página {page.PageIndex + 1}";
    }

    private void AddWritableField(PdfFormFieldKind kind, bool rich = false)
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;

        var prefix = kind == PdfFormFieldKind.SignatureField ? "assinatura" : "campo";
        var name = string.IsNullOrWhiteSpace(_newFormFieldName) ? $"{prefix}_{FormFields.Count + 1}" : _newFormFieldName.Trim();
        if (kind == PdfFormFieldKind.SignatureField && FormFields.Any(f => f.Name == name))
        { StatusText = "Escolha um nome exclusivo para o campo de assinatura."; return; }
        var field = new PdfFormField
        {
            PageIndex = page.PageIndex,
            Name = name,
            Kind = kind,
            Bounds = page.DisplayToPage.TransformBounds(new(bounds.Left, bounds.Bottom, Math.Max(150, bounds.Width),
                kind == PdfFormFieldKind.SignatureField ? 48 : rich ? 60 : 22)),
            OriginalFieldFlags = rich ? 1 << 25 : 0,
            IsMultiline = rich,
            DefaultRichStyle = rich ? "font-family:Arial;font-size:11pt" : "",
            AppearanceRotation = page.Rotation,
            Value = string.Empty,
        };

        if (_viewer.AddFormField(field))
        {
            RefreshFormFieldsList();
            SelectedFormField = field;
            IsFormsPaneOpen = true;
            ActiveInspectorTabIndex = 5;
            StatusText = $"Campo '{field.Name}' criado na pág. {page.PageIndex + 1}";
        }
    }

    internal void AddBarcodeField(Func<PageModel, ModelBounds, IReadOnlyList<PdfFormField>, string, PdfFormField?> choose)
    {
        var (page, anchor) = ResolveTargetAnnotationRegion();
        if (page == null || _viewer == null || IsBusy || IsReadOnlyDocument) return;
        if (choose(page, anchor, FormFields.ToArray(), NewFormFieldName) is not { } field || !_viewer.AddFormField(field)) return;
        RefreshFormFieldsList();
        SelectedFormField = field;
        IsFormsPaneOpen = true;
        ActiveInspectorTabIndex = 5;
        StatusText = $"Campo de código de barras criado na página {page.PageIndex + 1}.";
    }

    private void AddCheckBoxFormField()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;

        var name = string.IsNullOrWhiteSpace(_newFormFieldName) ? $"check_{FormFields.Count + 1}" : $"{_newFormFieldName.Trim()}_cb";
        var field = new PdfFormField
        {
            PageIndex = page.PageIndex,
            Name = name,
            Kind = PdfFormFieldKind.CheckBox,
            Bounds = page.DisplayToPage.TransformBounds(new(bounds.Left, bounds.Bottom, 16, 16)),
            AppearanceRotation = page.Rotation,
            Value = "Off",
            IsChecked = false,
        };

        if (_viewer.AddFormField(field))
        {
            RefreshFormFieldsList();
            SelectedFormField = field;
            IsFormsPaneOpen = true;
            ActiveInspectorTabIndex = 5;
            StatusText = $"Caixa de seleção '{field.Name}' criada na pág. {page.PageIndex + 1}";
        }
    }

    private void UpdateSelectedFormField()
    {
        if (_viewer is null || SelectedFormField is null) return;
        if (_viewer.UpdateFormField(SelectedFormField, _formFieldEditValue, _formFieldEditChecked))
        {
            RefreshFormFieldsList();
            StatusText = $"Campo '{SelectedFormField?.Name}' preenchido";
        }
    }

    private void FlattenAllForms()
    {
        if (_viewer is null) return;
        var activeFields = FormFields.Where(f => f.CanChangeWidget).ToList();
        if (activeFields.Count == 0)
        {
            StatusText = "Nenhum campo ativo para achatar.";
            return;
        }

        if (_viewer.FlattenFormFields(activeFields))
        {
            RefreshFormFieldsList();
            StatusText = $"{activeFields.Count} campo(s) achatado(s) no conteúdo da página";
        }
    }

    private const string FillSignSignatureSubject = "Assinatura visual";

    private bool HasUnsavedSignatureAnnotations() =>
        _viewer?.GetOverlayPages().Any(p => p.Annotations.Any(a =>
            a.Kind == PdfAnnotationKind.Stamp &&
            string.Equals(a.Subject, FillSignSignatureSubject, StringComparison.Ordinal))) == true;

    private void AddFillSignSignature()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var sig = FillAndSignEngine.CreateSignatureMark(page.PageIndex, bounds.Left, bounds.Bottom, _signerNameText);
        if (string.IsNullOrWhiteSpace(sig.Subject)) sig.Subject = FillSignSignatureSubject;
        if (_viewer.AddAnnotationItem(sig, $"Assinar ({sig.Text})"))
        {
            RefreshPageAnnotationsList();
            OnPropertyChanged(nameof(CanClearAnySignature));
            ClearAllSignaturesCommand.NotifyCanExecuteChanged();
            StatusText = $"Rubrica/assinatura '{sig.Text}' inserida na pág. {page.PageIndex + 1}";
        }
    }

    private void AddFillSignCheck()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var mark = FillAndSignEngine.CreateCheckMark(page.PageIndex, bounds.Left, bounds.Bottom);
        if (_viewer.AddAnnotationItem(mark, "Inserir ✓"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Marca ✓ inserida na pág. {page.PageIndex + 1}";
        }
    }

    private void AddFillSignCross()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var mark = FillAndSignEngine.CreateCrossMark(page.PageIndex, bounds.Left, bounds.Bottom);
        if (_viewer.AddAnnotationItem(mark, "Inserir ✕"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Marca ✕ inserida na pág. {page.PageIndex + 1}";
        }
    }

    // ----------------------------------------- Fase 6: Redação Real, Assinatura PAdES, Comparar & PDF/A ----

    private void ApplyTrueRedactionOnDocument()
    {
        if (_viewer is null) return;
        var pages = CollectAllPageModels();
        try
        {
            if (pages.Count != _viewer.PageCount) throw new NotSupportedException("Aguarde a análise de todas as páginas.");
            RedactedPdfPublication.RequireSearchablePages(pages);
        }
        catch (NotSupportedException ex)
        {
            StatusText = RedactionSummaryText = ex.Message;
            return;
        }
        var matches = PdfRedactionEngine.FindCandidates(
            pages,
            _selectedRedactionPreset,
            _redactionSearchText,
            isRegex: false);
        if (matches.Count == 0)
        {
            RedactionSummaryText = "Nenhuma ocorrência encontrada.";
            StatusText = RedactionSummaryText;
            return;
        }

        if (_viewer.ApplyTrueRedaction(matches))
        {
            RefreshPageAnnotationsList();
            RedactionSummaryText = $"{matches.Count} bloco(s) marcados. Salvar abre a escolha de uma cópia com todas as páginas em imagem.";
            StatusText = RedactionSummaryText;
        }
    }

    private async Task SignWithPfxAsync()
    {
        if (_viewer is null || IsBusy) return;
        if (string.IsNullOrWhiteSpace(_pfxCertificatePath) || !File.Exists(_pfxCertificatePath))
        {
            SignatureStatusText = "Informe o caminho de um certificado .pfx válido.";
            StatusText = SignatureStatusText;
            return;
        }

        try
        {
            using var cert = PdfDigitalSigner.LoadPfx(_pfxCertificatePath, _pfxPassword);
            PfxPassword = string.Empty;
            await SignWithCertificateAsync(cert);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            SignatureStatusText = StatusText = "Não foi possível abrir o PFX. Confira o arquivo e a senha.";
        }
    }

    internal async Task SignWithCertificateAsync(System.Security.Cryptography.X509Certificates.X509Certificate2 certificate)
    {
        if (_viewer is not { } viewer || IsBusy || IsReadOnlyDocument || !viewer.CommitPendingText()) return;
        if (_publishedRevision is not null && !await RetryPublishedOpenAsync()) return;
        var field = UseSelectedSignatureField && SelectedFormField is { IsSignatureField: true } ? SelectedFormField : null;
        if (field is not null && !CanSignSelectedField)
        {
            SignatureStatusText = StatusText = field.IsSigned ? "O campo selecionado já foi assinado." : "O campo de assinatura selecionado está bloqueado.";
            return;
        }
        TimestampTokenProvider? timestampProvider = null;
        if (IncludeSignatureTimestamp)
        {
            timestampProvider = SignatureTimestampProviderOverride;
            if (timestampProvider is null)
            {
                var tsaUrl = !string.IsNullOrWhiteSpace(SignatureTimestampServerUrl)
                    ? SignatureTimestampServerUrl.Trim()
                    : SignatureDefaults.EffectiveTimestampUrl;
                if (!TimestampServerProfile.IsValidUrl(tsaUrl))
                {
                    SignatureStatusText = StatusText = "Configure um servidor de carimbo de tempo válido nas Preferências ou desmarque o carimbo de tempo.";
                    return;
                }
                timestampProvider = (signatureBytes, hashAlgorithm) =>
                    Rfc3161TimestampClient.RequestToken(tsaUrl, signatureBytes, hashAlgorithm);
            }
        }
        int page = SignaturePageInCurrentRevision(viewer);
        if (page < 0) return;
        if (HasUnsavedEdits && !ConfirmarPerdaDeAssinatura()) return;
        var destination = ChooseSaveDestination(HasRedactions(viewer.GetOverlayPages()));
        if (string.IsNullOrEmpty(destination)) return;
        var reason = SignatureReason;
        var location = SignatureLocation;
        var contact = SignatureContact;
        var appearance = SignatureStyle;
        if (!TryGetEditPlans(viewer, out var plans)) return;
        var digest = new System.Security.Cryptography.HashAlgorithmName(SignatureDigest.Replace("-", ""));
        var usePades = !UseCompatibilitySignature;
        var saved = await WriteAndReloadAsync(_session?.ActiveBaselinePath ?? viewer.SourcePath, destination,
            plans, staged =>
            {
                if (field is null)
                    PdfDigitalSigner.SignPdf(staged, staged, certificate, reason, location, pageIndex: page, digest: digest,
                        usePades: usePades, contactInfo: contact, appearance: appearance, textLayout: WindowsSignatureText.Draw,
                        timestampProvider: timestampProvider);
                else
                    PdfDigitalSigner.SignField(staged, staged, certificate, field.Name, page, reason, location, digest: digest,
                        usePades: usePades, contactInfo: contact, appearance: appearance, textLayout: WindowsSignatureText.Draw,
                        timestampProvider: timestampProvider);
            });
        if (saved && _publishedRevision is null) await SignatureCheck;
    }

    private Task ClearSelectedSignatureAsync() =>
        SelectedFormField is { IsSignatureField: true, IsSigned: true } field
            ? ClearSignatureFieldsCoreAsync(field.Name)
            : Task.CompletedTask;

    private async Task ClearAllSignaturesAsync()
    {
        if (_viewer is not { } viewer || IsBusy || IsReadOnlyDocument || !viewer.CommitPendingText()) return;
        var unsavedMarks = viewer.GetOverlayPages()
            .SelectMany(p => p.Annotations)
            .Where(a => a.Kind == PdfAnnotationKind.Stamp &&
                        string.Equals(a.Subject, FillSignSignatureSubject, StringComparison.Ordinal))
            .ToArray();
        if (unsavedMarks.Length > 0)
        {
            viewer.RemoveAnnotationItems(unsavedMarks);
            RefreshPageAnnotationsList();
            OnPropertyChanged(nameof(CanClearAnySignature));
            ClearAllSignaturesCommand.NotifyCanExecuteChanged();
        }
        if (TemAssinatura || FormFields.Any(f => f.IsSignatureField && f.IsSigned))
        {
            await ClearSignatureFieldsCoreAsync(null);
        }
        else if (unsavedMarks.Length > 0)
        {
            StatusText = SignatureStatusText = $"{unsavedMarks.Length} assinatura(s) não salva(s) removida(s).";
        }
    }

    internal async Task ClearSignatureFieldsCoreAsync(string? fieldName)
    {
        if (_viewer is not { } viewer || IsBusy || IsReadOnlyDocument || !viewer.CommitPendingText()) return;
        if (_publishedRevision is not null && !await RetryPublishedOpenAsync()) return;
        if (HasUnsavedEdits && !ConfirmarPerdaDeAssinatura()) return;
        var destination = ChooseSaveDestination(HasRedactions(viewer.GetOverlayPages()), saveAs: true);
        if (string.IsNullOrEmpty(destination)) return;
        if (!TryGetEditPlans(viewer, out var plans)) return;
        int clearedCount = 0;
        var saved = await WriteAndReloadAsync(_session?.ActiveBaselinePath ?? viewer.SourcePath, destination,
            plans, staged => clearedCount = PdfDigitalSigner.ClearSignatureFields(staged, staged, fieldName));
        if (saved)
        {
            StatusText = SignatureStatusText = fieldName is null
                ? $"{clearedCount} assinatura(s) digital(is) removida(s) em '{Path.GetFileName(destination)}'."
                : $"Assinatura do campo '{fieldName}' removida em '{Path.GetFileName(destination)}'.";
            if (_publishedRevision is null) await SignatureCheck;
        }
    }

    internal string? SignatureSourcePath => _session?.ActiveBaselinePath;

    internal int SignaturePageInCurrentRevision(PdfViewerViewModel viewer)
    {
        var original = UseSelectedSignatureField && SelectedFormField is { IsSignatureField: true } field
            ? field.PageIndex : viewer.CurrentPage - 1;
        int index = PageIndexInCurrentRevision(original);
        if (index < 0) StatusText = SignatureStatusText = "A página escolhida foi removida. Selecione outra página para assinar.";
        return index;
    }

    private void CheckSignatureOnOpen()
    {
        _verifiedSignatureSummary = null;
        if (TemAssinatura && !VerifySignaturesOnOpen)
        {
            SignatureStatusText = "Verificação automática de assinaturas desativada nas preferências.";
            SignatureCheck = Task.CompletedTask;
            return;
        }
        SignatureStatusText = "";
        SignatureCheck = TemAssinatura ? CheckSignatureAsync(false) : Task.CompletedTask;
    }

    private Task VerifyDigitalSignaturesOnDocument() => SignatureCheck = CheckSignatureAsync(true);

    private async Task CheckSignatureAsync(bool showInStatusBar)
    {
        if (_viewer is not { } viewer || SignatureSourcePath is not { } path) return;
        _signatureCheckCancellation?.Cancel();
        using var check = new CancellationTokenSource();
        _signatureCheckCancellation = check;
        _verifiedSignatureSummary = "Verificando a assinatura…";
        OnPropertyChanged(nameof(FaixaAssinatura));
        try
        {
            var verificationOptions = new SignatureVerificationOptions(SignatureVerificationTimeMode);
            var results = await Task.Run(() => PdfDigitalSigner.VerifyPdfSignatures(path, verificationOptions, check.Token), check.Token);
            if (check.IsCancellationRequested || !ReferenceEquals(viewer, _viewer)) return;
            if (results.Count == 0)
            {
                SignatureStatusText = "Nenhuma assinatura criptográfica (/Type /Sig) encontrada.";
            }
            else
            {
                SignatureStatusText = string.Join(
                    " | ",
                    results.Select(r => r.StatusSummary));
            }
            _verifiedSignatureSummary = results.Count == 0 ? SignatureStatusText :
                string.Join(" · ", results.Select(r => r.StatusLabel).Distinct()) +
                (results.All(r => r.IsValid) && !results.Any(r => r.CoversCurrentRevision) ? ". A última revisão contém alterações posteriores à assinatura." : "");
            if (showInStatusBar)
            {
                if (HasUnsavedEdits) SignatureStatusText = "Há alterações pendentes. Resultado da revisão salva: " + SignatureStatusText;
                StatusText = SignatureStatusText;
            }
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (check.IsCancellationRequested || !ReferenceEquals(viewer, _viewer)) return;
            SignatureStatusText = $"Erro ao verificar assinatura: {ex.Message}";
            _verifiedSignatureSummary = "Validação indisponível.";
            if (showInStatusBar) StatusText = SignatureStatusText;
        }
        finally
        {
            if (ReferenceEquals(_signatureCheckCancellation, check)) _signatureCheckCancellation = null;
            OnPropertyChanged(nameof(FaixaAssinatura));
        }
    }

    private async Task CompareWithAnotherPdfAsync(CancellationToken token)
    {
        if (_viewer is null || IsBusy) return;
        var secondPath = _fileDialog.OpenPdf();
        if (string.IsNullOrWhiteSpace(secondPath) || !File.Exists(secondPath))
        {
            return;
        }

        await CompareAgainstPathAsync(secondPath, (current, currentCount, other, otherCount) =>
        {
            var picker = new ComparisonPagesWindow(current, currentCount, other, otherCount, OcrLanguage) { Owner = MainWindow.ActiveDialogOwner };
            return picker.ShowDialog() == true ? picker.Selection : null;
        }, token);
    }

    /// <summary>Compara o documento atual contra um segundo PDF informado.</summary>
    public Task CompareAgainstPathAsync(string secondPdfPath) => CompareAgainstPathAsync(secondPdfPath, null);

    internal async Task CompareAgainstPathAsync(string secondPdfPath, Func<string, int, string, int, ComparisonRanges?>? choosePages,
        CancellationToken token = default)
    {
        if (_viewer is not { } viewer || IsBusy || string.IsNullOrWhiteSpace(secondPdfPath) || !viewer.CommitPendingText()) return;
        string? temporary = null;
        bool comparing = true;
        IsBusy = true;
        try
        {
            token.ThrowIfCancellationRequested();
            if (HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
            }
            var source = temporary ?? viewer.SourcePath;
            ComparisonRanges? ranges = null;
            using var currentRead = File.OpenRead(source);
            using var comparisonRead = File.OpenRead(secondPdfPath);
            if (choosePages is not null)
            {
                var counts = await Task.Run(() =>
                {
                    using var left = _documentService.Open(source);
                    using var right = _documentService.Open(secondPdfPath);
                    return (Left: left.PageCount, Right: right.PageCount);
                }, token);
                token.ThrowIfCancellationRequested();
                ranges = choosePages(viewer.FilePath, counts.Left, secondPdfPath, counts.Right);
                if (ranges is null) return;
            }
            var progress = new Progress<(int Pair, int Count)>(p =>
            {
                if (comparing) StatusText = CompareSummaryText = $"Comparando páginas · {p.Pair} de {p.Count}";
            });
            var report = await Task.Run(() => DocumentCompareEngine.CompareRawFiles(source, secondPdfPath, ranges, token, progress), token);
            comparing = false;
            token.ThrowIfCancellationRequested();
            CompareSummaryText = report.Summary;
            var first = report.Pages.FirstOrDefault(p => p.HasChanges && p.CurrentPage.HasValue);
            if (first?.CurrentPage is int page) viewer.GoToPage(page);
            ComparisonReady?.Invoke(source, viewer.FilePath, secondPdfPath, report);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { CompareSummaryText = "Comparação cancelada."; }
        catch (Exception ex)
        {
            CompareSummaryText = $"Falha ao comparar os documentos: {ex.Message}";
        }
        finally { comparing = false; DiscardRevision(temporary); IsBusy = false; }
        StatusText = CompareSummaryText;
    }

    private async Task ExportPrintCopyAsync(CancellationToken token)
    {
        if (_viewer is not { } viewer || IsBusy || !viewer.CommitPendingText()) return;
        var format = SelectedPrintFormat;
        string? profile = null;
        if (format.StartsWith("PDF/X", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(OutputProfilePath))
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Title = "Perfil ICC da gráfica", Filter = "Perfil ICC|*.icc;*.icm" };
            if (picker.ShowDialog() != true) return;
            profile = picker.FileName;
        }
        var suggested = Path.GetFileNameWithoutExtension(viewer.FilePath) + "-" + format.Replace("/", "").Replace(":", "-") + ".pdf";
        var output = _fileDialog.SavePdfAs(Path.Combine(Path.GetDirectoryName(viewer.FilePath)!, suggested));
        if (output is null) return;
        if (Tabs.Select(t => t.FilePath).Append(viewer.FilePath).Append(viewer.SourcePath)
            .OfType<string>().Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase)))
        {
            _dialogs.Show("Escolha um nome diferente dos documentos abertos.", "Exportar cópia");
            return;
        }
        string? temporary = null;
        IsBusy = true;
        try
        {
            if (HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
            }
            await PrintCopyExporter.ExportAsync(temporary ?? viewer.SourcePath, output, format, profile, token,
                new PdfOutputIntent(OutputProfilePath, OutputConditionIdentifier, OutputCondition),
                ColorManagementDefaults.RenderingIntent, ColorManagementDefaults.BlackPointCompensation);
            StatusText = $"Cópia {format} exportada em {output}";
        }
        catch (OperationCanceledException) { StatusText = "Exportação cancelada."; }
        catch (Exception ex) { _dialogs.Show(ex.Message, "Exportar cópia", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { DiscardRevision(temporary); IsBusy = false; }
    }

    internal async Task ExportArchivedScanAsync(string source)
    {
        if (!CanInteract) return;
        var destination = _fileDialog.SavePdfAs(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Digitalização PDF-A.pdf"));
        if (destination is null) return;
        var windows = Application.Current?.Windows.OfType<MainWindow>().Select(window => window.DataContext).OfType<MainViewModel>() ?? [];
        var openPaths = windows.Append(this).SelectMany(model => model.Tabs.Select(tab => tab.FilePath)
            .Append(model.Viewer?.FilePath).Append(model.Viewer?.SourcePath)).OfType<string>();
        if (openPaths.Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Escolha um nome diferente dos documentos abertos.");
        IsBusy = true;
        try
        {
            StatusText = "Convertendo a digitalização e verificando a conformidade PDF/A-2b…";
            await PrintCopyExporter.ExportAsync(source, destination, "PDF/A-2b", null, CancellationToken.None);
            StatusText = $"Digitalização PDF/A-2b validada e salva em {destination}";
        }
        catch { StatusText = "Falha ao exportar a digitalização para PDF/A-2b."; throw; }
        finally { IsBusy = false; }
    }

    private async Task ExportSeparationsAsync(CancellationToken token)
    {
        if (_viewer is not { } viewer || IsBusy || !viewer.CommitPendingText()) return;
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Pasta para as chapas de cor" };
        if (picker.ShowDialog() != true) return;
        string? temporary = null;
        IsBusy = true;
        try
        {
            if (HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
            }
            var folder = await ColorSeparations.ExportAsync(temporary ?? viewer.SourcePath, picker.FolderName,
                viewer.FilePath, SelectedPlateResolution, token);
            StatusText = $"Chapas TIFF exportadas em {folder}";
        }
        catch (OperationCanceledException) { StatusText = "Exportação cancelada."; }
        catch (Exception ex) { _dialogs.Show(ex.Message, "Separações de cores", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { DiscardRevision(temporary); IsBusy = false; }
    }

    private async Task AuditRedactionsAsync()
    {
        if (_viewer is not { } viewer || IsBusy || !viewer.CommitPendingText()) return;
        string? temporary = null;
        IsBusy = true;
        try
        {
            if (HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
            }
            var findings = await RedactionAudit.InspectAsync(temporary ?? viewer.SourcePath);
            RedactionSummaryText = findings.Count == 0
                ? "A inspeção não detectou indícios de tarja falsa."
                : $"Possíveis tarjas falsas: {findings.Count}." + Environment.NewLine +
                  string.Join(Environment.NewLine, findings.GroupBy(f => f.Page).OrderBy(g => g.Key)
                      .Select(g => $"Página {g.Key} · {g.Count()} ocorrência(s)"));
        }
        catch (Exception ex) { RedactionSummaryText = $"Inspeção interrompida. {ex.Message}"; }
        finally { DiscardRevision(temporary); IsBusy = false; }
    }

    private Task InspectDeclaredStandardsAsync() => WithCurrentRevisionAsync("Padrões declarados", async (source, viewer) =>
    {
        var version = _validationVersion;
        var identifiers = await Task.Run(() => PdfXmpPacket.ReadDeclaredStandards(source));
        if (version == _validationVersion && ReferenceEquals(viewer, _viewer))
            DeclaredStandardsText = identifiers.Count == 0 ? "Nenhuma identificação PDF/A, PDF/X ou PDF/UA encontrada."
                : string.Join(Environment.NewLine, identifiers);
    }, useViewerSnapshotWhenClean: true);

    private Task ValidatePdfAOnDocumentAsync() => ValidateConformanceAsync(SelectedValidationProfile);

    internal Task ValidateDeclaredArchiveAsync()
    {
        if (Viewer?.ArchiveReadLevel is not { } level) return Task.CompletedTask;
        if (PdfAEngine.Profiles.Contains(level)) return ValidateConformanceAsync(level);
        StatusText = $"O perfil declarado ({level}) não é reconhecido pelo validador.";
        return Task.CompletedTask;
    }

    private async Task ValidateConformanceAsync(string profile)
    {
        if (_viewer is not { } viewer || IsBusy || !viewer.CommitPendingText()) return;
        var version = _validationVersion;
        string summary;
        string? temporary = null;
        IsBusy = true;
        try
        {
            if (HasUnsavedEdits)
            {
                temporary = await CreateCurrentRevisionAsync(viewer);
                if (temporary is null) return;
            }
            var path = temporary ?? viewer.SourcePath;
            if (PrintPreflight.Profiles.Contains(profile))
            {
                var issues = await Task.Run(() => PrintPreflight.Inspect(path, profile));
                summary = issues.Count == 0 ? $"{profile} · sem ocorrências nas verificações estruturais de pré-impressão."
                    : string.Join(Environment.NewLine, issues);
            }
            else
            {
                var report = await Task.Run(() => PdfAEngine.Validate(path, profile));
                summary = report.IsCompliant ? $"{profile} validado pelo veraPDF."
                    : string.Join(Environment.NewLine, report.Issues.Select(i => $"{i.Rule} · {i.Message}"));
            }
        }
        catch (Exception ex)
        {
            summary = $"Conformidade não verificada. Falha na validação: {ex.Message}";
        }
        finally { DiscardRevision(temporary); IsBusy = false; }
        if (_validationVersion == version && ReferenceEquals(_viewer, viewer))
            StatusText = PdfAStatusText = summary;
    }

    private async Task ConvertToPdfA2bAsync()
    {
        if (_viewer is null || IsBusy || !_viewer.CommitPendingText() || !ConfirmarPerdaDeAssinatura()) return;
        if (_publishedRevision is not null && !await RetryPublishedOpenAsync()) return;
        var marked = HasRedactions(_viewer.GetOverlayPages());
        var destination = ChooseSaveDestination(marked);
        if (string.IsNullOrEmpty(destination)) return;
        var title = Path.GetFileNameWithoutExtension(destination);
        if (!TryGetEditPlans(_viewer, out var plans)) return;
        var saved = await WriteAndReloadAsync(_session?.ActiveBaselinePath ?? _viewer.SourcePath,
            destination, plans,
            // The redaction writer already supplies fresh archival metadata and an embedded output profile.
            marked ? null : staged => PdfAEngine.ApplyPdfA2bComplianceMetadata(staged, staged, title));
        if (saved && _publishedRevision is null) await ValidatePdfAOnDocumentAsync();
    }

    // ----------------------------------------- Fase 7: Action Wizard & Assistente Local Offline ----

    private async Task RunSelectedActionWizardAsync()
    {
        if (_viewer is null || IsBusy || !_viewer.CommitPendingText() || !ConfirmarPerdaDeAssinatura()) return;
        if (_publishedRevision is not null && !await RetryPublishedOpenAsync()) return;
        var preset = _selectedActionWizardPreset;
        var redact = preset.Steps.Any(s => s.Kind == ActionWizardStepKind.TrueRedactionCpfEmail);
        var destination = ChooseSaveDestination(redact || HasRedactions(_viewer.GetOverlayPages()));
        if (string.IsNullOrEmpty(destination)) return;
        ActionWizardReport? report = null;
        if (!TryGetEditPlans(_viewer, out var plans)) return;
        var saved = await WriteAndReloadAsync(_session?.ActiveBaselinePath ?? _viewer.SourcePath,
            destination, plans, staged =>
            {
                // Analyze the private, fully edited revision. The wizard may mutate these
                // models, including on failure, without changing the user's live session.
                var model = new PdfAnalyzer().Analyze(staged);
                if (model.PageCount == 0 || model.HasErrors || model.Pages.Any(p => p.AnalysisFailed))
                    throw new InvalidDataException("O assistente não conseguiu analisar todas as páginas.");
                foreach (var field in AcroFormEngine.ReadFields(staged))
                    model.Pages[field.PageIndex].FormFields.Add(field);
                report = ActionWizardEngine.Execute(staged, staged, model.Pages, preset,
                    documentTitle: Path.GetFileNameWithoutExtension(destination));
            });
        if (saved && report is not null && _publishedRevision is null)
            StatusText = report.Summary;
        ActionWizardStatusText = StatusText;
    }

    private void GenerateLocalSummary()
    {
        if (_viewer is null) return;
        var pages = CollectAllPageModels();
        var result = string.IsNullOrWhiteSpace(_assistantQuestionText)
            ? LocalDocumentSummarizer.Summarize(pages, Path.GetFileName(_viewer.FilePath))
            : LocalDocumentSummarizer.AnswerQuestion(pages, _assistantQuestionText);

        LocalSummaryText = result.SummaryText;
        SummaryCitations.Clear();
        foreach (var c in result.Citations)
        {
            SummaryCitations.Add(c);
        }

        StatusText = string.IsNullOrWhiteSpace(_assistantQuestionText)
            ? $"Resumo local gerado ({result.Citations.Count} citação(ões))"
            : $"Pesquisa local concluída ({result.Citations.Count} citação(ões))";
    }

    private void NavigateToCitation(DocumentCitation? citation)
    {
        if (citation is null || _viewer is null) return;
        ActiveShellView = "Documento";
        _viewer.GoToPage(citation.OneBasedPageNumber);
        StatusText = $"Citação aberta: Página {citation.OneBasedPageNumber}";
    }

    // ----------------------------------------- Ícone Personalizável & Instalador Rápido ----

    private CustomIconOptions BuildCurrentIconOptions() => new(
        Theme: _selectedIconPreset.Kind,
        BadgeText: _customIconBadgeText,
        ShowPen: true,
        CustomPrimaryHex: _selectedIconPreset.PrimaryHex,
        CustomAccentHex: _selectedIconPreset.AccentHex);

    private void UpdateIconBrushFromPreset(CustomIconPreset preset)
    {
        var parsed = CustomIconGenerator.ParseHexColor(preset.PrimaryHex);
        if (parsed is { } c)
        {
            CustomIconPrimaryBrush = CreateFrozenBrush(Color.FromRgb(c.Red, c.Green, c.Blue));
        }
    }

    private void ApplyCustomIcon()
    {
        try
        {
            var options = BuildCurrentIconOptions();
            var profileDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PDFStudioLocal");
            var icoPath = Path.Combine(profileDir, "custom-appicon.ico");
            CustomIconGenerator.SaveIconFiles(icoPath, Path.Combine(profileDir, "custom-appicon.png"), options);

            if (Application.Current?.MainWindow is { } mainWindow)
            {
                var pngBytes = CustomIconGenerator.BuildPngBytes(options, 256);
                using var ms = new MemoryStream(pngBytes);
                var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame.Freeze();
                mainWindow.Icon = frame;
            }

            InstallerStatusText = $"Ícone '{_selectedIconPreset.Name}' ({_customIconBadgeText}) aplicado.";
            StatusText = InstallerStatusText;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Falha não crítica ao aplicar ícone personalizado.");
            InstallerStatusText = $"Ícone atualizado apenas na interface ({ex.Message}).";
        }
    }

    private void ExportCustomIcon()
    {
        try
        {
            var options = BuildCurrentIconOptions();
            var targetDir = string.IsNullOrWhiteSpace(_installerTargetDirectory)
                ? LocalAppInstaller.GetDefaultInstallDirectory()
                : _installerTargetDirectory;
            Directory.CreateDirectory(targetDir);
            var icoPath = Path.Combine(targetDir, "appicon.ico");
            var pngPath = Path.Combine(targetDir, "appicon.png");
            CustomIconGenerator.SaveIconFiles(icoPath, pngPath, options);
            InstallerStatusText = $"Ícone exportado para {icoPath}.";
            StatusText = InstallerStatusText;
        }
        catch (Exception ex)
        {
            InstallerStatusText = $"Erro ao exportar ícone: {ex.Message}";
            StatusText = InstallerStatusText;
        }
    }

    private async Task RunQuickInstallerAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var sourceDir = string.IsNullOrWhiteSpace(_installerSourceDirectory)
            ? AppContext.BaseDirectory
            : _installerSourceDirectory;
        var targetDir = string.IsNullOrWhiteSpace(_installerTargetDirectory)
            ? LocalAppInstaller.GetDefaultInstallDirectory()
            : _installerTargetDirectory;
        var options = BuildCurrentIconOptions();

        IsBusy = true;
        InstallerProgressPercent = 0;
        InstallerStatusText = "Iniciando instalação rápida local...";
        StatusText = InstallerStatusText;

        try
        {
            var progress = new Progress<InstallerProgress>(p =>
            {
                InstallerProgressPercent = p.Percentage;
                InstallerStatusText = p.Stage;
            });

            var report = await LocalAppInstaller.InstallAsync(
                new LocalInstallOptions(
                    SourceDirectory: sourceDir,
                    TargetDirectory: targetDir,
                    IconOptions: options,
                    CreateDesktopShortcut: false,
                    CreateStartMenuShortcut: false),
                progress).ConfigureAwait(true);

            InstallerProgressPercent = 100;
            InstallerStatusText = report.Summary;
            StatusText = report.Summary;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha no instalador rápido local.");
            InstallerStatusText = $"Falha ao instalar: {ex.Message}";
            StatusText = InstallerStatusText;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
