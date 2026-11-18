using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Analysis;
using PDFStudio.App.Services;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Editing;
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
    private sealed record PublishedRevision(string Destination, string RecoveryPath, FileStream Protection);
    private PublishedRevision? _publishedRevision;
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
        IPageTriageService? triagem = null, IUserDialogs? dialogs = null)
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
        _copiaEditavel = copiaEditavel;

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
        var hasPageWork = _pages is not null && _pages.HasChanges;
        var temCamadasOcr = _viewer.HasPendingScannedLayers;
        if (plans.Count == 0 && !hasPageWork && !temCamadasOcr && !_armazemS20c.TemDecisoes)
        {
            StatusText = "Nenhuma edicao aplicavel para salvar";
            return false;
        }

        // S25: assinatura primeiro — o aviso precisa aparecer ANTES de gravar.
        if (!ConfirmarPerdaDeAssinatura())
        {
            return false;
        }

        return await WriteAndReloadAsync(_viewer.SourcePath, _viewer.FilePath, plans);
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

        await WriteAndReloadAsync(_viewer.SourcePath, target, plans);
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
            var expected = string.Equals(Path.GetFullPath(outputPath), Path.GetFullPath(_viewer!.FilePath), StringComparison.OrdinalIgnoreCase)
                ? _viewer.SourceSha256 : null;
            await Task.Run(() => new DocumentSaveTransaction().Save(
                sourcePath, outputPath, plans, pages, listaS20c,
                staged =>
                {
                    using var check = _documentService.Open(staged);
                    File.Copy(staged, recovery);
                    recoveryProtection = new FileStream(recovery, FileMode.Open, FileAccess.Read, FileShare.Read);
                }, expected, _assinaturaConfirmada))
                .ConfigureAwait(true);

            _publishedRevision = new PublishedRevision(Path.GetFullPath(outputPath), recovery, recoveryProtection!);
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

    /// <summary>Verdadeiro quando ha edicao ainda nao gravada (S12b).</summary>
    public bool HasUnsavedEdits => _publishedRevision is null && (_viewer?.HasUnsavedEdits == true
        || _pages?.HasChanges == true || _armazemS20c.TemDecisoes);

    private async Task<bool> RetryPublishedOpenAsync()
    {
        var published = _publishedRevision;
        if (published is null) return true;
        if (!await OpenDocumentAsync(published.Destination, published.RecoveryPath)) return false;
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
    public string? NextUndoDescription => _stack?.NextUndoDescription;

    /// <summary>Descricao do proximo redo.</summary>
    public string? NextRedoDescription => _stack?.NextRedoDescription;

    private bool CanUndo() => CanInteract && _stack is { UndoCount: > 0 };

    private bool CanRedo() => CanInteract && _stack is { RedoCount: > 0 };

    private void Undo()
    {
        if (_stack is null)
        {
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
        _thumbnails?.RefreshPageSequence();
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

    public IEnumerable<int> ZoomPresets { get; } = new[] { 50, 75, 100, 125, 150, 200 };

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
                ToggleDiagnosticsCommand.NotifyCanExecuteChanged();

                if (value is null)
                {
                    // Sem documento nao ha diagnostico: fecha o painel.
                    IsDiagnosticsVisible = false;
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
        private set => SetProperty(ref _isDiagnosticsVisible, value);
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

    private async Task<bool> OpenDocumentAsync(string path, string? revisionPath = null)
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

            // Commit the new session only after all candidate resources are ready.
            await CloseViewerAsync();
            if (_disposed) return false;
            _armazemS20c.LimparTudo();
            if (_stack is not null) _stack.Changed -= OnSessionChanged;
            _stack = stack;
            _stack.Changed += OnSessionChanged;
            _pages = pages;
            _assinatura = null;
            _assinaturaConfirmada = false;
            _avisoCopiaEditavel = aviso;
            _ocrDisponibilidade = availability;
            Viewer = candidate;
            Thumbnails = thumbnails;
            _ocrDocumento = document;
            candidate.PropertyChanged += OnViewerPropertyChanged;
            candidate = null;
            thumbnails = null;
            document = null;
            OnPropertyChanged(nameof(OcrTooltip));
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

            var pergunta = suporte.PerguntaDeCopiaEditavel(Path.GetFileName(path)) ?? string.Empty;
            if (_dialogs.Show(
                    pergunta,
                    "PDF Studio Local",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.Yes) != MessageBoxResult.Yes)
            {
                return (path,
                    $"salvar indisponivel: {suporte.Rotulo} — abra o arquivo de novo para preparar a copia editavel");
            }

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

        _ = ClassifyInBackgroundAsync(path, cancellation.Token);
    }

    private async Task ClassifyInBackgroundAsync(string path, CancellationToken cancellationToken)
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
                IsClassifying = false;
                StatusText = BuildStatus();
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

    private void OnViewerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PdfViewerViewModel.CurrentPage)
            or nameof(PdfViewerViewModel.Zoom)
            or nameof(PdfViewerViewModel.PageCount))
        {
            StatusText = BuildStatus();
            SyncZoomPreset();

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
                if (!ReferenceEquals(_search, search) || cancellation.IsCancellationRequested) return;
                IndexProgress = $"indexando {report.Done}/{report.Total}";
                OnPropertyChanged(nameof(MatchSummary));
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
        _publishedRevision?.Protection.Dispose();
        await CloseViewerAsync();

        // S20b: o motor carregou tres .onnx e ocupa memoria nativa — solta
        // quando a janela fecha (armadilha 4: "Lazy, unica, descartada com a
        // janela").
        if (_ocrMotor is not null && _ocrMotor.IsValueCreated)
        {
            (_ocrMotor.Value as IDisposable)?.Dispose();
        }
        _ocrMotor = null;
    }
}
