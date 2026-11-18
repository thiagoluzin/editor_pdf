using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
public sealed class MainViewModel : ObservableObject, IDisposable, IAsyncDisposable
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
    /// S25: quem pede a senha ao usuário. Só é usado quando o arquivo exige.
    /// </summary>
    private readonly IPasswordPrompt _passwordPrompt;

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
    private string _statusText = "Pronto";
    private int? _selectedZoomPreset;
    private int? _targetPage;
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
    private bool _isSmartPageInvert;
    private string _activeShellView = "Inicio";
    private int _activeLeftRailTabIndex;
    private bool _isCommentsPaneOpen;
    private bool _outlinesDirty;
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
    private IReadOnlyList<CommandPaletteItem> _filteredPaletteItems = Array.Empty<CommandPaletteItem>();
    private System.Windows.Threading.DispatcherTimer? _livePreviewTimer;
    private CancellationTokenSource? _livePreviewCts;
    private string? _lastKnownDiskSha256;
    private bool _suppressSessionChange;

    // ------------------------------------------------ S20b: OCR da pagina ----

    /// <summary>Disponibilidade dos modelos (T1), consultada a cada abertura.</summary>
    private OcrAvailability? _ocrDisponibilidade;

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

    /// <summary>
    /// Pre-processamento amarrado ao Recognize (T7). O padrao e <c>null</c>:
    /// deskew e perspectiva corrigem a imagem e DESLOCAM as caixas do OCR em
    /// relacao a imagem gravada — e o "fantasma" que a S20 proibe. A escolha
    /// so muda este campo pela janela do painel da S18 (T7), e a recusa de
    /// grade do servico e o portao quando o usuario escolhe um perfil agressivo.
    /// </summary>
    private PreprocessOptions? _ocrPreprocessamento;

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

    public MainViewModel(
        IPdfDocumentService documentService,
        IFileDialogService fileDialog,
        IImageFileDialogs imageDialogs,
        IPasswordPrompt passwordPrompt,
        IOfficeExportPipeline officeExport,
        IEditableCopyPreparer copiaEditavel,
        IPageTriageService? triagem = null,
        IUserDialogs? dialogs = null,
        SessionRecoveryStore? sessionRecovery = null,
        IPdfPrintService? printService = null)
    {
        ArgumentNullException.ThrowIfNull(documentService);
        ArgumentNullException.ThrowIfNull(fileDialog);
        ArgumentNullException.ThrowIfNull(imageDialogs);
        ArgumentNullException.ThrowIfNull(copiaEditavel);
        ArgumentNullException.ThrowIfNull(passwordPrompt);
        ArgumentNullException.ThrowIfNull(officeExport);

        _documentService = documentService;
        _fileDialog = fileDialog;
        _dialogs = dialogs ?? new UserDialogs();
        _imageDialogs = imageDialogs;
        _passwordPrompt = passwordPrompt;
        _officeExport = officeExport;
        _printService = printService ?? new PdfPrintService();
        _copiaEditavel = copiaEditavel;
        _sessionRecovery = sessionRecovery;

        // S27: sem servico injetado, triagem offline pura (Jev desativado).
        _triagem = triagem ?? new PageTriageService(JevOptions.Desativado);

        OpenCommand = new AsyncRelayCommand(OpenAsync, () => !IsBusy);
        ZoomInCommand = new RelayCommand(() => _viewer?.ZoomIn());
        ZoomOutCommand = new RelayCommand(() => _viewer?.ZoomOut());
        FitWidthCommand = new RelayCommand(() => _viewer?.FitWidth());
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

        // Classificacao e diagnostico (S08).
        Diagnostics = new PageDiagnosticsViewModel();
        ToggleDiagnosticsCommand = new RelayCommand(ToggleDiagnostics, () => HasDocument);

        // S20c: o painel de regiões da página escaneada. O render vem do
        // documento aberto (a sessão recusa resolução fora da grade do OCR —
        // armadilha 2) e o conversor congela o BitmapSource para a UI.
        _painelRegioes = new ScannedRegionPanelViewModel(
            _armazemS20c,
            (indice, escala) => _ocrDocumento!.RenderPage(indice, escala, CancellationToken.None),
            static bitmap =>
            {
                using var _ = bitmap;
                return SkiaBitmapConverter.ToBitmapSource(bitmap);
            });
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
            () => _viewer?.CanInspectObjects == true);

        // Pilha de undo/redo (S10). Por enquanto a pilha existe vazia: a S11
        // empilha comandos de edicao conforme o usuario interage. Ctrl+Z e
        // Ctrl+Y estao ligados e vao funcionar de verdade a partir da S11.
        UndoCommand = new RelayCommand(Undo, CanUndo);
        RedoCommand = new RelayCommand(Redo, CanRedo);

        // Salvamento (S12b): grava as edicoes no PDF via IncrementalPatchWriter.
        // Habilita so quando ha edicao ainda nao gravada.
        SaveCommand = new AsyncRelayCommand(async () => { await SaveAsync(); }, () => !IsBusy && (HasUnsavedEdits || _publishedRevision is not null));
        SaveAsCommand = new AsyncRelayCommand(SaveAsAsync, () => !IsBusy && HasDocument);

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

        PrintCommand = new RelayCommand(PrintCurrentDocument, () => HasDocument && _ocrDocumento is not null && !IsBusy);
        ToggleCommandPaletteCommand = new RelayCommand(ToggleCommandPalette);
        CloseCommandPaletteCommand = new RelayCommand(() => IsCommandPaletteOpen = false);
        ExecuteCommandPaletteItemCommand = new RelayCommand<CommandPaletteItem?>(ExecuteCommandPaletteItem);
        OpenNewTabCommand = new AsyncRelayCommand(OpenNewTabFromDialogAsync, () => !IsBusy);
        SelectTabCommand = new RelayCommand<DocumentTabItem?>(SelectTab, tab => tab is not null && !IsBusy);
        CloseTabCommand = new AsyncRelayCommand<DocumentTabItem?>(CloseTabAsync, tab => tab is not null && !IsBusy);
        ToggleSplitViewCommand = new AsyncRelayCommand(ToggleSplitViewAsync, () => HasDocument && !IsBusy);
        ToggleLeftRailCommand = new RelayCommand(() => IsLeftRailExpanded = !IsLeftRailExpanded);
        ToggleDarkModeCommand = new RelayCommand(ToggleDarkMode);
        ToggleSmartPageInvertCommand = new RelayCommand(ToggleSmartPageInvert);

        ShowHomeViewCommand = new RelayCommand(() => ActiveShellView = "Inicio");
        ShowToolsCenterCommand = new RelayCommand(() => ActiveShellView = "Ferramentas");
        ShowDocumentViewCommand = new RelayCommand(() => ActiveShellView = "Documento", () => HasDocument);
        SelectLeftRailTabCommand = new RelayCommand<object?>(SelectLeftRailTab);
        OpenInspectorTabCommand = new RelayCommand<string?>(OpenInspectorTab, _ => HasDocument);

        AddBookmarkCommand = new RelayCommand(AddCurrentPageBookmark, () => HasDocument);
        RemoveBookmarkCommand = new RelayCommand<PdfBookmarkNode?>(RemoveBookmark, b => b is not null && HasDocument);
        NavigateToBookmarkCommand = new RelayCommand<PdfBookmarkNode?>(NavigateToBookmark, b => b is not null && HasDocument);

        AddHighlightCommand = new RelayCommand(AddHighlightAnnotation, () => HasDocument);
        AddUnderlineCommand = new RelayCommand(AddUnderlineAnnotation, () => HasDocument);
        AddStrikeOutCommand = new RelayCommand(AddStrikeOutAnnotation, () => HasDocument);
        AddStickyNoteCommand = new RelayCommand(AddStickyNoteAnnotation, () => HasDocument);
        AddStampCommand = new RelayCommand<string?>(AddStampAnnotation, _ => HasDocument);
        AddRectangleAnnotationCommand = new RelayCommand(AddRectangleAnnotation, () => HasDocument);
        RemoveAnnotationCommand = new RelayCommand<PdfAnnotationItem?>(RemoveAnnotationItem, a => a is not null && HasDocument);

        ApplyHeaderFooterCommand = new RelayCommand(ApplyHeaderFooter, () => HasDocument);
        ApplyWatermarkCommand = new RelayCommand(ApplyWatermark, () => HasDocument);
        ApplyBatesNumberingCommand = new RelayCommand(ApplyBatesNumbering, () => HasDocument);
        ApplyCropCurrentPageCommand = new RelayCommand(ApplyCropCurrentPage, () => HasDocument);
        ResetCropCurrentPageCommand = new RelayCommand(ResetCropCurrentPage, () => HasDocument);

        PrepareFormCommand = new RelayCommand(PrepareFormOnDocument, () => HasDocument);
        AddTextFormFieldCommand = new RelayCommand(AddTextFormField, () => HasDocument);
        AddCheckBoxFormFieldCommand = new RelayCommand(AddCheckBoxFormField, () => HasDocument);
        UpdateSelectedFormFieldCommand = new RelayCommand(UpdateSelectedFormField, () => SelectedFormField is not null && HasDocument);
        FlattenFormsCommand = new RelayCommand(FlattenAllForms, () => FormFields.Any(f => !f.IsFlattened) && HasDocument);
        FillSignSignatureCommand = new RelayCommand(AddFillSignSignature, () => HasDocument);
        FillSignCheckCommand = new RelayCommand(AddFillSignCheck, () => HasDocument);
        FillSignCrossCommand = new RelayCommand(AddFillSignCross, () => HasDocument);

        RedactSensitiveDataCommand = new RelayCommand(ApplyTrueRedactionOnDocument, () => HasDocument);
        SignWithPfxCommand = new AsyncRelayCommand(SignWithPfxAsync, () => HasDocument && !IsBusy);
        VerifyDigitalSignaturesCommand = new RelayCommand(VerifyDigitalSignaturesOnDocument, () => HasDocument);
        CompareWithAnotherPdfCommand = new AsyncRelayCommand(CompareWithAnotherPdfAsync, () => HasDocument && !IsBusy);
        ValidatePdfAComplianceCommand = new RelayCommand(ValidatePdfAOnDocument, () => HasDocument);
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
        if (_viewer is null || IsBusy)
        {
            return false;
        }

        if (_publishedRevision is not null) return await RetryPublishedOpenAsync();

        if (!_viewer.CommitPendingText())
        {
            StatusText = _viewer.EditMessage ?? "Revise o texto antes de salvar.";
            return false;
        }
        var plans = _viewer.GetDirtyEditPlans();
        var overlayPages = _viewer.GetOverlayPages();
        var hasPageWork = _pages is not null && _pages.HasChanges;
        var hasOverlayOrOutlineWork = overlayPages.Count > 0 || _outlinesDirty;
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
        return await WriteAndReloadAsync(saveSourcePath, _viewer.FilePath, plans);
    }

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
        if (!await ConfirmPendingEditsAsync()) return;
        var origem = _viewer!.SourcePath;

        var destino = _fileDialog.SaveOfficeAs(format, _viewer.FilePath);
        if (string.IsNullOrEmpty(destino))
        {
            return;
        }

        IsBusy = true;
        StatusText = $"Exportando para {nome}...";

        try
        {
            // Fora da thread da interface: a analise e a gravacao levam segundos
            // num documento grande, e o pipeline nao toca em nada da tela.
            var resultado = await Task.Run(() => _officeExport.Export(origem, format, destino,
                mode ?? (format == OfficeExportFormat.Word ? PDFStudio.Layout.ExportMode.Editable : null)))
                .ConfigureAwait(true);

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
        if (_viewer is null || IsBusy)
        {
            return;
        }

        if (_publishedRevision is not null) { await RetryPublishedOpenAsync(); return; }

        if (!_viewer.CommitPendingText())
        {
            StatusText = _viewer.EditMessage ?? "Revise o texto antes de salvar.";
            return;
        }
        var plans = _viewer.GetDirtyEditPlans();
        var target = _fileDialog.SavePdfAs(_viewer.FilePath);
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
    private IOcrEngine CriarMotorOcr()
    {
        var disponibilidade = _ocrDisponibilidade
            ?? throw new InvalidOperationException("a disponibilidade do OCR ainda nao foi medida.");
        if (!disponibilidade.Disponivel || disponibilidade.Modelos is null)
        {
            throw new InvalidOperationException(disponibilidade.Motivo);
        }

        return new RapidOcrEngine(disponibilidade.Modelos, new OcrEngineOptions
        {
            IntraOpThreads = Math.Min(4, Environment.ProcessorCount),
            InterOpThreads = 1,
        });
    }

    /// <summary>
    /// T3..T6: roda o OCR da pagina atual e guarda a camada pesquisavel. As
    /// decisoes sao do servico (<see cref="PageOcrService"/>); a tela so mostra
    /// progresso, recusa e sucesso — e cancela quando o usuario pede.
    /// </summary>
    private async Task OcrPaginaAtualAsync()
    {
        if (_viewer is null || _ocrMotor is null || _ocrDocumento is null)
        {
            return;
        }

        var pagina = _viewer.CurrentPage - 1;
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
                progresso.Report($"OCR: modelos em {disponibilidade.Caminho}");
                var engine = motor.Value;
                if (motor.IsValueCreated)
                {
                    progresso.Report("OCR: motor pronto.");
                }
                else
                {
                    progresso.Report("OCR: carregando os modelos (.onnx), primeira vez...");
                    engine = motor.Value;
                    progresso.Report("OCR: motor pronto.");
                }

                progresso.Report("OCR: renderizando a pagina na resolucao da imagem...");
                var servico = new PageOcrService(engine, preprocessamento);
                var saida = servico.Executar(
                    pageModel,
                    classificacao,
                    (escala, ct) => documento.RenderPage(pagina, escala, ct),
                    cancelamento.Token);
                progresso.Report("OCR: concluido.");
                return saida;
            }, cancelamento.Token).ConfigureAwait(true);

            if (!resultado.Ok)
            {
                // T6: recusa com motivo na tela — o mesmo Motivo que os testes
                // assertam no motor. Nada foi gravado; o arquivo nao e tocado.
                StatusText = $"OCR: {resultado.Motivo}";
                return;
            }

            // T5: a camada vai para o armazem do viewer; e o PROXIMO Salvar que
            // a grava — na mesma janela de gravacao do texto e das paginas.
            _viewer.SetPendingScannedLayer(resultado.Camada!);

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
            _painelRegioes.Abrir(pagina);

            OnPropertyChanged(nameof(HasUnsavedEdits));
            SaveCommand.NotifyCanExecuteChanged();
            SaveAsCommand.NotifyCanExecuteChanged();
            StatusText = $"OCR: {resultado.Motivo} Selecione uma linha no painel para editar; Ctrl+S grava o resultado.";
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
            OcrPageCommand.NotifyCanExecuteChanged();
            OcrCancelCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// T7: recebe o perfil escolhido no painel da S18 (a janela chama ao
    /// fechar). <c>null</c> = rodar na imagem como esta.
    /// </summary>
    internal void DefinirPreprocessamento(PreprocessOptions? opcoes)
    {
        _ocrPreprocessamento = opcoes;
    }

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

    private async Task<bool> WriteAndReloadAsync(
        string sourcePath, string outputPath, IReadOnlyList<TextEditPlan> plans)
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
            var camadas = _viewer?.GetPendingScannedLayers() ?? [];

            // O Apply exige AO MENOS um plano de texto ou operacao de pagina
            // (lanca caso contrario) — um save so de camada OCR pula direto
            // para o ApplyScannedEdit so-de-camada.

            // S20c (tarefa 4): patches de imagem+camada, montados ANTES de fechar o viewer — o render
            // precisa do documento aberto (armadilha 8: mesmo fluxo de gravacao da S20b, sem segundo caminho).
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
                if (!ConfirmarTrocaDeImagemCompartilhada(patchesS20c))
                {
                    return false;
                }
                // Confirmou: remonta com allowShared — a pergunta aconteceu ANTES
                // de fechar o viewer e de qualquer gravação.
                patchesS20c = _armazemS20c.MontarPatches(
                    (indice, escala) => _ocrDocumento!.RenderPage(indice, escala, CancellationToken.None),
                    allowShared: true);
            }

            var porPaginaS20c = patchesS20c.ToDictionary(p => p.PageIndex);
            var listaS20c = camadas
                .Where(c => !porPaginaS20c.ContainsKey(c.PageIndex))
                .Select(c => new ScannedEditPatch(c.PageIndex, [], c.Lines))
                .Concat(patchesS20c).ToArray();
            var recoveryDirectory = Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "published");
            Directory.CreateDirectory(recoveryDirectory);
            recovery = Path.Combine(recoveryDirectory, $"{Guid.NewGuid():N}.pdf");
            var overlayPages = _viewer?.GetOverlayPages() ?? [];
            var bookmarksSnapshot = Bookmarks.ToList();
            var writeOutlines = _outlinesDirty;
            var expected = string.Equals(Path.GetFullPath(outputPath), Path.GetFullPath(_viewer!.FilePath), StringComparison.OrdinalIgnoreCase)
                ? (_lastKnownDiskSha256 ?? _viewer.SourceSha256) : null;
            await Task.Run(() => new DocumentSaveTransaction().Save(
                sourcePath, outputPath, plans, pages, listaS20c,
                staged =>
                {
                    using var check = _documentService.Open(staged);
                    File.Copy(staged, recovery);
                    recoveryProtection = new FileStream(recovery, FileMode.Open, FileAccess.Read, FileShare.Read);
                }, expected, _assinaturaConfirmada, overlayPages, bookmarksSnapshot, writeOutlines))
                .ConfigureAwait(true);

            _publishedRevision = new PublishedRevisionState(Path.GetFullPath(outputPath), recovery, recoveryProtection!);
            recovery = null;
            recoveryProtection = null;
            LastSaveOutcome = SaveOutcome.PublishedReopenPending;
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

            StatusText = $"Salvo: {Path.GetFileName(outputPath)} — {seal}";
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
            StatusText = "Pronto";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao salvar {Arquivo}", outputPath);
            _dialogs.Show(
                $"Falha ao salvar:\n\n{ex.Message}",
                "PDF Studio Local",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            StatusText = "Pronto";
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
    public IRelayCommand UndoCommand { get; }

    /// <summary>Ctrl+Y: refaz o ultimo comando desfeito (S10).</summary>
    public IRelayCommand RedoCommand { get; }

    /// <summary>Ctrl+S: grava as edicoes no proprio arquivo (S12b).</summary>
    public IAsyncRelayCommand SaveCommand { get; }

    /// <summary>Salva como: grava as edicoes em um novo arquivo (S12b).</summary>
    public IAsyncRelayCommand SaveAsCommand { get; }

    public IRelayCommand PrintCommand { get; }
    public IRelayCommand ToggleCommandPaletteCommand { get; }
    public IRelayCommand CloseCommandPaletteCommand { get; }
    public IRelayCommand<CommandPaletteItem?> ExecuteCommandPaletteItemCommand { get; }
    public IAsyncRelayCommand OpenNewTabCommand { get; }
    public IRelayCommand<DocumentTabItem?> SelectTabCommand { get; }
    public IAsyncRelayCommand<DocumentTabItem?> CloseTabCommand { get; }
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
    public IRelayCommand<string?> AddStampCommand { get; }
    public IRelayCommand AddRectangleAnnotationCommand { get; }
    public IRelayCommand<PdfAnnotationItem?> RemoveAnnotationCommand { get; }

    public IRelayCommand ApplyHeaderFooterCommand { get; }
    public IRelayCommand ApplyWatermarkCommand { get; }
    public IRelayCommand ApplyBatesNumberingCommand { get; }
    public IRelayCommand ApplyCropCurrentPageCommand { get; }
    public IRelayCommand ResetCropCurrentPageCommand { get; }

    public IRelayCommand PrepareFormCommand { get; }
    public IRelayCommand AddTextFormFieldCommand { get; }
    public IRelayCommand AddCheckBoxFormFieldCommand { get; }
    public IRelayCommand UpdateSelectedFormFieldCommand { get; }
    public IRelayCommand FlattenFormsCommand { get; }
    public IRelayCommand FillSignSignatureCommand { get; }
    public IRelayCommand FillSignCheckCommand { get; }
    public IRelayCommand FillSignCrossCommand { get; }

    public IRelayCommand RedactSensitiveDataCommand { get; }
    public IAsyncRelayCommand SignWithPfxCommand { get; }
    public IRelayCommand VerifyDigitalSignaturesCommand { get; }
    public IAsyncRelayCommand CompareWithAnotherPdfCommand { get; }
    public IRelayCommand ValidatePdfAComplianceCommand { get; }
    public IAsyncRelayCommand ConvertToPdfAComplianceCommand { get; }

    public IAsyncRelayCommand RunActionWizardCommand { get; }
    public IRelayCommand GenerateLocalSummaryCommand { get; }
    public IRelayCommand<DocumentCitation?> NavigateToCitationCommand { get; }

    public IRelayCommand ApplyCustomIconCommand { get; }
    public IRelayCommand ExportCustomIconCommand { get; }
    public IAsyncRelayCommand RunQuickInstallerCommand { get; }
    public IRelayCommand CloseRightInspectorCommand { get; }

    public ObservableCollection<DocumentTabItem> Tabs { get; } = [];
    public ObservableCollection<PdfBookmarkNode> Bookmarks { get; } = [];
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
        private set => SetProperty(ref _secondaryViewer, value);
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

    public bool IsLeftRailVisible => HasDocument && _isLeftRailExpanded && IsDocumentViewActive;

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
                FormFieldEditValue = value?.Value ?? string.Empty;
                FormFieldEditChecked = value?.IsChecked ?? false;
                UpdateSelectedFormFieldCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string FormFieldEditValue
    {
        get => _formFieldEditValue;
        set => SetProperty(ref _formFieldEditValue, value);
    }

    public bool FormFieldEditChecked
    {
        get => _formFieldEditChecked;
        set => SetProperty(ref _formFieldEditChecked, value);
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

    public string SignatureReason
    {
        get => _signatureReason;
        set => SetProperty(ref _signatureReason, value);
    }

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

    public string PdfAStatusText
    {
        get => _pdfAStatusText;
        private set => SetProperty(ref _pdfAStatusText, value);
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
        IsDocumentViewActive && (_viewer?.IsEditMode == true
            || _viewer?.IsInsertMode == true
            || IsDiagnosticsVisible
            || IsPainelRegioesVisivel
            || _isCommentsPaneOpen
            || _isFormsPaneOpen
            || _isSecurityPaneOpen
            || _isAutomationPaneOpen);

    public bool IsRightToolsPaneVisible => IsDocumentViewActive && !IsRightInspectorVisible;

    public string ZoomDisplayText => _viewer is null ? "100%" : $"{_viewer.ZoomPercent}%";

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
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
            if (SetProperty(ref _isDarkMode, value))
            {
                ApplyShellTheme(value);
            }
        }
    }

    public bool IsSmartPageInvert
    {
        get => _isSmartPageInvert;
        set
        {
            if (SetProperty(ref _isSmartPageInvert, value) && _viewer is not null)
            {
                _viewer.IsSmartDarkMode = value;
            }
        }
    }

    /// <summary>Verdadeiro quando ha edicao ainda nao gravada (S12b).</summary>
    public bool HasUnsavedEdits => _publishedRevision is null && (_viewer?.HasUnsavedEdits == true
        || _pages?.HasChanges == true || _outlinesDirty || _armazemS20c.TemDecisoes || _session?.IsDirtyRelativeToDisk == true);

    private async Task<bool> RetryPublishedOpenAsync()
    {
        var published = _publishedRevision;
        if (published is null) return true;
        if (!await OpenDocumentAsync(published.Destination, published.RecoveryPath, preserveSessionCheckpoint: true)) return false;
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
                ? $"Executa o OCR da pagina atual na resolucao da imagem e grava a camada pesquisavel ({_ocrDisponibilidade.Caminho})."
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

    private bool CanUndo() => CanInteract && (_session?.CanUndo == true || _stack is { UndoCount: > 0 });

    private bool CanRedo() => CanInteract && (_session?.CanRedo == true || _stack is { RedoCount: > 0 });

    private void Undo()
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

            ExecuteSessionStep(step);
            return;
        }
        _stack.Undo();
        OnPropertyChanged(nameof(NextUndoDescription));
        OnPropertyChanged(nameof(NextRedoDescription));
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
    }

    private void Redo()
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

            ExecuteSessionStep(step);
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

    public async Task<bool> ConfirmPendingEditsAsync()
    {
        if (IsBusy) return false;
        if (_publishedRevision is not null) return await RetryPublishedOpenAsync();
        if (!HasUnsavedEdits) return true;
        var answer = _dialogs.Show("Ha alteracoes nao salvas. Salvar antes de continuar?\n\nNao: continuar sem incluir essas alteracoes. Cancelar: permanecer neste documento.",
            "PDF Studio Local", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        return answer == MessageBoxResult.No || (answer == MessageBoxResult.Yes && await SaveAsync() && _publishedRevision is null);
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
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
        OcrPageCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        OpenNewTabCommand.NotifyCanExecuteChanged();
        SelectTabCommand.NotifyCanExecuteChanged();
        CloseTabCommand.NotifyCanExecuteChanged();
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
        AddStampCommand.NotifyCanExecuteChanged();
        AddRectangleAnnotationCommand.NotifyCanExecuteChanged();
        RemoveAnnotationCommand.NotifyCanExecuteChanged();
        ApplyHeaderFooterCommand.NotifyCanExecuteChanged();
        ApplyWatermarkCommand.NotifyCanExecuteChanged();
        ApplyBatesNumberingCommand.NotifyCanExecuteChanged();
        ApplyCropCurrentPageCommand.NotifyCanExecuteChanged();
        ResetCropCurrentPageCommand.NotifyCanExecuteChanged();
        PrepareFormCommand.NotifyCanExecuteChanged();
        AddTextFormFieldCommand.NotifyCanExecuteChanged();
        AddCheckBoxFormFieldCommand.NotifyCanExecuteChanged();
        UpdateSelectedFormFieldCommand.NotifyCanExecuteChanged();
        FlattenFormsCommand.NotifyCanExecuteChanged();
        FillSignSignatureCommand.NotifyCanExecuteChanged();
        FillSignCheckCommand.NotifyCanExecuteChanged();
        FillSignCrossCommand.NotifyCanExecuteChanged();
        RedactSensitiveDataCommand.NotifyCanExecuteChanged();
        SignWithPfxCommand.NotifyCanExecuteChanged();
        VerifyDigitalSignaturesCommand.NotifyCanExecuteChanged();
        CompareWithAnotherPdfCommand.NotifyCanExecuteChanged();
        ValidatePdfAComplianceCommand.NotifyCanExecuteChanged();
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

    public IEnumerable<int> ZoomPresets { get; } = new[] { 25, 50, 75, 100, 125, 150, 200, 300, 400, 600, 800 };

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
                    value.IsSmartDarkMode = _isSmartPageInvert;
                }

                if (value is null)
                {
                    // Sem documento nao ha diagnostico: fecha o painel.
                    IsDiagnosticsVisible = false;
                    IsCommentsPaneOpen = false;
                    IsFormsPaneOpen = false;
                    IsSecurityPaneOpen = false;
                    IsAutomationPaneOpen = false;
                    Bookmarks.Clear();
                    PageAnnotations.Clear();
                    FormFields.Clear();
                    SummaryCitations.Clear();
                    SelectedFormField = null;
                    RedactionSummaryText = string.Empty;
                    SignatureStatusText = string.Empty;
                    CompareSummaryText = string.Empty;
                    PdfAStatusText = string.Empty;
                    ActionWizardStatusText = string.Empty;
                    LocalSummaryText = string.Empty;
                    _outlinesDirty = false;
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
    public string? FaixaAssinatura => _assinatura?.Faixa;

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
                GoToPageCommand.NotifyCanExecuteChanged();
            }
        }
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

            _viewer.SetZoom(value.Value / 100.0);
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

    private async Task<bool> OpenDocumentAsync(string path, string? revisionPath = null, bool preserveSessionCheckpoint = false)
    {
        IsBusy = true;
        StatusText = $"Abrindo {Path.GetFileName(path)}...";
        PdfViewerViewModel? candidate = null;
        ThumbnailsViewModel? thumbnails = null;
        IPdfDocument? document = null;
        try
        {
            var (caminho, aviso) = revisionPath is null
                ? await OferecerCopiaEditavelAsync(path) : (path, (string?)null);
            path = caminho;
            document = await Task.Run(() => revisionPath is null
                ? _documentService.OpenSnapshot(path) : _documentService.OpenSnapshotFromRevision(path, revisionPath));
            var stack = new CommandStack();
            var pages = new PageSequence(document.PageCount);
            candidate = new PdfViewerViewModel(document, new PageRenderService(document))
                { Stack = stack, ImageDialogs = _imageDialogs };
            await candidate.OpenAsync();
            thumbnails = new ThumbnailsViewModel(candidate, document, DocumentFingerprint.Compute(document.SourcePath), pages);
            await thumbnails.LoadAsync();
            var availability = await Task.Run(() => OcrModelLocator.Localizar());

            var preSaveModel = (_viewer?.ObjectProvider as PdfDocumentObjectProvider)?.Document ?? _openReport?.Model;
            var preSavePages = _pages;
            var savedSourcePath = document.SourcePath;
            var savedDiskSha = document.SourceSha256;

            // Commit the new session only after all candidate resources are ready.
            await CloseViewerAsync();
            if (_disposed) return false;
            _armazemS20c.LimparTudo();
            if (_stack is not null) _stack.Changed -= OnSessionChanged;
            _stack = stack;
            _stack.Changed += OnSessionChanged;
            _pages = pages;
            _lastKnownDiskSha256 = savedDiskSha;
            if (preserveSessionCheckpoint && _session is not null)
            {
                _session.CommitSaveCheckpoint(savedSourcePath, path, preSaveModel, preSavePages, stack);
                _sessionRecovery?.MarkClean(_session.SessionId);
            }
            else
            {
                if (_session is not null)
                {
                    _sessionRecovery?.RemoveSession(_session.SessionId);
                    _session.Dispose();
                }
                _session = new PdfDocumentSession(savedSourcePath, path, stack);
            }
            _session.ActiveSegment.Pages = pages;
            _assinatura = null;
            _assinaturaConfirmada = false;
            _avisoCopiaEditavel = aviso;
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
            candidate.PropertyChanged += OnViewerPropertyChanged;
            candidate.ScannedPagePointClicked += OnViewerScannedPagePointClicked;
            candidate = null;
            thumbnails = null;
            document = null;
            OnPropertyChanged(nameof(OcrTooltip));
            ActiveShellView = "Documento";
            LoadDocumentBookmarks(_viewer!.SourcePath);
            LoadDocumentFormFields(_viewer!.SourcePath);
            RefreshPageAnnotationsList();
            StartSearchIndex(_viewer!.SourcePath, _viewer.PageCount, _viewer);
            StartClassification(_viewer.SourcePath);
            DetectarAssinatura(_viewer.SourcePath);
            StatusText = BuildStatus();
            SyncZoomPreset();
            NotifySessionCommands();
            return true;
        }
        catch (PdfPasswordException ex)
        {
            Log.Warning(ex, "PDF protegido por senha: {Arquivo}", path);
            return await AbrirProtegidoAsync(path);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao abrir {Arquivo}", path);
            _dialogs.Show($"Nao foi possivel abrir o PDF:\n\n{ex.Message}",
                "PDF Studio Local", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText = "Abertura falhou; documento anterior preservado";
            return false;
        }
        finally
        {
            thumbnails?.Dispose();
            if (candidate is not null) candidate.Dispose();
            else document?.Dispose();
            IsBusy = false;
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
                $"copia editavel: {Path.GetFileName(resultado.Caminho)} — o original nao foi alterado");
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

    /// <summary>
    /// Pede a senha, descriptografa para um arquivo temporário da sessão e abre
    /// o resultado.
    /// </summary>
    /// <param name="path">PDF protegido.</param>
    /// <remarks>
    /// <para>
    /// <b>Por que abrir uma cópia e não o original.</b> Descriptografar é
    /// produzir outro arquivo — o conflito resolvido na S15. O protegido fica
    /// intacto no disco; o que o editor abre é uma versão sem senha numa pasta
    /// temporária. Salvar grava no temporário, e "Salvar como" é o caminho para
    /// o usuário escolher onde quer a versão definitiva.
    /// </para>
    /// <para>
    /// <b>Três tentativas, não um loop.</b> Pedir senha para sempre tranca o
    /// usuário num diálogo modal; errar três vezes encerra com mensagem. O
    /// motivo da recusa volta para o diálogo, para a segunda tentativa não
    /// parecer que o programa "não aceitou sem motivo".
    /// </para>
    /// </remarks>
    private async Task<bool> AbrirProtegidoAsync(string path)
    {
        const int tentativas = 3;
        string? motivo = null;

        for (var tentativa = 1; tentativa <= tentativas; tentativa++)
        {
            var senha = _passwordPrompt.PedirSenha(path, motivo);
            if (senha is null)
            {
                StatusText = "Abertura cancelada";
                return false;
            }

            var temporario = CaminhoTemporarioDesprotegido(path);
            var resultado = await Task.Run(
                () => new PdfUnprotector().RemoverSenha(path, temporario, senha));

            // A senha sai de escopo aqui. Nada a zera-la: ela nao foi guardada
            // em lugar nenhum alem desta chamada.
            if (resultado.Sucesso)
            {
                var opened = await OpenDocumentAsync(temporario);
                if (opened) StatusText = "Aberto com senha (cópia temporária sem proteção)";
                return opened;
            }

            motivo = resultado.Mensagem;
        }

        _dialogs.Show(
            $"Não foi possível abrir '{Path.GetFileName(path)}'.\n\n" +
            "A senha não foi aceita. Nenhuma senha foi registrada e o arquivo " +
            "original não foi alterado.",
            "PDF Studio Local",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        StatusText = "Pronto";
        return false;
    }

    /// <summary>
    /// Detecta assinatura no arquivo aberto e atualiza a faixa.
    /// </summary>
    /// <param name="path">Caminho do PDF aberto.</param>
    private void DetectarAssinatura(string path)
    {
        try
        {
            _assinatura = new SignatureDetector().Detect(path);
        }
        catch (Exception ex)
        {
            // Nao detectar nao pode impedir de abrir: o arquivo ja esta na tela.
            // Fica registrado e a faixa simplesmente nao aparece.
            Log.Warning(ex, "Nao foi possivel verificar assinatura de {Arquivo}", path);
            _assinatura = null;
        }

        OnPropertyChanged(nameof(FaixaAssinatura));
        OnPropertyChanged(nameof(TemAssinatura));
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
            "\n\nDeseja continuar e invalidar a assinatura?",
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
    private bool ConfirmarTrocaDeImagemCompartilhada(IReadOnlyList<ScannedEditPatch> patchesS20c)
    {
        var quantas = patchesS20c.Where(p => p.SharedReferenceCount > 1).Max(p => p.SharedReferenceCount);
        var resposta = _dialogs.Show(
            $"Uma região editada cai numa imagem desenhada {quantas} vezes no documento (página duplicada): " +
            "gravar a região aqui mudaria também a outra página.\n\nAplicar em todas as páginas?",
            "Imagem compartilhada entre páginas",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (resposta != MessageBoxResult.Yes)
        {
            StatusText = "Gravação cancelada: imagem compartilhada entre páginas";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Onde vai a cópia sem senha: numa pasta do próprio aplicativo dentro do
    /// temporário do usuário.
    /// </summary>
    /// <param name="path">Caminho do protegido (só o nome importa).</param>
    /// <returns>Caminho do arquivo temporário.</returns>
    private static string CaminhoTemporarioDesprotegido(string path)
    {
        var pasta = Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "sem-senha");
        Directory.CreateDirectory(pasta);

        // Sufixo com o hash do caminho: dois arquivos de mesmo nome em pastas
        // diferentes nao podem cair no mesmo temporario.
        var hash = Path.GetFullPath(path).GetHashCode(StringComparison.Ordinal);
        var nome = Path.GetFileNameWithoutExtension(path);
        return Path.Combine(pasta, $"{nome}-{(uint)hash:X8}.pdf");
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
    private void StartClassification(string path)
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

        _ = ClassifyInBackgroundAsync(path, ownerTab, cancellation.Token);
    }

    private async Task ClassifyInBackgroundAsync(string path, DocumentTabItem? ownerTab, CancellationToken cancellationToken)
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
                        if (ownerTab.Session is not null)
                        {
                            ownerTab.Session.ActiveSegment.Model = parkedModel;
                            ownerTab.Session.ActiveSegment.Pages = ownerTab.Pages;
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
                LoadDocumentFormFields(_viewer.SourcePath);
                if (_session is not null)
                {
                    _session.ActiveSegment.Model = model;
                    _session.ActiveSegment.Pages = _pages;
                }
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
        if (e.PropertyName is nameof(PdfViewerViewModel.CurrentPage)
            or nameof(PdfViewerViewModel.Zoom)
            or nameof(PdfViewerViewModel.PageCount))
        {
            StatusText = BuildStatus();
            SyncZoomPreset();
            OnPropertyChanged(nameof(ZoomDisplayText));

            if (e.PropertyName == nameof(PdfViewerViewModel.CurrentPage) && _viewer is not null)
            {
                // O campo de pagina acompanha o documento quando ele rola.
                _targetPage = _viewer.CurrentPage;
                OnPropertyChanged(nameof(TargetPage));

                // A barra de status e o painel F8 seguem a pagina que esta na tela.
                UpdateCurrentPageClassification();

                // S20c: as regiões são da página que o OCR leu — o painel
                // fecha (armadilha 6: pendência de uma página não pode ser
                // editada como se fosse da outra).
                _painelRegioes.Fechar();
                RefreshPageAnnotationsList();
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
            var search = SearchFactoryForTest?.Invoke(path, pageCount) ?? CreateSearchService(path, pageCount);
            _search = search;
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

    private static DocumentSearchService CreateSearchService(string path, int pageCount)
    {
        var extractor = new PdfPigTextExtractor(path);
        SearchIndex? index = null;
        try
        {
            index = SearchIndex.OpenOrCreate(DocumentFingerprint.Compute(path));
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

            await _indexTask.ConfigureAwait(true);
            if (!ReferenceEquals(_search, search) || _disposed) return;
            if (!search.IsReady) await search.BuildIndexAsync().ConfigureAwait(true);
            if (!ReferenceEquals(_search, search) || _disposed) return;
            var hits = await Task.Run(() => search.Search(SearchText));
            if (!ReferenceEquals(_search, search) || _disposed) return;
            viewer.SetSearchResults(hits);

            OnPropertyChanged(nameof(MatchCount));
            OnPropertyChanged(nameof(CurrentMatchNumber));
            OnPropertyChanged(nameof(MatchSummary));

            NextMatchCommand.NotifyCanExecuteChanged();
            PreviousMatchCommand.NotifyCanExecuteChanged();

            StatusText = BuildStatus();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha na busca por '{Termo}'.", SearchText);
            if (ReferenceEquals(_search, search) && !_disposed) StatusText = "Falha na busca";
        }
        finally
        {
            if (ReferenceEquals(_search, search) && !_disposed) IsBusy = false;
        }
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

        var percent = _viewer.ZoomPercent;
        var match = ZoomPresets.FirstOrDefault(preset => Math.Abs(preset - percent) <= 1);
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

        // S26b: o aviso da copia editavel e do documento aberto, nao de um
        // evento. Ele precisa sobreviver ao proximo BuildStatus — que roda no
        // zoom, na rolagem e no fim da classificacao —, senao a informacao de
        // que o Salvar vai recusar apareceria por dois segundos e sumiria.
        return string.IsNullOrEmpty(_avisoCopiaEditavel)
            ? status
            : $"{status}  ·  {_avisoCopiaEditavel}";
    }

    private async Task CloseViewerAsync()
    {
        CancelLivePreview();
        var search = _search;
        var indexTask = _indexTask;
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
        await indexTask; // Includes the observed UI continuation, without blocking it.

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
        _viewer.Dispose();
        _viewer = null;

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

    private void ExecuteSessionStep(SessionStepResult result)
    {
        if (!result.Executed)
        {
            NotifySessionCommands();
            return;
        }

        if (result.SwitchedSegment && _viewer is not null)
        {
            _suppressSessionChange = true;
            try
            {
                if (_stack is not null)
                {
                    _stack.Changed -= OnSessionChanged;
                }

                _stack = result.ActiveSegment.Stack;
                _stack.Changed += OnSessionChanged;

                if (result.ActiveSegment.Pages is { } segPages && segPages.VisibleCount == _viewer.PageCount)
                {
                    _pages = segPages;
                    _thumbnails?.RefreshPageSequence();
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

            ScheduleLivePreview(immediate: true);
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
        if (_disposed || !File.Exists(entry.SnapshotPdfPath))
        {
            return false;
        }

        var opened = await OpenDocumentAsync(entry.SnapshotPdfPath, revisionPath: null, preserveSessionCheckpoint: false);
        if (opened)
        {
            _sessionRecovery?.RemoveSession(entry.SessionId);
            StatusText = $"Rascunho recuperado de '{Path.GetFileName(entry.OriginalPath)}' — use 'Salvar como' para gravar no destino desejado.";
        }

        return opened;
    }

    private void ScheduleLivePreview(bool immediate = false)
    {
        if (_disposed || _viewer is null || _session is null || _publishedRevision is not null)
        {
            return;
        }

        if (immediate)
        {
            _livePreviewTimer?.Stop();
            _ = RefreshLivePreviewAsync();
            return;
        }

        if (_livePreviewTimer is null)
        {
            _livePreviewTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(120),
                System.Windows.Threading.DispatcherPriority.Background,
                (_, _) =>
                {
                    _livePreviewTimer?.Stop();
                    _ = RefreshLivePreviewAsync();
                },
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
        }

        _livePreviewTimer.Stop();
        _livePreviewTimer.Start();
    }

    private void CancelLivePreview()
    {
        _livePreviewTimer?.Stop();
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

    private async Task RefreshLivePreviewAsync()
    {
        if (_disposed || IsBusy || _viewer is null || _session is null || _publishedRevision is not null)
        {
            return;
        }

        var viewer = _viewer;
        var session = _session;
        var filePath = viewer.FilePath;
        var plans = viewer.GetDirtyEditPlans();
        var overlayPages = viewer.GetOverlayPages();
        var pages = _pages;
        var dirtyPages = ResolveDirtyPageIndices(plans, overlayPages, pages);

        CancelLivePreview();
        var cts = new CancellationTokenSource();
        _livePreviewCts = cts;

        try
        {
            var shouldPersistAutosave = plans.Count > 0 || overlayPages.Count > 0 || pages is { HasChanges: true } || session.IsDirtyRelativeToDisk;
            var previewDoc = await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                var revisionPath = session.MaterializeWorkingRevision(plans, allowSignatureLoss: true, overlayPages, pages);
                cts.Token.ThrowIfCancellationRequested();
                if (shouldPersistAutosave)
                {
                    _sessionRecovery?.UpsertAutosave(
                        session.SessionId,
                        filePath,
                        session.ActiveBaselinePath,
                        revisionPath);
                }
                else
                {
                    _sessionRecovery?.MarkClean(session.SessionId);
                }

                return _documentService.OpenSnapshotFromRevision(filePath, revisionPath);
            }, cts.Token).ConfigureAwait(true);

            if (cts.IsCancellationRequested || _disposed || !ReferenceEquals(_viewer, viewer) || !ReferenceEquals(_session, session))
            {
                previewDoc.Dispose();
                return;
            }

            viewer.SwapRenderDocument(previewDoc, dirtyPages);
        }
        catch (OperationCanceledException)
        {
            // Prévia cancelada por nova edição ou salvamento — comportamento esperado.
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Prévia ao vivo ignorada para {Arquivo}.", filePath);
        }
    }

    // ----------------------------------------- Fase 2: Impressão, Paleta, Abas, Split View & Dark Mode ----

    private void PrintCurrentDocument()
    {
        if (_viewer is null || _ocrDocumento is null || IsBusy)
        {
            return;
        }

        try
        {
            var title = Path.GetFileName(_viewer.FilePath);
            var printed = _printService.Print(
                _ocrDocumento,
                new PrintRequest(title, PrintPageScope.All, _viewer.CurrentPage));
            if (printed)
            {
                StatusText = $"Impressão enviada: {title}";
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao imprimir {Arquivo}.", _viewer.FilePath);
            _dialogs.Show($"Não foi possível imprimir o documento:\n\n{ex.Message}",
                "PDF Studio Local", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private IReadOnlyList<CommandPaletteItem> BuildCommandPaletteItems() =>
    [
        new("open", "Abrir PDF...", "Arquivo", "Ctrl+O", OpenCommand),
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
        new("protect-pdf", "Proteger com senha...", "Ferramentas", string.Empty, ProtectPdfCommand),
        new("unprotect-pdf", "Remover senha...", "Ferramentas", string.Empty, UnprotectPdfCommand),
        new("batch", "Processar em lote...", "Ferramentas", string.Empty, BatchCommand),
        new("export-word-edit", "Exportar para Word (.docx) — Editável", "Exportar", string.Empty, ExportWordCommand),
        new("export-word-fidelity", "Exportar para Word (.docx) — Alta fidelidade", "Exportar", string.Empty, ExportWordFidelityCommand),
        new("export-excel", "Exportar tabelas para Excel (.xlsx)", "Exportar", string.Empty, ExportExcelCommand),
        new("export-ppt-fidelity", "Exportar para PowerPoint (.pptx) — Alta fidelidade", "Exportar", string.Empty, ExportPowerPointCommand),
        new("export-ppt-edit", "Exportar para PowerPoint (.pptx) — Editável", "Exportar", string.Empty, ExportPowerPointEditableCommand),
        new("view-home", "Acrobat Início", "Navegação", string.Empty, ShowHomeViewCommand),
        new("view-tools", "Central de Ferramentas", "Navegação", string.Empty, ShowToolsCenterCommand),
        new("ann-highlight", "Destacar seleção / trecho", "Anotações", string.Empty, AddHighlightCommand),
        new("ann-underline", "Sublinhar seleção / trecho", "Anotações", string.Empty, AddUnderlineCommand),
        new("ann-strikeout", "Tachar seleção / trecho", "Anotações", string.Empty, AddStrikeOutCommand),
        new("ann-note", "Inserir Nota Adesiva", "Anotações", string.Empty, AddStickyNoteCommand),
        new("ann-stamp", "Carimbar página (Aprovado / Confidencial)", "Anotações", string.Empty, AddStampCommand),
        new("ann-rect", "Desenhar caixa de anotação", "Anotações", string.Empty, AddRectangleAnnotationCommand),
        new("bookmark-add", "Adicionar Marcador na página atual", "Marcadores", string.Empty, AddBookmarkCommand),
        new("stamp-headerfooter", "Aplicar Cabeçalho e Rodapé...", "Páginas", string.Empty, ApplyHeaderFooterCommand),
        new("stamp-watermark", "Aplicar Marca d'Água...", "Páginas", string.Empty, ApplyWatermarkCommand),
        new("stamp-bates", "Aplicar Numeração Bates...", "Páginas", string.Empty, ApplyBatesNumberingCommand),
        new("page-crop", "Recortar página (CropBox)", "Páginas", string.Empty, ApplyCropCurrentPageCommand),
        new("form-prepare", "Preparar Formulário (detectar campos)", "Formulários", string.Empty, PrepareFormCommand),
        new("form-add-text", "Adicionar campo de texto interativo", "Formulários", string.Empty, AddTextFormFieldCommand),
        new("form-add-check", "Adicionar caixa de seleção (CheckBox)", "Formulários", string.Empty, AddCheckBoxFormFieldCommand),
        new("form-flatten", "Achatar formulário (Flatten)", "Formulários", string.Empty, FlattenFormsCommand),
        new("fillsign-sig", "Preencher e Assinar: Inserir Rubrica", "Formulários", string.Empty, FillSignSignatureCommand),
        new("fillsign-check", "Preencher e Assinar: Marca ✓", "Formulários", string.Empty, FillSignCheckCommand),
        new("sec-redact", "Redação Real: Redigir dados sensíveis (CPF/CNPJ/E-mail)", "Segurança", string.Empty, RedactSensitiveDataCommand),
        new("sec-sign-pfx", "Assinar Digitalmente com Certificado A1 (.pfx)", "Segurança", string.Empty, SignWithPfxCommand),
        new("sec-verify-sig", "Verificar Assinaturas Digitais (PAdES)", "Segurança", string.Empty, VerifyDigitalSignaturesCommand),
        new("sec-compare", "Comparar Documento com outro PDF...", "Ferramentas", string.Empty, CompareWithAnotherPdfCommand),
        new("sec-pdfa-check", "Validar conformidade PDF/A-2b", "Conformidade", string.Empty, ValidatePdfAComplianceCommand),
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
    public async Task<bool> OpenInNewTabAsync(string path)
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

        var opened = await OpenDocumentAsync(path);
        if (!opened && previousTab is not null && Tabs.Contains(previousTab) && _activeTab is null)
        {
            ActivateTab(previousTab);
        }

        return opened;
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

    private async Task CloseTabAsync(DocumentTabItem? target)
    {
        if (target is null || _disposed || IsBusy || !Tabs.Contains(target))
        {
            return;
        }

        var idx = Tabs.IndexOf(target);
        if (ReferenceEquals(target, _activeTab))
        {
            if (!await ConfirmPendingEditsAsync())
            {
                return;
            }

            if (_isSplitViewActive)
            {
                await CloseSecondarySplitViewerAsync();
            }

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

        if (target.IsDirty)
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
        await DisposeParkedTabAsync(target);
    }

    private void ParkActiveTab(DocumentTabItem tab)
    {
        CancelLivePreview();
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
        tab.Bookmarks = Bookmarks.ToList();
        tab.OutlinesDirty = _outlinesDirty;
        tab.SyncMetadata(_viewer?.FilePath, HasUnsavedEdits);

        if (_stack is not null)
        {
            _stack.Changed -= OnSessionChanged;
        }
        if (_viewer is not null)
        {
            _viewer.PropertyChanged -= OnViewerPropertyChanged;
        _viewer.ScannedPagePointClicked -= OnViewerScannedPagePointClicked;
        }
        _painelRegioes.Fechar();
        Bookmarks.Clear();
        PageAnnotations.Clear();
        _outlinesDirty = false;

        _viewer = null;
        _thumbnails = null;
        _ocrDocumento = null;
        _session = null;
        _stack = null;
        _pages = null;
        _openReport = null;
        _assinatura = null;
        _assinaturaConfirmada = false;
        _avisoCopiaEditavel = null;
        _lastKnownDiskSha256 = null;
        _search = null;
        _indexCancellation = null;
        _indexTask = Task.CompletedTask;
        _classificationCancellation = null;
        _triagemCancellation = null;
        _triagemAtual = null;
        _ocrCancellation = null;
        _publishedRevision = null;
        SetProperty(ref _activeTab, null, nameof(ActiveTab));
    }

    private void ActivateTab(DocumentTabItem tab)
    {
        _armazemS20c.LimparTudo();
        _viewer = tab.Viewer;
        _thumbnails = tab.Thumbnails;
        _ocrDocumento = tab.OcrDocument;
        _session = tab.Session;
        _stack = tab.Stack;
        _pages = tab.Pages;
        _openReport = tab.OpenReport;
        _assinatura = tab.Assinatura;
        _assinaturaConfirmada = tab.AssinaturaConfirmada;
        _avisoCopiaEditavel = tab.AvisoCopiaEditavel;
        _lastKnownDiskSha256 = tab.LastKnownDiskSha256;
        _search = tab.Search;
        _indexCancellation = tab.IndexCancellation;
        _indexTask = tab.IndexTask;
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
        Bookmarks.Clear();
        foreach (var bm in tab.Bookmarks)
        {
            Bookmarks.Add(bm);
        }
        _outlinesDirty = tab.OutlinesDirty;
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
            _viewer.IsSmartDarkMode = _isSmartPageInvert;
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
        OnPropertyChanged(nameof(IsDiagnosticsVisible));
        OnPropertyChanged(nameof(IsClassifying));
        OnPropertyChanged(nameof(IsIndexing));
        OnPropertyChanged(nameof(IndexProgress));
        OnPropertyChanged(nameof(MatchCount));
        OnPropertyChanged(nameof(CurrentMatchNumber));
        OnPropertyChanged(nameof(MatchSummary));
        OnPropertyChanged(nameof(HasSelection));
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
        await tab.IndexTask;
        tab.Thumbnails?.Dispose();
        tab.Thumbnails = null;
        tab.Viewer?.Dispose();
        tab.Viewer = null;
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
            IsSplitViewActive = true;
            return;
        }

        IPdfDocument? doc = null;
        PdfViewerViewModel? secondary = null;
        try
        {
            var source = _viewer.SourcePath;
            doc = await Task.Run(() => _documentService.OpenSnapshot(source)).ConfigureAwait(true);
            secondary = new PdfViewerViewModel(doc, new PageRenderService(doc));
            doc = null; // Propriedade do RenderTarget do secondary a partir daqui.
            await secondary.OpenAsync().ConfigureAwait(true);
            if (_disposed)
            {
                secondary.Dispose();
                return;
            }

            secondary.IsSmartDarkMode = _isSmartPageInvert;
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
        if (owned)
        {
            viewer?.Dispose();
        }

        return Task.CompletedTask;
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

    private void LoadDocumentBookmarks(string sourcePath)
    {
        Bookmarks.Clear();
        _outlinesDirty = false;
        try
        {
            foreach (var node in PdfOutlineEngine.ReadBookmarks(sourcePath))
            {
                Bookmarks.Add(node);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Falha não crítica ao ler marcadores de {Arquivo}.", sourcePath);
        }
    }

    private void AddCurrentPageBookmark()
    {
        if (_viewer is null)
        {
            return;
        }

        var pageIndex = Math.Max(0, _viewer.CurrentPage - 1);
        var title = string.IsNullOrWhiteSpace(_newBookmarkTitle)
            ? $"Página {_viewer.CurrentPage}"
            : _newBookmarkTitle.Trim();

        Bookmarks.Add(new PdfBookmarkNode
        {
            Title = title,
            PageIndex = pageIndex,
            Level = 1,
        });
        NewBookmarkTitle = string.Empty;
        _outlinesDirty = true;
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

        if (Bookmarks.Remove(bookmark))
        {
            _outlinesDirty = true;
            StatusText = $"Marcador removido: '{bookmark.Title}'";
            NotifySessionCommands();
        }
    }

    private void NavigateToBookmark(PdfBookmarkNode? bookmark)
    {
        if (bookmark is null || _viewer is null)
        {
            return;
        }

        ActiveShellView = "Documento";
        _viewer.GoToPage(bookmark.OneBasedPage);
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

            foreach (var ann in page.Annotations)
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

    private void AddHighlightAnnotation()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var item = PdfAnnotationEngine.CreateHighlight(page.PageIndex, bounds);
        if (_viewer.AddAnnotationItem(item, "Destacar texto"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Destaque adicionado na pág. {page.PageIndex + 1}";
        }
    }

    private void AddUnderlineAnnotation()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var item = PdfAnnotationEngine.CreateUnderline(page.PageIndex, bounds);
        if (_viewer.AddAnnotationItem(item, "Sublinhar"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Sublinhado adicionado na pág. {page.PageIndex + 1}";
        }
    }

    private void AddStrikeOutAnnotation()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var item = PdfAnnotationEngine.CreateStrikeOut(page.PageIndex, bounds);
        if (_viewer.AddAnnotationItem(item, "Tachar texto"))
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
        if (_viewer.AddAnnotationItem(item, "Nota adesiva"))
        {
            RefreshPageAnnotationsList();
            StatusText = $"Nota adesiva adicionada na pág. {page.PageIndex + 1}";
        }
    }

    private void AddStampAnnotation(string? labelParameter)
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var label = !string.IsNullOrWhiteSpace(labelParameter) ? labelParameter : _stampText;
        var stampBounds = new ModelBounds(
            Math.Max(36, page.WidthPt - 190),
            Math.Max(36, page.HeightPt - 90),
            150,
            40);
        var item = PdfAnnotationEngine.CreateStamp(page.PageIndex, stampBounds, label);
        if (_viewer.AddAnnotationItem(item, $"Carimbo '{item.Text}'"))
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
        if (_viewer.AddAnnotationItem(item, "Retângulo de anotação"))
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

    private void ApplyHeaderFooter()
    {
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

    private void ApplyCropCurrentPage()
    {
        if (_viewer is null || _pages is null || _stack is null) return;
        var pageIndex = Math.Max(0, _viewer.CurrentPage - 1);
        if (pageIndex >= _pages.VisibleCount) return;

        var page = _viewer.GetPageModel(pageIndex);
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
        var pageIndex = Math.Max(0, _viewer.CurrentPage - 1);
        if (pageIndex >= _pages.VisibleCount) return;

        var entryId = _pages.Visible[pageIndex].Id;
        _stack.Push(new CropPageCommand(_pages, [entryId], null));
        StatusText = $"Recorte da página {_viewer.CurrentPage} restaurado";
    }

    // ----------------------------------------- Fase 5: Formulários AcroForm, Prepare Form, Fill & Sign e Flatten ----

    private void LoadDocumentFormFields(string sourcePath)
    {
        FormFields.Clear();
        SelectedFormField = null;
        if (_viewer is null)
        {
            return;
        }

        try
        {
            var fields = AcroFormEngine.ReadFields(sourcePath);
            if (_viewer.ObjectProvider is null)
            {
                foreach (var f in fields)
                {
                    FormFields.Add(f);
                }
                SelectedFormField = FormFields.FirstOrDefault();
                FlattenFormsCommand.NotifyCanExecuteChanged();
                return;
            }

            foreach (var f in fields)
            {
                var page = _viewer.GetPageModel(f.PageIndex);
                if (page is not null && !page.FormFields.Any(existing => existing.WidgetObjectNumber == f.WidgetObjectNumber && existing.WidgetObjectNumber > 0))
                {
                    page.FormFields.Add(f);
                }
            }
            RefreshFormFieldsList();
            FlattenFormsCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Falha não crítica ao ler campos de formulário de {Arquivo}.", sourcePath);
        }
    }

    private void RefreshFormFieldsList()
    {
        var previousId = SelectedFormField?.Id;
        FormFields.Clear();
        if (_viewer is null)
        {
            SelectedFormField = null;
            return;
        }

        foreach (var page in CollectAllPageModels())
        {
            foreach (var f in page.FormFields)
            {
                FormFields.Add(f);
            }
        }

        SelectedFormField = previousId is not null
            ? FormFields.FirstOrDefault(f => f.Id == previousId)
            : FormFields.FirstOrDefault();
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

    private void AddTextFormField()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;

        var name = string.IsNullOrWhiteSpace(_newFormFieldName) ? $"campo_{FormFields.Count + 1}" : _newFormFieldName.Trim();
        var field = new PdfFormField
        {
            PageIndex = page.PageIndex,
            Name = name,
            Kind = PdfFormFieldKind.TextField,
            Bounds = new ModelBounds(bounds.Left, bounds.Bottom, Math.Max(150, bounds.Width), 22),
            Value = string.Empty,
        };

        if (_viewer.AddFormField(field))
        {
            RefreshFormFieldsList();
            SelectedFormField = field;
            IsFormsPaneOpen = true;
            ActiveInspectorTabIndex = 5;
            StatusText = $"Campo de texto '{field.Name}' criado na pág. {page.PageIndex + 1}";
        }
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
            Bounds = new ModelBounds(bounds.Left, bounds.Bottom, 16, 16),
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
        var val = SelectedFormField.Kind == PdfFormFieldKind.CheckBox
            ? (_formFieldEditChecked ? "Yes" : "Off")
            : _formFieldEditValue;
        if (_viewer.UpdateFormField(SelectedFormField, val, _formFieldEditChecked))
        {
            RefreshFormFieldsList();
            StatusText = $"Campo '{SelectedFormField?.Name}' preenchido";
        }
    }

    private void FlattenAllForms()
    {
        if (_viewer is null) return;
        var activeFields = FormFields.Where(f => !f.IsFlattened).ToList();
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

    private void AddFillSignSignature()
    {
        var (page, bounds) = ResolveTargetAnnotationRegion();
        if (page is null || _viewer is null) return;
        var sig = FillAndSignEngine.CreateSignatureMark(page.PageIndex, bounds.Left, bounds.Bottom, _signerNameText);
        if (_viewer.AddAnnotationItem(sig, $"Assinar ({sig.Text})"))
        {
            RefreshPageAnnotationsList();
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
        if (pages.Count == 0) return;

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
            RedactionSummaryText = $"{matches.Count} ocorrência(s) redigida(s). Salve (Ctrl+S) para tornar permanente.";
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

        if (!await ConfirmPendingEditsAsync()) return;

        var targetPath = _viewer.FilePath;
        var sourcePath = _viewer.SourcePath;
        var staged = Path.Combine(Path.GetTempPath(), $"pdfstudio-sign-{Guid.NewGuid():N}.pdf");

        IsBusy = true;
        StatusText = "Assinando documento digitalmente (PAdES / PKCS#7)...";
        try
        {
            using var cert = PdfDigitalSigner.LoadPfx(_pfxCertificatePath, _pfxPassword);
            var pageIdx = Math.Max(0, _viewer.CurrentPage - 1);
            await Task.Run(() => PdfDigitalSigner.SignPdf(
                sourcePath,
                staged,
                cert,
                reason: string.IsNullOrWhiteSpace(_signatureReason) ? "Aprovado digitalmente" : _signatureReason,
                pageIndex: pageIdx)).ConfigureAwait(true);

            await CloseViewerAsync().ConfigureAwait(true);
            File.Move(staged, targetPath, overwrite: true);
            await OpenDocumentAsync(targetPath).ConfigureAwait(true);
            VerifyDigitalSignaturesOnDocument();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao assinar PDF digitalmente.");
            SignatureStatusText = $"Falha ao assinar: {ex.Message}";
            StatusText = SignatureStatusText;
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { }
            IsBusy = false;
        }
    }

    private void VerifyDigitalSignaturesOnDocument()
    {
        if (_viewer is null) return;
        try
        {
            var path = _viewer.SourcePath;
            var results = PdfDigitalSigner.VerifyPdfSignatures(path);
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
            StatusText = SignatureStatusText;
        }
        catch (Exception ex)
        {
            SignatureStatusText = $"Erro ao verificar assinatura: {ex.Message}";
            StatusText = SignatureStatusText;
        }
    }

    private async Task CompareWithAnotherPdfAsync()
    {
        if (_viewer is null || IsBusy) return;
        var secondPath = _fileDialog.OpenPdf();
        if (string.IsNullOrWhiteSpace(secondPath) || !File.Exists(secondPath))
        {
            return;
        }

        await CompareAgainstPathAsync(secondPath);
    }

    /// <summary>Compara o documento atual contra um segundo PDF informado.</summary>
    public Task CompareAgainstPathAsync(string secondPdfPath)
    {
        if (_viewer is null || string.IsNullOrWhiteSpace(secondPdfPath))
        {
            return Task.CompletedTask;
        }

        var report = DocumentCompareEngine.CompareRawFiles(_viewer.SourcePath, secondPdfPath);
        CompareSummaryText = report.Summary;
        StatusText = report.Summary;
        return Task.CompletedTask;
    }

    private void ValidatePdfAOnDocument()
    {
        if (_viewer is null) return;
        var report = PdfAEngine.Validate(_viewer.SourcePath);
        PdfAStatusText = report.IsCompliant
            ? $"{report.Profile}: Conformidade estrutural VÁLIDA."
            : $"{report.Profile}: {report.Issues.Count} pendência(s) — {report.Issues[0].Message}";
        StatusText = PdfAStatusText;
    }

    private async Task ConvertToPdfA2bAsync()
    {
        if (_viewer is null || IsBusy) return;
        if (!await ConfirmPendingEditsAsync()) return;

        var targetPath = _viewer.FilePath;
        var sourcePath = _viewer.SourcePath;
        var staged = Path.Combine(Path.GetTempPath(), $"pdfstudio-pdfa-{Guid.NewGuid():N}.pdf");

        IsBusy = true;
        StatusText = "Aplicando metadados XMP e OutputIntent PDF/A-2b...";
        try
        {
            await Task.Run(() => PdfAEngine.ApplyPdfA2bComplianceMetadata(
                sourcePath,
                staged,
                Path.GetFileNameWithoutExtension(targetPath))).ConfigureAwait(true);

            await CloseViewerAsync().ConfigureAwait(true);
            File.Move(staged, targetPath, overwrite: true);
            await OpenDocumentAsync(targetPath).ConfigureAwait(true);
            ValidatePdfAOnDocument();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao converter metadados para PDF/A-2b.");
            PdfAStatusText = $"Falha PDF/A: {ex.Message}";
            StatusText = PdfAStatusText;
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { }
            IsBusy = false;
        }
    }

    // ----------------------------------------- Fase 7: Action Wizard & Assistente Local Offline ----

    private async Task RunSelectedActionWizardAsync()
    {
        if (_viewer is null || IsBusy) return;
        var targetPath = _viewer.FilePath;
        var sourcePath = _viewer.SourcePath;
        var pages = CollectAllPageModels();
        var preset = _selectedActionWizardPreset;
        var staged = Path.Combine(Path.GetTempPath(), $"pdfstudio-aw-ui-{Guid.NewGuid():N}.pdf");

        IsBusy = true;
        StatusText = $"Executando Action Wizard '{preset.Name}'...";
        try
        {
            var report = await Task.Run(() =>
                ActionWizardEngine.Execute(sourcePath, staged, pages, preset)).ConfigureAwait(true);

            await CloseViewerAsync().ConfigureAwait(true);
            File.Move(staged, targetPath, overwrite: true);
            await OpenDocumentAsync(targetPath).ConfigureAwait(true);

            ActionWizardStatusText = report.Summary;
            StatusText = report.Summary;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Falha ao executar Action Wizard.");
            ActionWizardStatusText = $"Falha no Action Wizard: {ex.Message}";
            StatusText = ActionWizardStatusText;
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); } catch { }
            IsBusy = false;
        }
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
