using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using System.Security.Cryptography.X509Certificates;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.Imaging;

namespace PDFStudio.App;

/// <summary>
/// Janela principal (shell). Nao tem logica: apenas liga os comandos do
/// <see cref="MainViewModel"/> aos controles.
/// </summary>
public partial class MainWindow : Window
{
    private readonly IServiceProvider _services;
    private bool _closeApproved;
    private bool _closePending;
    private const string TabDragFormat = "PDFStudioLocal.DocumentTab";
    private static (MainWindow Window, DocumentTabItem Tab)? _tabInTransit;
    private DocumentTabItem? _pressedTab;
    private Point _tabPress;

    internal static Window? ActiveDialogOwner => Application.Current?.Windows.OfType<MainWindow>()
        .FirstOrDefault(window => window.IsActive) ?? Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault(window => window.IsVisible);

    private MainWindow NewEditorWindow()
    {
        var model = ActivatorUtilities.CreateInstance<MainViewModel>(_services);
        return new MainWindow(model, _services);
    }
    private void OpenAdditionalWindow(object sender, RoutedEventArgs e) => NewEditorWindow().Show();

    private async void DetachCurrentTab(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveTab is { } tab) await DetachTabAsync(tab);
    }
    private async Task DetachTabAsync(DocumentTabItem tab)
    {
        if (ViewModel is not { } source) return;
        var window = NewEditorWindow();
        try
        {
            window.Show();
            if (!await source.MoveTabToWindowAsync(tab, window.ViewModel!)) window.Close();
        }
        catch (Exception ex)
        {
            if (window.ViewModel?.Tabs.Count == 0) window.Close();
            MessageBox.Show(this, ex.Message, "Mover aba");
        }
    }
    private void BeginTabDrag(object sender, MouseButtonEventArgs e)
    {
        _pressedTab = null;
        if (e.OriginalSource is not DependencyObject origin ||
            System.Windows.Controls.ItemsControl.ContainerFromElement(DocumentTabs, origin) is not FrameworkElement { DataContext: DocumentTabItem tab }) return;
        if (e.OriginalSource is FrameworkElement { TemplatedParent: System.Windows.Controls.Button }) return;
        _pressedTab = tab;
        _tabPress = e.GetPosition(DocumentTabs);
    }
    private async void DragTab(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressedTab is not { } tab || _tabInTransit is not null) return;
        var delta = e.GetPosition(DocumentTabs) - _tabPress;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressedTab = null;
        bool canceled = false;
        QueryContinueDragEventHandler checkEscape = (_, args) => { if (args.EscapePressed) canceled = true; };
        DocumentTabs.QueryContinueDrag += checkEscape;
        _tabInTransit = (this, tab);
        DragDropEffects result;
        try { result = DragDrop.DoDragDrop(DocumentTabs, new DataObject(TabDragFormat, tab.TabId), DragDropEffects.Move); }
        finally { DocumentTabs.QueryContinueDrag -= checkEscape; _tabInTransit = null; }
        if (result == DragDropEffects.None && !canceled && !new Rect(RenderSize).Contains(Mouse.GetPosition(this)))
            await DetachTabAsync(tab);
    }
    private bool AcceptsTab(DragEventArgs e) => _tabInTransit is { } transfer && !ReferenceEquals(transfer.Window, this) &&
        e.Data.GetDataPresent(TabDragFormat, false) && Equals(e.Data.GetData(TabDragFormat, false), transfer.Tab.TabId) &&
        ViewModel is { IsBusy: false };
    private void OverTabStrip(object sender, DragEventArgs e)
    {
        if (sender == this && ViewModel is { IsBusy: false } && DroppedPdfFiles(e.Data).Count > 0)
        {
            e.Effects = e.AllowedEffects & DragDropEffects.Copy;
            e.Handled = true;
            return;
        }
        if (!e.Data.GetDataPresent(TabDragFormat, false) || sender == this && ViewModel?.HasDocument == true) return;
        e.Effects = AcceptsTab(e) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }
    private async void DropOnTabStrip(object sender, DragEventArgs e)
    {
        if (sender == this && ViewModel is { IsBusy: false } target && e.AllowedEffects.HasFlag(DragDropEffects.Copy) &&
            DroppedPdfFiles(e.Data) is { Count: > 0 } paths)
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            await target.OpenDroppedPdfFilesAsync(paths);
            return;
        }
        if (!e.Data.GetDataPresent(TabDragFormat, false) || sender == this && ViewModel?.HasDocument == true) return;
        bool accepts = AcceptsTab(e);
        e.Handled = true;
        e.Effects = accepts ? DragDropEffects.Move : DragDropEffects.None;
        if (!accepts || _tabInTransit is not { } transfer || transfer.Window.ViewModel is not { } source || ViewModel is not { } destination) return;
        try { await source.MoveTabToWindowAsync(transfer.Tab, destination); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Mover aba"); }
    }

    internal static IReadOnlyList<string> DroppedPdfFiles(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop, false) ||
            data.GetData(DataFormats.FileDrop, false) is not string[] { Length: > 0 } paths ||
            paths.Any(p => !string.Equals(System.IO.Path.GetExtension(p), ".pdf", StringComparison.OrdinalIgnoreCase))) return [];
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void CurrentBookmarkChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.ListBox { SelectedItem: { } item } list && ReferenceEquals(list, e.OriginalSource))
            list.ScrollIntoView(item);
    }

    private void EditBookmark(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { CanInteract: true } vm &&
            sender is FrameworkElement { DataContext: PDFStudio.DocumentModel.PdfBookmarkNode bookmark })
            new BookmarkWindow(vm, bookmark) { Owner = this }.ShowDialog();
    }

    private void SelectBookmarkForMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        var row = System.Windows.Controls.ItemsControl.ContainerFromElement(BookmarkList, source) as System.Windows.Controls.ListBoxItem;
        BookmarkList.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, row?.Content);
    }

    private void CanUseBookmarkClipboard(object sender, CanExecuteRoutedEventArgs e)
    {
        bool selected = BookmarkList.SelectedItem is PDFStudio.DocumentModel.PdfBookmarkNode;
        e.CanExecute = e.Command == ApplicationCommands.Paste
            ? ViewModel?.CanPasteBookmarks == true && (e.Parameter as string != "child" || selected)
            : selected && ViewModel?.CanInteract == true;
        e.Handled = true;
    }

    private void RunBookmarkClipboard(object sender, ExecutedRoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        var selected = BookmarkList.SelectedItem as PDFStudio.DocumentModel.PdfBookmarkNode;
        if (e.Command == ApplicationCommands.Paste)
        {
            var pasted = model.PasteBookmarks(e.Parameter as string == "root" ? null : selected, e.Parameter as string == "child");
            if (pasted is not null)
                BookmarkList.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, pasted);
        }
        else model.CopyBookmarks(selected, e.Command == ApplicationCommands.Cut);
        e.Handled = true;
        CommandManager.InvalidateRequerySuggested();
    }

    public MainWindow(MainViewModel viewModel, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(services);

        _services = services;
        _websiteHistory = viewModel.History ?? new PDFStudio.App.Services.DocumentHistory();

        InitializeComponent();
        // WPF reports the work area in device-independent pixels, including display scaling.
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, workArea.Width * 0.94);
        Height = Math.Min(Height, workArea.Height * 0.94);
        DocumentWorkspace.SizeChanged += (_, _) => ArrangeWorkspace();
        DataContext = viewModel;
        void RefreshCommentProperties() => CommentProperties.Select(PageComments.IsVisible && !viewModel.IsReadOnlyDocument &&
            PageComments.SelectedItems.Count == 1 ? PageComments.SelectedItem as PDFStudio.DocumentModel.PdfAnnotationItem : null);
        PageComments.SelectionChanged += (_, _) => RefreshCommentProperties();
        PageComments.IsVisibleChanged += (_, _) => RefreshCommentProperties();
        PrimaryViewerControl.CommentPropertiesRequested += (_, item) =>
        {
            if (!viewModel.IsLeftRailExpanded || viewModel.ActiveLeftRailTabIndex != 2)
                viewModel.SelectLeftRailTabCommand.Execute(2);
            if (!PageComments.Items.Contains(item)) SidebarCommentSearch.Clear();
            PageComments.SelectedItems.Clear();
            PageComments.SelectedItem = item;
            PageComments.ScrollIntoView(item);
        };
        CommentProperties.SaveChange = async (item, change) =>
        {
            if (await viewModel.RestyleCommentAsync(item, change) is { } updated) PageComments.SelectedItem = updated;
        };
        viewModel.BookmarkLinkRequested += OpenExternalLink;
        viewModel.BookmarkFileRequested += OpenBookmarkFile;
        PDFStudio.UI.Viewing.CommentTextClipboard.Register(this, selectedText: SelectedCommentText);
        PageComments.CommandBindings.Add(new CommandBinding(ApplicationCommands.Delete,
            (_, e) =>
            {
                viewModel.RemoveSelectedComments(PageComments.SelectedItems.Cast<PDFStudio.DocumentModel.PdfAnnotationItem>().ToArray());
                e.Handled = true;
            }, (_, e) => { e.CanExecute = viewModel.CanInteract && PageComments.SelectedItems.Count > 0; e.Handled = true; }));
        if (services.GetService<PDFStudio.App.Services.ShellAppearance>() is { } appearance) viewModel.UseAppearance(appearance);
        CommandBindings.Add(new CommandBinding(PDFStudio.UI.Viewing.PdfViewerControl.AutomaticScrollCommand,
            (_, _) => PrimaryViewerControl.ToggleAutomaticScroll(), (_, e) => e.CanExecute = viewModel.CanInteract && viewModel.IsDocumentViewActive));
        Activated += async (_, _) =>
        {
            if (viewModel.History is { } history)
            {
                var state = history.Read();
                viewModel.ApplyDocumentPreferences(state);
                if (viewModel.IsHomeViewActive) RefreshHomeHistory(state);
            }
            await viewModel.CheckOpenFileOnDiskAsync();
        };
        CommandPaletteItem Tool(string id, string title, string category, RoutedEventHandler open, bool needsDocument = true)
            => new(id, title, category, string.Empty, new RelayCommand(() => open(this, new RoutedEventArgs()),
                () => viewModel.CanInteract && (!needsDocument || viewModel.HasDocument)));
        viewModel.SetWindowTools(
            Tool("new-window", "Abrir nova janela", "Arquivo", OpenAdditionalWindow, false),
            Tool("named-versions", "Guardar ou restaurar uma versão nomeada", "Arquivo", OpenNamedVersions),
            Tool("insert-page-files", "Inserir arquivos após a página atual", "Páginas", InsertPageFiles),
            Tool("insert-scan", "Inserir páginas do scanner", "Páginas", InsertScan),
            Tool("split-scan", "Digitalizar para PDFs separados", "Arquivo", ScanToSeparateFiles, false),
            Tool("archive-scan", "Digitalizar para PDF/A-2b", "Arquivo", ScanToArchive, false),
            Tool("insert-page-clipboard", "Inserir páginas da área de transferência", "Páginas", InsertClipboardAfter),
            Tool("detach-tab", "Mover aba para nova janela", "Arquivo", DetachCurrentTab),
            Tool("digital-identity", "Criar identidade digital ou exportar certificado público", "Segurança", OpenDigitalIdentity, false),
            Tool("geospatial-map", "Mapa geográfico, coordenadas e importação de GeoTIFF", "Medição", OpenGeospatialMap, false),
            Tool("measure-drawing", "Medir desenho com encaixe", "Medição", MeasureDrawing),
            Tool("folder-search", "Pesquisar texto em uma pasta de PDFs", "Pesquisa", OpenFolderSearch, false) with { Shortcut = "Ctrl+Shift+F" },
            Tool("portfolio-create", "Criar portfólio com pastas e campos personalizados", "Arquivo", OnCreatePortfolio, false),
            Tool("recover-drafts", "Recuperar rascunhos", "Arquivo", OnRecoverDrafts, false),
            Tool("portfolio-browse", "Explorar portfólio e anexos", "Arquivo", OnBrowsePortfolio),
            Tool("manage-attachments", "Adicionar, descrever ou remover anexos", "Arquivo", ManageAttachments),
            Tool("replace-pages", "Substituir conteúdo de páginas", "Organizar páginas", ReplacePageContent),
            Tool("redact-areas", "Tarjar áreas com o mouse", "Segurança", OnAreaRedaction),
            Tool("sec-redact", "Localizar e tarjar CPF, CNPJ, e-mail, telefone ou texto", "Segurança", OnTextRedaction),
            Tool("windows-certificate", "Assinar com certificado do Windows", "Segurança", SignWithWindowsCertificate),
            Tool("signed-revisions", "Ver e comparar revisões assinadas", "Segurança", OnSignedRevisions),
            new("clear-signatures", "Limpar todas as assinaturas", "Segurança", string.Empty, viewModel.ClearAllSignaturesCommand),
            Tool("reading-order", "Editar tags e ordem de leitura", "Acessibilidade", OnTaggedPdf),
            Tool("reading-view", "Reorganizar texto para leitura e ler em voz alta", "Acessibilidade", OnAccessibleReading) with { Shortcut = "Ctrl+Shift+Y" },
            Tool("print-profile", "Verificar perfil de impressão", "Impressão", OnCustomPrintInspection),
            Tool("arrange-objects", "Mover, alinhar e distribuir objetos", "Editar PDF", OnArrangeObjects),
            Tool("format-text-selection", "Formatar trecho de texto", "Editar PDF", FormatTextSelection),
            Tool("filter-comments", "Filtrar comentários do documento", "Comentários", FilterDocumentComments),
            Tool("migrate-comments", "Trazer comentários da versão anterior", "Comentários", MigrateReviewComments),
            Tool("ink-eraser", "Borracha de traços de tinta", "Comentários", ToggleInkEraser),
            Tool("move-comments", "Mover comentários na página", "Comentários", MoveCommentsOnPage),
            Tool("document-content-search", "Pesquisar texto, comentários e marcadores", "Exibir", FindDocumentContent),
            Tool("vector-drawing", "Editar desenho vetorial", "Editar PDF", OnVectorDrawing),
            Tool("fill-sign", "Preencher e assinar um formulário em papel", "Formulários", OnFillFlatForm),
            Tool("print-layout", "Montagem e prévia de impressão, livreto e pôster", "Arquivo", OnPrintLayout),
            Tool("pan-zoom-overview", "Visão geral e zoom", "Exibir", ShowPageOverview),
            Tool("layers", "Camadas do PDF", "Exibir", ShowLayers),
            Tool("copy-objects", "Copiar ou recortar objetos da página", "Editar PDF", OnCopyPageObjects),
            Tool("print-page-area", "Imprimir área da página", "Arquivo", PrintPageArea),
            Tool("crop-page-selection", "Recortar página por seleção", "Documento", CropPageBySelection),
            Tool("copy-page-snapshot", "Copiar área da página como imagem", "Editar", CopyPageSnapshot),
            Tool("paste-objects", "Colar objetos na página", "Editar PDF", OnPastePageObjects),
            Tool("find-replace", "Localizar e substituir texto", "Editar PDF", OnFindReplace) with { Shortcut = "Ctrl+H" },
            Tool("output-preview", "Prévia de saída e cobertura de tinta", "Impressão", OnOutputPreview),
            Tool("flatten-transparency", "Prévia e achatamento de transparências", "Impressão", OnFlattenTransparency),
            Tool("unembed-fonts", "Otimizar e desincorporar fontes", "Impressão", OnUnembedFonts),
            Tool("guided-file-actions", "Ações em vários PDFs", "Automação", OnGuidedActions, needsDocument: false),
            Tool("make-accessible-action", "Tornar acessível (ação guiada)", "Acessibilidade", OnMakeAccessibleAction, needsDocument: false),
            Tool("a11y-setup-assistant", "Assistente de configuração de acessibilidade", "Acessibilidade", OnAccessibilityAssistant),
            Tool("js-debugger", "Depurador e console JavaScript", "Formulários", OnJavaScriptDebugger),
            Tool("edit-all-javascripts", "Editar todos os JavaScripts e ações do documento", "Formulários", OnEditAllJavaScripts),
            Tool("certificate-security", "Segurança por certificado (chave pública)…", "Segurança", OnCertificateSecurity),
            Tool("arlington-validate", "Validar estrutura (Modelo Arlington PDF)", "Segurança", OnArlingtonValidate),
            Tool("custom-commands", "Comandos personalizados e conjuntos de ferramentas…", "Automação", OnCustomCommands, needsDocument: false),
            Tool("embedded-search-index", "Índice de pesquisa incorporado…", "Exibir", OnEmbeddedSearchIndex),
            Tool("preflight-droplets", "Droplets e preflight em lote…", "Impressão", OnPreflightDroplets, needsDocument: false),
            Tool("export-postscript-separations", "Exportar PostScript Nível 3 e separações…", "Impressão", OnOutputPreview),
            Tool("mrc-adaptive-compression", "Compressão adaptativa de digitalizações (MRC)…", "Impressão", OnMrcAdaptiveCompression),
            Tool("create-from-web-page", "Criar PDF de página da web…", "Arquivo", OnCreateFromWebPage, needsDocument: false),
            Tool("insert-from-web", "Inserir páginas de página da web…", "Documento", OnInsertFromWeb),
            Tool("ai-provider-settings", "Configurar provedor de IA (opcional)…", "Ferramentas", OnAiProviderSettings, needsDocument: false),
            Tool("a11y-alt-text-suggestions", "Sugerir texto alternativo com IA…", "Acessibilidade", OnAiAltTextSuggestions),
            Tool("redact-ai-suggestions", "Sugerir conteúdo para tarja com IA…", "Segurança", OnAiRedactionSuggestions),
            Tool("einvoice-pdfa3", "Incorporar fatura eletrônica XML (PDF/A-3)…", "Impressão", OnEInvoicePdfA3),
            Tool("preflight-audit-trail", "Auditoria de preflight e direitos UR3…", "Impressão", OnPreflightAuditAndExtras),
            Tool("page-templates", "Modelos de página e polilinhas para curvas…", "Documento", OnPageTemplatesAndCurves),
            Tool("job-options", "Predefinições .joboptions, trapping e JDF…", "Impressão", OnJobOptionsAndJdf),
            Tool("security-envelope", "Envelope de segurança e rótulos MIP…", "Segurança", OnSecurityEnvelopeAndMip),
            Tool("pdfx5-reference-xobjects", "Reference XObjects PDF/X-5 e contratos…", "Impressão", OnPdfX5AndContracts),
            Tool("ai-conversational-edit", "Edição por linguagem natural e tradução…", "Automação", OnNaturalEditAndTranslate),
            Tool("ai-charts-deck-podcast", "Gerar gráficos, apresentação 16:9 e áudio-resumo…", "Ferramentas", OnChartsDeckPodcast),
            Tool("multimedia-sound-richmedia", "Áudio, RichMedia, pôsteres e mídia legada…", "Comentários", OnMultimediaAndSound),
            Tool("model-3d-tree", "Modelos 3D (U3D/PRC) e árvore de modelo…", "Visualizar", OnModel3DAndTree),
            Tool("virtual-pdf-printer", "Impressora PDF virtual local e fila de spool…", "Criar", OnVirtualPdfPrinter, needsDocument: false),
            Tool("window-screenshot", "Capturar imagem da janela…", "Ferramentas", CaptureWindowScreenshot, needsDocument: false),
            Tool("user-guide", "Guia do usuário e referência de atalhos", "Ajuda", OpenUserGuide, needsDocument: false) with { Shortcut = "F1" },
            Tool("pdfcraft", "Abrir o PdfCraft desktop", "Ferramentas", OnPdfCraftDesktop, false),
            Tool("pdfcraft-web", "Abrir o PdfCraft web local", "Ferramentas", OnPdfCraftClick, false));
        PopulateToolsMenu(viewModel);
        InitializeToolPins(viewModel);
        void SyncFullScreenMenus()
        {
            PresentationLoop.IsChecked = viewModel.FullScreenDefaults.Loop;
            PresentationClick.IsChecked = viewModel.FullScreenDefaults.ClickToAdvance;
        }
        void SyncUiDirection()
        {
            FlowDirection = viewModel.IsRightToLeftUi ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }
        SyncFullScreenMenus();
        SyncUiDirection();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.FullScreenDefaults)) SyncFullScreenMenus();
            if (e.PropertyName == nameof(MainViewModel.IsRightToLeftUi)) SyncUiDirection();
        };
        var folderSearch = viewModel.WindowTools.First(t => t.Id == "folder-search").Command;
        InputBindings.Add(new System.Windows.Input.KeyBinding(viewModel.WindowTools.First(t => t.Id == "user-guide").Command,
            System.Windows.Input.Key.F1, System.Windows.Input.ModifierKeys.None));
        InputBindings.Add(new System.Windows.Input.KeyBinding(viewModel.WindowTools.First(t => t.Id == "reading-view").Command,
            System.Windows.Input.Key.Y, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift));
        InputBindings.Add(new System.Windows.Input.KeyBinding(folderSearch, System.Windows.Input.Key.F,
            System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift));
        InputBindings.Add(new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Replace,
            System.Windows.Input.Key.H, System.Windows.Input.ModifierKeys.Control));
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Replace,
            OnFindReplace, (_, args) => args.CanExecute = viewModel.CanInteract && viewModel.HasDocument && !viewModel.IsReadOnlyDocument));
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.SelectAll,
            async (_, _) => await viewModel.SelectAllDocumentTextAsync(),
            (_, args) => args.CanExecute = viewModel.CanInteract && viewModel.IsDocumentViewActive));
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Properties,
            async (_, _) => await ShowPropertiesAsync(false), (_, args) => args.CanExecute = viewModel.HasDocument && !viewModel.IsBusy && !viewModel.IsReadOnlyDocument));
        viewModel.FocusSearchRequested += OnFocusSearchRequested;
        viewModel.FocusFormValueRequested += OnFocusFormValueRequested;
        viewModel.ComparisonReady += OnComparisonReady;
        viewModel.OpenCreatePdfRequested += OnOpenCreatePdfRequested;
        viewModel.OpenBatchRequested += OnOpenBatchRequested;
        viewModel.OpenCompressionRequested += OnOpenCompressionRequested;
        viewModel.OpenSplitRequested += OnOpenSplitRequested;
        viewModel.OpenProtectPdfRequested += OnOpenProtectPdfRequested;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnSplitVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        SplitColumn.Width = SplitArea.IsVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    private void ArrangeWorkspace()
    {
        var width = DocumentWorkspace.ActualWidth;
        var compact = width < 820;
        HeaderActions.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        ToolsRailSlot.Visibility = width < 1000 ? Visibility.Collapsed : Visibility.Visible;
        NavigationDrawer.Width = Math.Clamp(width * 0.16, 118, 210);
        System.Windows.Controls.DockPanel.SetDock(DocumentSearch, width < 700
            ? System.Windows.Controls.Dock.Bottom : System.Windows.Controls.Dock.Right);
        System.Windows.Controls.DockPanel.SetDock(HomeActions, compact
            ? System.Windows.Controls.Dock.Bottom : System.Windows.Controls.Dock.Right);

        // On narrow windows, dock properties below the page so editing does not squeeze the canvas.
        System.Windows.Controls.Grid.SetRow(Inspector, compact ? 1 : 0);
        System.Windows.Controls.Grid.SetColumn(Inspector, compact ? 0 : 5);
        System.Windows.Controls.Grid.SetColumnSpan(Inspector, compact ? 7 : 1);
        Inspector.Width = compact ? double.NaN : Math.Clamp(width * 0.245, 270, 340);
        Inspector.MaxHeight = compact ? DocumentWorkspace.ActualHeight * 0.40 : double.PositiveInfinity;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (ViewModel?.IsToolsViewActive == true && e.PropertyName is nameof(MainViewModel.CanInteract) or nameof(MainViewModel.HasDocument))
            UpdateToolAvailability();
        if (e.PropertyName == nameof(MainViewModel.Viewer) && _presentation is { } slides && slides.Viewer != ViewModel?.Viewer)
            ExitReadingMode();
        if (e.PropertyName == nameof(MainViewModel.IsDocumentViewActive) && ViewModel is { ReadingMode: true, IsDocumentViewActive: false })
            ExitReadingMode();
        if (e.PropertyName == nameof(MainViewModel.ActiveTab) && ViewModel is { } model)
            _ = Dispatcher.InvokeAsync(model.CheckOpenFileOnDiskAsync);
        if (e.PropertyName == nameof(MainViewModel.PfxPassword) && ViewModel?.PfxPassword.Length == 0) PfxSecret.Clear();
        if (e.PropertyName == nameof(MainViewModel.IsCommandPaletteOpen) && ViewModel?.IsCommandPaletteOpen == true)
        {
            Dispatcher.BeginInvoke(() =>
            {
                CommandPaletteBox.Focus();
                CommandPaletteBox.SelectAll();
            });
        }
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private async void PrintPageArea(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.PrintPageAreaAsync(frame =>
        {
            var picker = new ScreenRegionWindow(frame) { Owner = this };
            picker.ConfigurePrintSelection();
            return picker.ShowDialog() == true ? picker.SelectedFraction : null;
        });
    }

    private async void CopySelectedImage(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.CopySelectedImageAsync(Services.ClipboardImage.Write);
    }

    private async void CopyTextWithLayout(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        await model.CopySelectionWithLayoutAsync(Services.FormattedClipboard.Write);
    }

    private async void ApplyFileWatermark(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { Viewer: { } viewer } model) return;
        var dialog = new FileWatermarkWindow(viewer.PageCount) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Options is { } options) await model.ApplyFileWatermarkAsync(options);
    }

    private async void EditSelectedImageExternally(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        await model.EditImageInApplicationAsync(path =>
        {
            var window = new ExternalImageWindow(path) { Owner = this };
            return window.ShowDialog() == true ? window.ResultPath : null;
        });
    }

    private async void CleanScanImage(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.CleanScanImageAsync(source =>
        {
            var window = new ImagePreprocessWindow(source, PreprocessProfile.PaperBackground, cleanupOnly: true) { Owner = this };
            return window.ShowDialog() == true ? window.ViewModel.AfterImage : null;
        });
    }

    private async void CopyPageSnapshot(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.CopyPageSnapshotAsync(frame =>
        {
            var dialog = new ScreenRegionWindow(frame, copyFromPage: true) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.SelectedPixels() : null;
        }, Clipboard.SetImage);
    }

    private async void CropPageBySelection(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.CropPageBySelectionAsync(frame =>
        {
            var dialog = new ScreenRegionWindow(frame) { Owner = this, Title = "Recortar página" };
            dialog.Instructions.Text = "Arraste um retângulo para marcar a parte da página que deseja manter.";
            dialog.ResetButton.Content = "Página inteira";
            dialog.AcceptButton.Content = "Aplicar recorte";
            return dialog.ShowDialog() == true ? dialog.SelectedFraction : null;
        });
    }

    private async void ShowStampLibrary(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        try
        {
            using var library = new PDFStudio.Storage.StampLibrary();
            var window = new StampLibraryWindow(library, model.HasDocument && model.CanInteract) { Owner = this };
            if (window.ShowDialog() != true || window.Chosen is not { } stamp) return;
            await model.PlaceLibraryStampAsync(stamp, frame =>
            {
                var dialog = new ScreenRegionWindow(frame) { Owner = this };
                dialog.ConfigureStamp((System.Windows.Media.Imaging.BitmapSource)window.Preview.Source, stamp.Name, model.Viewer!.ViewRotation);
                return dialog.ShowDialog() == true ? dialog.SelectedFraction : null;
            });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Biblioteca de carimbos"); }
    }

    private async void AddNavigationLink(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.AddNavigationLinkAsync(frame =>
        {
            var picker = new ScreenRegionWindow(frame) { Owner = this };
            picker.ConfigureNavigationLink();
            return picker.ShowDialog() == true ? (picker.SelectedFraction, (PDFStudio.Core.Pdf.NamedPageAction)picker.LinkAction.SelectedValue) : null;
        });
    }

    private async void AddLayerLink(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.AddLayerLinkAsync((frame, layers) =>
        {
            var picker = new ScreenRegionWindow(frame) { Owner = this };
            picker.ConfigureLayerLink(layers);
            return picker.ShowDialog() == true ? (picker.SelectedFraction, picker.LayerAction) : null;
        });
    }

    private async void AddArticleLink(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        string? articleFile = null;
        if (sender is System.Windows.Controls.MenuItem { Tag: "External" })
        {
            var open = new Microsoft.Win32.OpenFileDialog { Title = "PDF que contém o artigo", Filter = "Arquivo PDF|*.pdf" };
            if (open.ShowDialog(this) != true) return;
            articleFile = open.FileName;
        }
        await model.AddArticleLinkAsync((frame, articles) =>
        {
            var picker = new ScreenRegionWindow(frame) { Owner = this };
            picker.ConfigureArticleLink(articles);
            return picker.ShowDialog() == true && picker.ArticleDestination is { } target ? (picker.SelectedFraction, target) : null;
        }, articleFile);
    }

    private async void AddEmbeddedLink(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.AddEmbeddedLinkAsync((frame, members) =>
        {
            var picker = new ScreenRegionWindow(frame) { Owner = this };
            picker.ConfigureEmbeddedLink(members);
            return picker.ShowDialog() == true && picker.EmbeddedFile.SelectedItem is PDFStudio.Core.Pdf.PdfPortfolio.Member member &&
                int.TryParse(picker.EmbeddedPage.Text, out int page) ? (picker.SelectedFraction, member, page) : null;
        });
    }

    private async void OpenLinkedArticle(object? sender, PDFStudio.Core.Pdf.LinkedArticleFile link)
    {
        if (ViewModel is not { } model || sender is not FrameworkElement { DataContext: PDFStudio.UI.Viewing.PdfViewerViewModel viewer }) return;
        try
        {
            string name = link.FileName.Replace('/', System.IO.Path.DirectorySeparatorChar);
            string suggested = System.IO.Path.IsPathRooted(name) || name.Contains(':') ? System.IO.Path.GetFileName(name) : name;
            var open = new Microsoft.Win32.OpenFileDialog { Title = $"Abrir o PDF do artigo · {link.FileName}", Filter = "Arquivo PDF|*.pdf",
                InitialDirectory = System.IO.Path.GetDirectoryName(viewer.FilePath), FileName = suggested };
            if (open.ShowDialog(this) == true) await model.FollowArticleFileAsync(link, open.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Abrir artigo"); }
    }

    private async void OpenEmbeddedLink(object? sender, PDFStudio.Core.Pdf.EmbeddedPdfLink link)
    {
        if (ViewModel is { IsProtectedView: true } vm)
        {
            vm.ReportProtectedViewBlock("Anexos incorporados estão bloqueados no modo de exibição protegida. Clique em 'Habilitar recursos' para desbloquear.");
            return;
        }
        if (sender is not FrameworkElement { DataContext: PDFStudio.UI.Viewing.PdfViewerViewModel viewer }) return;
        bool enforce = ViewModel?.BlockRiskyAttachments ?? true;
        foreach (var target in link.Steps.Select(s => s.Key).Append(link.ExternalFile).Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            var trust = PDFStudio.Core.Pdf.AttachmentTrustPolicy.Evaluate(target, enforce);
            if (trust.IsBlocked)
            {
                MessageBox.Show(this, trust.Reason, "Abrir anexo", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        using var revision = viewer.RetainCurrentRevision();
        var window = new EmbeddedReaderWindow(viewer.SourcePath, System.IO.Path.GetFileName(viewer.FilePath), link) { Owner = this };
        window.Reader.ExternalLinkRequested += OpenExternalLink;
        try { await window.RunAsync(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Abrir anexo"); }
        finally { window.Reader.ExternalLinkRequested -= OpenExternalLink; }
    }

    private async void OpenBookmarkFile(object? sender, PDFStudio.DocumentModel.BookmarkFileDestination destination)
    {
        if (ViewModel is not { Viewer: { } viewer } model) return;
        try
        {
            var open = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Abrir o PDF do marcador · {destination.FileName}", Filter = "Arquivo PDF|*.pdf",
                InitialDirectory = System.IO.Path.GetDirectoryName(viewer.FilePath),
                FileName = System.IO.Path.GetFileName(destination.FileName),
            };
            if (open.ShowDialog(this) == true) await model.FollowBookmarkFileAsync(destination, open.FileName);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Abrir PDF do marcador"); }
    }

    private void SaveDecorationProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Salvar perfil de cabeçalho, rodapé e marca d'água",
            Filter = "Perfil do PDF Studio|*.pdfperfil", DefaultExt = ".pdfperfil", AddExtension = true };
        if (ViewModel is not { } model || dialog.ShowDialog(this) != true) return;
        try { model.SaveDecorationProfile(dialog.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, dialog.Title); }
    }

    private void LoadDecorationProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Carregar perfil de cabeçalho, rodapé e marca d'água",
            Filter = "Perfil do PDF Studio|*.pdfperfil" };
        if (ViewModel is not { } model || dialog.ShowDialog(this) != true) return;
        try { model.LoadDecorationProfile(dialog.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, dialog.Title); }
    }

    private async void ComposeEmail(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model)
            await model.ComposePdfEmailAsync((path, name) => Task.FromResult(Services.SystemMail.Compose(
                new System.Windows.Interop.WindowInteropHelper(this).Handle, path, name)));
    }

    private async void SaveEmailDraft(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Rascunho de e-mail (*.eml)|*.eml", DefaultExt = ".eml",
            FileName = System.IO.Path.GetFileNameWithoutExtension(model.Viewer?.FilePath) + ".eml" };
        if (dialog.ShowDialog(this) != true) return;
        await model.ComposePdfEmailAsync(async (path, name) =>
        {
            await Services.PdfEmailDraft.SaveAsync(dialog.FileName, path, name);
            return true;
        });
    }

    private async void SaveSanitizedCopy(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.SaveSanitizedCopyAsync();
    }

    private async void OptimizeCopy(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { HasDocument: true, CanInteract: true } model) return;
        var window = new OptimizeCopyWindow { Owner = this };
        if (window.ShowDialog() == true) await model.SaveOptimizedCopyAsync(window.Options);
    }

    private async void EditBaseAddress(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.EditBaseAddressAsync(current =>
        {
            var window = new BaseAddressWindow(current) { Owner = this };
            return window.ShowDialog() == true ? window.Address.Text.Trim() : null;
        });
    }

    private async void RemoveStandardIdentification(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model && sender is System.Windows.Controls.Button { Tag: string standard })
            await model.RemoveStandardIdentificationAsync(standard);
    }

    private async void EditXmp(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.EditXmpAsync(current =>
        {
            var window = new XmpWindow(current) { Owner = this };
            return window.ShowDialog() == true ? window.Packet.Text : null;
        });
    }

    private async void ChangePagePaper(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.ChangePagePaperAsync((size, page, count) =>
        {
            var window = new PagePaperWindow(size, page, count) { Owner = this };
            return window.ShowDialog() == true ? window.Paper : null;
        });
    }

    private void ExpandBookmarkList(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model || sender is not System.Windows.Controls.MenuItem { Tag: string action }) return;
        if (action is "todos" or "nenhum") model.ExpandBookmarks(action == "todos");
        else if (BookmarkList.SelectedItem is PDFStudio.DocumentModel.PdfBookmarkNode selected)
            model.ExpandBookmarks(action == "expandir", selected);
    }

    private void ToggleBookmark(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PDFStudio.DocumentModel.PdfBookmarkNode mark } &&
            ViewModel?.BookmarkExpanded(mark) is bool expanded) ViewModel.ExpandBookmarks(!expanded, mark);
    }

    private async void CreateHeadingBookmarks(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        bool styles = sender is System.Windows.Controls.MenuItem { Tag: "estilos" };
        await model.CreateHeadingBookmarksAsync(styles ? options =>
        {
            var window = new BookmarkStylesWindow(options) { Owner = this };
            return window.ShowDialog() == true ? window.Levels : null;
        } : null);
    }

    private async void EditDocumentLinks(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model && sender is System.Windows.Controls.MenuItem { Tag: string value } &&
            Enum.TryParse<PDFStudio.Core.Editing.LinkBatchAction>(value, out var action))
            await model.EditLinksAsync(action);
    }

    private async void ReplacePageContent(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        var picker = new Microsoft.Win32.OpenFileDialog { Title = "PDF com as páginas de substituição", Filter = "Arquivo PDF|*.pdf" };
        if (picker.ShowDialog(this) == true) await model.ReplacePagesAsync(picker.FileName, (count, current, incoming) =>
        {
            var dialog = new ReplacePagesWindow(count, current, picker.FileName, incoming) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Selection : null;
        });
    }

    private async void RecognizePages(object sender, RoutedEventArgs e) => await RunOcrAsync(null);

    private async void ReviewRecognizedPages(object sender, RoutedEventArgs e) =>
        await RunOcrAsync((page, raster) => Dispatcher.Invoke(() =>
        {
            var window = new OcrReviewWindow(page, raster) { Owner = this };
            return window.ShowDialog() == true ? window.Corrections : null;
        }));

    private async Task RunOcrAsync(Batch.ReviewOcrPage? review)
    {
        if (ViewModel is { } model) await model.RecognizePagesAsync((count, current) =>
        {
            var window = new OcrPagesWindow(count, current, model.OcrLanguage, model.OcrTreatment) { Owner = this };
            return window.ShowDialog() == true ? window.Selection : null;
        }, review);
    }

    private bool _closeAfterCommentPlacement;
    private void ShowPageAnnotationTools(object sender,RoutedEventArgs e)
    {
        if (ViewModel is not { CanInteract:true, IsReadOnlyDocument:false } model) return;
        model.ShowComments=true;
        PrimaryViewerControl.OpenAnnotationTools();
    }
    private void StartPageHighlight(object sender,RoutedEventArgs e)
    {
        if (ViewModel is not { CanInteract:true, IsReadOnlyDocument:false } model) return;
        model.ShowComments=true;
        if (model.Viewer is { } viewer && (viewer.HasSelection || viewer.SelectedObject!=null))
        {
            model.AddHighlightCommand.Execute(null);
            if (!model.KeepCommentTool) return;
        }
        PrimaryViewerControl.OpenAnnotationTools(PDFStudio.DocumentModel.PdfAnnotationKind.Highlight);
    }
    private async void MoveCommentsOnPage(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanInteract:true } model) return;
        bool save = false;
        var completed = await model.MoveReviewCommentsAsync(async sheet =>
        {
            var panel = new CommentPlacementPanel(sheet);
            EditorShell.IsEnabled = false;
            CommentPlacementHost.Content = panel;
            CommentPlacementHost.Visibility = Visibility.Visible;
            try { return await panel.Completion; }
            finally
            {
                save = panel.SaveAfterApply;
                CommentPlacementHost.Visibility = Visibility.Collapsed;
                CommentPlacementHost.Content = null;
                EditorShell.IsEnabled = true;
                PrimaryViewerControl.Focus();
            }
        });
        if (completed && save && model.SaveCommand.CanExecute(null)) await model.SaveCommand.ExecuteAsync(null);
        if (_closeAfterCommentPlacement) { _closeAfterCommentPlacement=false; if (completed) Close(); }
    }

    private void ToggleInkEraser(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { IsReadOnlyDocument: false, CanInteract: true } model) return;
        model.ShowComments = true;
        PrimaryViewerControl.ToggleInkEraser();
    }

    private async void MigrateReviewComments(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        var open = new Microsoft.Win32.OpenFileDialog { Title = "Versão anterior com os comentários", Filter = "PDF (*.pdf)|*.pdf" };
        if (open.ShowDialog(this) != true) return;
        await model.MigrateReviewCommentsAsync(open.FileName, plan =>
        {
            var dialog = new MigrateCommentsWindow(plan) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Mapping : null;
        });
    }

    private async void FilterDocumentComments(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.ReviewCommentsAsync(async path =>
        {
            var window = new ReviewCommentsWindow(path) { Owner = this };
            window.ShowDialog();
            await window.Completion;
            return window.SelectedPage;
        });
    }

    private async void FindDocumentContent(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.FindDocumentContentAsync(async source =>
        {
            var dialog = new DocumentSearchWindow(source, model.SearchText ?? "", model.SearchDefaults) { Owner = this };
            dialog.ShowDialog();
            await dialog.Completion;
            return dialog.Choice;
        });
    }

    private async void ManageAttachments(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.ManageAttachmentsAsync(members =>
        {
            var dialog = new AttachmentEditWindow(members) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Choice : null;
        });
    }

    private async void FormatTextSelection(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.FormatTextSelectionAsync((paragraphs, selection) =>
        {
            var dialog = new FormatSelectionWindow(paragraphs, selection) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Choice : null;
        });
    }

    private async void ExportDocumentPages(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { HasDocument: true } model) return;
        var dialog = new PageExportWindow(model.CurrentRevisionPageCount, model.History, model.RecognizeScansOnExport, model.OcrLanguage) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Options is { } options && dialog.OutputDirectory is { } directory)
        {
            if (PdfPageExport.IsTextFormat(options.Format))
            {
                model.RecognizeScansOnExport = dialog.RecognizeScans.IsChecked == true;
                if (dialog.RecognitionLanguage.SelectedItem is PDFStudio.OCR.OcrRecognitionProfile profile) model.OcrLanguage = profile;
            }
            await model.ExportDocumentPagesAsync(options, directory);
        }
    }

    private void ShowScanPresets(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, ScanPresetMenu) || ViewModel is not { } model) return;
        ScanPresetMenu.Items.Clear();
        foreach (var preset in model.ScanPresets)
        {
            var item = new System.Windows.Controls.MenuItem { Header = preset.Label, IsCheckable = true, IsChecked = model.ScanPreset == preset };
            item.Click += (_, _) => model.ScanPreset = preset;
            ScanPresetMenu.Items.Add(item);
        }
    }

    private void ShowRecentDocuments(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, RecentDocuments) || ViewModel is not { History: { } history } vm) return;
        var state = history.Read();
        RecentDocuments.Items.Clear();
        foreach (var view in state.Recent)
        {
            var item = new System.Windows.Controls.MenuItem { Header = System.IO.Path.GetFileName(view.Path).Replace("_", "__"), ToolTip = view.Path,
                IsEnabled = System.IO.File.Exists(view.Path) };
            item.Click += async (_, _) => await OpenHistoryEntryAsync(view.Path);
            RecentDocuments.Items.Add(item);
        }
        if (state.Recent.Count > 0) RecentDocuments.Items.Add(new System.Windows.Controls.Separator());
        var restore = new System.Windows.Controls.MenuItem { Header = "Reabrir as abas da última sessão", IsEnabled = state.Enabled && state.Tabs.Count > 0 };
        restore.Click += async (_, _) => await vm.RestoreOpenTabsAsync(state);
        var startup = new System.Windows.Controls.MenuItem { Header = "Reabrir as abas ao iniciar", IsCheckable = true, IsEnabled = state.Enabled, IsChecked = state.RestoreAtStartup };
        startup.Click += (_, _) => history.RestoreOnStart(startup.IsChecked);
        var remember = new System.Windows.Controls.MenuItem { Header = "Lembrar documentos e posições de leitura", IsCheckable = true, IsChecked = state.Enabled };
        remember.Click += (_, _) => { history.SetEnabled(remember.IsChecked); RefreshHomeHistory(); };
        var clear = new System.Windows.Controls.MenuItem { Header = "Limpar histórico", IsEnabled = state.Recent.Count + state.Tabs.Count > 0 };
        clear.Click += (_, _) => { history.Clear(); RefreshHomeHistory(); };
        foreach (var item in new[] { restore, startup, remember, clear }) RecentDocuments.Items.Add(item);
    }

    private async Task OpenHistoryEntryAsync(string path)
    {
        if (ViewModel is not { } model) return;
        if (!System.IO.File.Exists(path)) { RefreshHomeHistory(); return; }
        var open = model.Tabs.FirstOrDefault(tab => Services.DocumentHistory.Same(tab.FilePath, path));
        if (open is null) await model.OpenInNewTabAsync(path);
        else { model.ActiveTab = open; model.ShowDocumentViewCommand.Execute(null); }
    }

    private void HomeVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) RefreshHomeHistory();
    }

    private void EditDocumentPreferences(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.History is not { } history) return;
        var dialog = new DocumentPreferencesWindow(history) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var state = history.Read();
        RefreshHomeHistory(state);
    }

    private void RefreshHomeHistory(Services.DocumentHistory.State? state = null)
    {
        if (HomeRecentFiles is null) return;
        state ??= ViewModel?.History?.Read();
        var files = state is { Enabled: true } ? state.Recent.Select(entry => new
            { Name = System.IO.Path.GetFileName(entry.Path), entry.Path, Exists = System.IO.File.Exists(entry.Path) }).ToArray() : null;
        HomeRecentFiles.ItemsSource = files;
        HomeHistory.Visibility = files is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OpenHomeRecent(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path }) await OpenHistoryEntryAsync(path);
    }

    private async void OnSignedRevisions(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || vm.SignatureSourcePath is not { } baseline) return;
        var options = new PDFStudio.Core.Signatures.SignatureVerificationOptions(vm.SignatureVerificationTimeMode);
        await vm.ViewCurrentRevisionAsync("Revisões assinadas", (current, viewer) =>
            new SignedRevisionsWindow(baseline, current, viewer.FilePath, options) { Owner = this }.ShowDialog());
    }

    private async void MeasureDrawing(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.MeasureDrawingAsync((frame, source, page, geometry) =>
        {
            var picker = new MeasureDrawingWindow(frame, source, page, geometry, vm.MeasuringDefaults) { Owner = this };
            return picker.ShowDialog() == true ? picker.Measurement : null;
        });
    }

    private async void ShowLayers(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Camadas do PDF", (source, viewer) =>
            new LayerPreviewWindow(source, viewer.CurrentPage) { Owner = this }.ShowDialog());
    }

    private async void OnFlattenTransparency(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Prévia e achatamento de transparências", (source, _) =>
            new FlattenerPreviewWindow(source) { Owner = this }.ShowDialog());
    }

    private async void ShowArticles(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ReadArticlesAsync((source, articles) =>
        {
            var window = new ArticleReaderWindow(source, articles) { Owner = this };
            return window.ShowDialog() == true ? window.SelectedPage : null;
        });
    }

    private void ClearPageGuides(object sender, RoutedEventArgs e) => ViewModel?.Viewer?.SetGuides([]);

    private async void OnRecoverDrafts(object sender, RoutedEventArgs e) => await ReviewRecoverableDraftsAsync(false);

    internal async Task ReviewRecoverableDraftsAsync(bool atStartup)
    {
        if (ViewModel is not { IsBusy: false } vm) return;
        try
        {
            var store = _services.GetRequiredService<PDFStudio.Storage.SessionRecoveryStore>();
            var drafts = await Task.Run(() => store.FindRecoverableSessions());
            if (!IsVisible) return;
            if (drafts.Count == 0)
            {
                if (!atStartup) MessageBox.Show(this, "Não há rascunhos para recuperar.", "Recuperar rascunhos");
                return;
            }
            var picker = new SessionRecoveryWindow(drafts) { Owner = this };
            if (picker.ShowDialog() != true) return;
            foreach (var entry in picker.SelectedDrafts)
                if (IsVisible && !await vm.OpenRecoveredSessionAsync(entry))
                    MessageBox.Show(this, $"Não foi possível abrir o rascunho de {entry.OriginalPath}.", "Recuperar rascunhos");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Falha ao recuperar rascunhos.");
            if (IsVisible) MessageBox.Show(this, ex.Message, "Recuperar rascunhos", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OpenFolderSearch(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanInteract: true } vm) return;
        var window = new FolderSearchWindow(System.IO.Path.GetDirectoryName(vm.Viewer?.FilePath), preferences: vm.SearchDefaults) { Owner = this };
        if (window.ShowDialog() == true && window.SelectedHit is { } hit && await vm.OpenInNewTabAsync(hit.FilePath))
            vm.Viewer?.GoToPage(hit.Page);
    }

    private void OnComparisonReady(string current, string title, string other, PDFStudio.Core.Compare.DocumentCompareReport report) =>
        new ComparisonWindow(current, title, other, report) { Owner = this }.ShowDialog();

    private void OnPfxSecretChanged(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) vm.PfxPassword = PfxSecret.Password;
    }

    private void ChoosePfxFile(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Certificado digital|*.pfx;*.p12", CheckFileExists = true };
        if (ViewModel is { } vm && picker.ShowDialog(this) == true) vm.PfxCertificatePath = picker.FileName;
    }

    private async void InsertPageFiles(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { HasDocument: true, IsBusy: false } vm) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Inserir após a página atual",
            Filter = "PDF, imagens, texto e documentos|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff;*.txt;*.docx;*.doc;*.odt;*.rtf;*.xlsx;*.xls;*.ods;*.pptx;*.ppt;*.odp;*.ps;*.eps;*.md;*.markdown;*.htm;*.html|Todos os arquivos|*.*" };
        if (dialog.ShowDialog(this) == true) await vm.InsertPageFilesAsync(dialog.FileNames, _services.GetRequiredService<PDFStudio.Core.Merge.IMergePipeline>(), false);
    }

    private async void InsertDroppedFiles(object? sender, PDFStudio.UI.Viewing.PageFilesDroppedEventArgs e)
    {
        if (ViewModel is { HasDocument: true, IsBusy: false } vm)
            await vm.InsertPageFilesAsync(e.Paths, _services.GetRequiredService<PDFStudio.Core.Merge.IMergePipeline>(), e.Before, e.Page);
    }

    private async void InsertDroppedDocumentPages(object? sender, PDFStudio.UI.Viewing.DocumentPagesDroppedEventArgs e)
    {
        if (ViewModel is { CanInteract: true } target && Window.GetWindow(e.Source)?.DataContext is MainViewModel source &&
            source.Thumbnails == e.Source.DataContext)
            await target.InsertDraggedPagesAsync(source, e.Pages, e.Page, e.Before, _services.GetRequiredService<PDFStudio.Core.Merge.IMergePipeline>());
    }

    private async void InsertScan(object sender, RoutedEventArgs e) =>
        await InsertScanAsync(folder => CreatePdfWindow.AcquireScannerImage(this, folder));

    private async void AppendScan(object sender, RoutedEventArgs e) =>
        await InsertScanAsync(folder => CreatePdfWindow.AcquireScannerImage(this, folder), append: true);

    private async void ScanToSeparateFiles(object sender, RoutedEventArgs e)
    {
        try
        {
            await SplitScanAsync(folder => CreatePdfWindow.AcquireScannerImage(this, folder), async model =>
            {
                var window = new SplitWindow(model) { Owner = this, Title = "Digitalizar para PDFs separados" };
                window.ShowDialog();
                if (model.SplitCommand.ExecutionTask is { } pending) await pending;
                if (model.SplitSeveralCommand.ExecutionTask is { } batch) await batch;
            });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Digitalizar para PDFs separados"); }
    }

    private async void ScanToArchive(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanInteract: true } model) return;
        try { await WithScannedPdfAsync(folder => CreatePdfWindow.AcquireScannerImage(this, folder), model.ExportArchivedScanAsync, archival: true); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Digitalizar para PDF/A-2b"); }
    }

    internal Task SplitScanAsync(Func<System.IO.DirectoryInfo, string?> acquire, Func<PDFStudio.UI.Split.SplitViewModel, Task> chooseOutput) =>
        WithScannedPdfAsync(acquire, async source =>
        {
            using var model = _services.GetRequiredService<PDFStudio.UI.Split.SplitViewModel>();
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            model.OutputDirectory = documents;
            model.Initialize(source, System.IO.Path.Combine(documents, "Digitalização.pdf"));
            model.SelectedMode = PDFStudio.Core.Split.SplitMode.OnePerPage;
            await chooseOutput(model);
        });

    internal static async Task WithScannedPdfAsync(Func<System.IO.DirectoryInfo, string?> acquire, Func<string, Task> usePdf, bool archival = false)
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("pdfstudio-digitalizacao-");
        string? scan = null;
        string source = System.IO.Path.Combine(folder.FullName, "Digitalização.pdf");
        try
        {
            scan = acquire(folder);
            if (scan is null) return;
            await Task.Run(() =>
            {
                if (!archival)
                {
                    var result = PDFStudio.Core.Merge.ImageToPdfNormalizer.Normalize(scan, source, PDFStudio.Core.Merge.MergeOptions.A4);
                    if (result.Failed) throw new System.IO.InvalidDataException(result.FailureReason);
                    return;
                }
                (double, double) dpi = default;
                if (System.IO.Path.GetExtension(scan).ToLowerInvariant() is not (".tif" or ".tiff"))
                {
                    using var input = System.IO.File.OpenRead(scan);
                    var frame = System.Windows.Media.Imaging.BitmapFrame.Create(input, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                        System.Windows.Media.Imaging.BitmapCacheOption.OnDemand);
                    dpi = (frame.DpiX, frame.DpiY);
                }
                PDFStudio.Analysis.ArchivalScanDocument.Write(scan, source, dpi);
            });
            await usePdf(source);
        }
        finally
        {
            System.IO.File.Delete(source);
            if (scan is not null && string.Equals(System.IO.Path.GetDirectoryName(scan), folder.FullName, StringComparison.OrdinalIgnoreCase))
                System.IO.File.Delete(scan);
            if (!folder.EnumerateFileSystemInfos().Any()) folder.Delete();
        }
    }

    internal async Task InsertScanAsync(Func<System.IO.DirectoryInfo, string?> acquire, bool append = false)
    {
        if (ViewModel is not { CanInteract: true, Viewer: { } viewer } vm) return;
        var page = append ? viewer.PageCount : viewer.CurrentPage;
        var folder = System.IO.Directory.CreateTempSubdirectory("pdfstudio-digitalizacao-");
        try
        {
            if (acquire(folder) is { } scan && vm.Viewer == viewer)
                await vm.InsertPageFilesAsync([scan], _services.GetRequiredService<PDFStudio.Core.Merge.IMergePipeline>(), false, page);
        }
        finally { folder.Delete(true); }
    }

    private async void InsertClipboardBefore(object sender, RoutedEventArgs e) => await InsertClipboardPagesAsync(true);
    private async void InsertClipboardAfter(object sender, RoutedEventArgs e) => await InsertClipboardPagesAsync(false);
    private async Task InsertClipboardPagesAsync(bool before, int? targetPage = null)
    {
        if (ViewModel is not { HasDocument: true, IsBusy: false } vm) return;
        var folder = System.IO.Directory.CreateTempSubdirectory("pdfstudio-paginas-coladas-");
        try
        {
            var data = Clipboard.GetDataObject() ?? throw new InvalidOperationException("Copie uma imagem, um texto ou arquivos antes de colar.");
            var files = CreatePdfWindow.CaptureClipboard(data, folder);
            await vm.InsertPageFilesAsync(files, _services.GetRequiredService<PDFStudio.Core.Merge.IMergePipeline>(), before, targetPage);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Inserir páginas"); }
        finally { folder.Delete(true); }
    }

    private void OpenNamedVersions(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { HasDocument: true, IsBusy: false } vm) new DocumentVersionsWindow(vm) { Owner = this }.ShowDialog();
    }

    private void OpenDigitalIdentity(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var window = new DigitalIdentityWindow(vm.PfxCertificatePath) { Owner = this };
        window.ShowDialog();
        if (window.IdentityPath is { } path) vm.PfxCertificatePath = path;
    }

    private async void PreviewBeforeSigning(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        await vm.WithCurrentRevisionAsync("Conferir documento antes de assinar", async (source, viewer) =>
        {
            int page = vm.SignaturePageInCurrentRevision(viewer);
            if (page < 0) return;
            var window = new AttachmentPreviewWindow("Conferir documento antes de assinar",source,page,inspectBeforeSigning: true) { Owner = this };
            window.ShowDialog();
            await window.Cleanup;
        });
    }

    private void ChooseSignatureAppearance(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var field = vm.UseSelectedSignatureField && vm.CanSignSelectedField ? vm.SelectedFormField : null;
        var box = field?.Bounds ?? new PDFStudio.DocumentModel.ModelBounds(0, 0, 220, 48);
        if (field is null && vm.Viewer is { } viewer && viewer.GetPageModel(viewer.CurrentPage - 1) is { WidthPt: > 0, HeightPt: > 0 } page)
            box = PDFStudio.Core.Signatures.SignatureAppearance.DefaultDisplayBox(page.WidthPt, page.HeightPt);
        var turned = field?.AppearanceRotation is 90 or 270;
        var dialog = new SignatureAppearanceWindow(vm.SignatureStyle, turned ? box.Height : box.Width,
            turned ? box.Width : box.Height, vm.SignatureReason, vm.SignatureLocation, vm.SignatureContact) { Owner = this };
        if (field is not null && box.IsEmpty)
            dialog.PreviewLabel.Text = "O campo selecionado é invisível. Esta prévia mostra o modelo para campos visíveis.";
        if (dialog.ShowDialog() == true) vm.SignatureStyle = dialog.Appearance;
    }

    private async void SignWithWindowsCertificate(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { HasDocument: true, IsBusy: false } vm) return;
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var all = store.Certificates;
            try
            {
                var candidates = new X509Certificate2Collection();
                foreach (var cert in all)
                    if (PDFStudio.Core.Signatures.PdfDigitalSigner.CanSignWith(cert, DateTime.Now))
                        candidates.Add(cert);
                if (candidates.Count == 0) { MessageBox.Show(this, "Nenhum certificado pessoal de assinatura disponível. Se usar cartão ou token, conecte-o e confira o driver.", "Certificado do Windows"); return; }
                var chosen = X509Certificate2UI.SelectFromCollection(candidates, "Assinar PDF", "Escolha o certificado pessoal.",
                    X509SelectionFlag.SingleSelection, new System.Windows.Interop.WindowInteropHelper(this).Handle);
                if (chosen.Count > 0) await vm.SignWithCertificateAsync(chosen[0]);
            }
            finally { foreach (var cert in all) cert.Dispose(); }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Certificado do Windows"); }
    }

    private async void OnCreatePortfolio(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || vm.IsBusy) return;
        var window = new PortfolioWindow(vm.Tabs.Select(t => t.FilePath).OfType<string>()) { Owner = this };
        if (window.ShowDialog() == true && window.CreatedPath is { } path && await vm.OpenInNewTabAsync(path))
            OnBrowsePortfolio(sender, e);
    }

    private async void OnBrowsePortfolio(object sender, RoutedEventArgs e) => await ShowPropertiesAsync(true);

    private async void OpenGeospatialMap(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { CanInteract: true } vm) return;
        string? saved = null;
        void Show(string? source, string? document, int page, int count)
        {
            var window = new GeospatialWindow(source, document, page, count, vm.Tabs.Select(tab => tab.FilePath).OfType<string>()) { Owner = this };
            if (window.ShowDialog() == true) saved = window.SavedPath;
        }
        if (vm.HasDocument) await vm.ViewCurrentRevisionAsync("Mapa geográfico", (source, viewer) =>
            Show(source, viewer.FilePath, viewer.CurrentPage, viewer.PageCount));
        else Show(null, null, 0, 0);
        if (saved is not null) await vm.OpenInNewTabAsync(saved);
    }

    private Task ShowPropertiesAsync(bool members)
    {
        bool blockRisky = ViewModel?.BlockRiskyAttachments ?? true;
        return ViewModel?.ShowDocumentPropertiesAsync(async (path, file) =>
        {
            var properties = new DocumentPropertiesWindow(path, file, null, members, blockRisky) { Owner = this };
            properties.ShowDialog();
            await properties.Completion;
            return properties.ChangedPrintSettings;
        }) ?? Task.CompletedTask;
    }

    private async void OnArrangeObjects(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { Viewer: { } selectedViewer } model) return;
        var selected = PrimaryViewerControl.SelectedLayoutObjectIds();
        await model.EditDrawingLayoutAsync("Mover, alinhar e distribuir objetos", (viewer, preview) =>
        {
            if (viewer == selectedViewer)
                new ArrangeObjectsWindow(viewer, preview.Background, selected) { Owner = this }.ShowDialog();
        });
    }

    private async void OnVectorDrawing(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.EditDrawingLayoutAsync("Editar desenho vetorial", (viewer, preview) =>
            new VectorDrawingWindow(viewer, preview.Geometry, preview.Background) { Owner = this }.ShowDialog());
    }

    private void ChangePageDisplay(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Viewer is { } viewer && sender is FrameworkElement { Tag: string tag } &&
            Enum.TryParse<PDFStudio.UI.Viewing.PdfPageDisplay>(tag, out var display)) viewer.DisplayMode = display;
    }

    private void OrganizePages(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { Viewer: { } viewer, Thumbnails: not null } model || !viewer.CommitPendingText()) return;
        var window = new OrganizePagesWindow(model) { Owner = this, PasteAfter = page => InsertClipboardPagesAsync(false, page) };
        window.Organizer.PageFilesDropped += InsertDroppedFiles;
        window.Organizer.DocumentPagesDropped += InsertDroppedDocumentPages;
        window.Organizer.PrintPagesRequested += OnPrintSelectedThumbnails;
        window.ShowDialog();
    }

    private async void OnPrintLayout(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model)
            await model.ViewCurrentRevisionAsync("Montagem e prévia de impressão", (path, viewer) =>
                new PrintLayoutWindow(path, viewer.FilePath) { Owner = this }.ShowDialog());
    }

    private async void OnPrintSelectedThumbnails(object? sender, IReadOnlyList<int> pages)
    {
        if (ViewModel is { } model)
            await model.ViewCurrentRevisionAsync("Imprimir páginas selecionadas", (path, viewer) =>
                new PrintLayoutWindow(path, viewer.FilePath, pages) { Owner = this }.ShowDialog());
    }

    private async void OnFillFlatForm(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        await model.FillFlatFormAsync((source, viewer, page) =>
        {
            var dialog = new FlatFormWindow(source, viewer, page) { Owner = this };
            return dialog.ShowDialog() == true ? new(dialog.Marks, dialog.Flatten.IsChecked == true) : null;
        });
    }

    private async void OnCopyPageObjects(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        await model.CopyPageObjectsAsync((page, items) =>
        {
            var dialog = new ClipboardObjectsWindow(page, items, null) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Selection : null;
        });
    }

    private async void OnPastePageObjects(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model) return;
        await model.PastePageObjectsAsync((page, bounds, thumbnail) =>
        {
            var dialog = new ClipboardObjectsWindow(page, [], bounds, thumbnail) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Placement : null;
        });
    }

    private async void OnFindReplace(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } model || await model.PrepareTextSearchAsync() is not { } viewer) return;
        new FindReplaceWindow(viewer, model.SearchDefaults) { Owner = this }.ShowDialog();
    }

    private async void OnCustomPrintInspection(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ReviewPrintCorrectionsAsync((path, original, output) =>
        {
            var window = new PrintInspectionWindow(path,original,output) { Owner = this };
            window.ShowDialog();
            return Task.FromResult(window.Accepted);
        });
    }

    private void OnGuidedActions(object sender, RoutedEventArgs e) => new GuidedActionsWindow { Owner = this }.ShowDialog();

    private void OnMakeAccessibleAction(object sender, RoutedEventArgs e) =>
        new GuidedActionsWindow(initialActionName: "Tornar acessível") { Owner = this }.ShowDialog();

    private async void OnUnembedFonts(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Desincorporar fontes", (source, _) =>
            new FontOptimizationWindow(source) { Owner = this }.ShowDialog());
    }

    private async void OnAccessibilityAssistant(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Assistente de acessibilidade", (source, _) =>
            new AccessibilityAssistantWindow(source) { Owner = this }.ShowDialog());
    }

    private async void OnJavaScriptDebugger(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Depurador JavaScript", (source, _) =>
            new JavaScriptDebuggerWindow(source) { Owner = this }.ShowDialog());
    }

    private async void OnEditAllJavaScripts(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Todos os JavaScripts", (source, _) =>
            new AllJavaScriptsWindow(source) { Owner = this }.ShowDialog());
    }

    private async void OnCertificateSecurity(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Segurança por certificado", (source, _) =>
            new CertificateSecurityWindow(source) { Owner = this }.ShowDialog());
    }

    private async void OnArlingtonValidate(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Validação Arlington", (source, _) =>
        {
            var report = PDFStudio.Core.Compliance.ArlingtonPdfValidator.Validate(source);
            string summary = report.IsValid
                ? $"Modelo Arlington: documento válido (PDF {report.PdfVersion}, {report.CheckedObjects} objeto(s) verificado(s))."
                : $"Modelo Arlington: {report.Findings.Count} ocorrência(s) encontrada(s):\n" +
                  string.Join("\n", report.Findings.Take(10).Select(f => $"[{f.RuleId}] {f.ObjectPath}: {f.Message}"));
            MessageBox.Show(this, summary, "Validação Arlington PDF", MessageBoxButton.OK,
                report.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        });
    }

    private void OpenCustomCommandsWindow()
    {
        var window = new CustomCommandsWindow(
            ViewModel?.Viewer?.FilePath,
            onActivateToolSet: set => ApplyCustomToolSet(set))
        {
            Owner = this
        };
        window.ShowDialog();
        if (ViewModel is { } vm) RefreshToolCatalogue(vm);
    }

    private void OnCustomCommands(object sender, RoutedEventArgs e) => OpenCustomCommandsWindow();

    private async void OnEmbeddedSearchIndex(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Índice de pesquisa incorporado", (source, _) =>
            new EmbeddedIndexWindow(source) { Owner = this }.ShowDialog());
    }

    private void OnPreflightDroplets(object sender, RoutedEventArgs e)
    {
        new PreflightDropletWindow { Owner = this }.ShowDialog();
    }

    private async void OnMrcAdaptiveCompression(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Compressão MRC", (source, _) =>
            new MrcCompressionWindow(source) { Owner = this }.ShowDialog());
    }

    private void OnCreateFromWebPage(object sender, RoutedEventArgs e)
    {
        new WebPageToPdfWindow { Owner = this }.ShowDialog();
    }

    private async void OnInsertFromWeb(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            int count = vm.CurrentRevisionPageCount;
            await vm.ViewCurrentRevisionAsync("Inserir páginas da web", (source, _) =>
                new WebPageToPdfWindow(source, count) { Owner = this }.ShowDialog());
        }
    }

    private void OnAiProviderSettings(object sender, RoutedEventArgs e)
    {
        new AiAssistantWindow(ViewModel?.Viewer?.FilePath, initialTabIndex: 0) { Owner = this }.ShowDialog();
    }

    private async void OnAiAltTextSuggestions(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Texto alternativo (IA)", (source, _) =>
            new AiAssistantWindow(source, initialTabIndex: 1) { Owner = this }.ShowDialog());
    }

    private async void OnAiRedactionSuggestions(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Sugestões de tarja (IA)", (source, _) =>
            new AiAssistantWindow(source, initialTabIndex: 2) { Owner = this }.ShowDialog());
    }

    private async void OnEInvoicePdfA3(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("NF-e PDF/A-3", (source, _) =>
            new PrepressAndStandardsExtrasWindow(source, initialTabIndex: 0) { Owner = this }.ShowDialog());
    }

    private async void OnPreflightAuditAndExtras(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Auditoria e UR3", (source, _) =>
            new PrepressAndStandardsExtrasWindow(source, initialTabIndex: 0) { Owner = this }.ShowDialog());
    }

    private async void OnPageTemplatesAndCurves(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Modelos e curvas", (source, _) =>
            new PrepressAndStandardsExtrasWindow(source, initialTabIndex: 1) { Owner = this }.ShowDialog());
    }

    private async void OnJobOptionsAndJdf(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("JobOptions e JDF", (source, _) =>
            new PrepressAndStandardsExtrasWindow(source, initialTabIndex: 2) { Owner = this }.ShowDialog());
    }

    private async void OnSecurityEnvelopeAndMip(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Envelope e MIP", (source, _) =>
            new DocumentStudioToolsWindow(source, initialTabIndex: 0) { Owner = this }.ShowDialog());
    }

    private async void OnPdfX5AndContracts(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("PDF/X-5 e Contratos", (source, _) =>
            new DocumentStudioToolsWindow(source, initialTabIndex: 1) { Owner = this }.ShowDialog());
    }

    private async void OnNaturalEditAndTranslate(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Edição e Tradução", (source, _) =>
            new DocumentStudioToolsWindow(source, initialTabIndex: 2) { Owner = this }.ShowDialog());
    }

    private async void OnChartsDeckPodcast(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Gráficos, Slides e Áudio", (source, _) =>
            new DocumentStudioToolsWindow(source, initialTabIndex: 3) { Owner = this }.ShowDialog());
    }

    private async void OnMultimediaAndSound(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Áudio, RichMedia e Mídia Legada", (source, _) =>
            new MultimediaAnd3DStudioWindow(source, initialTabIndex: 0) { Owner = this }.ShowDialog());
    }

    private async void OnModel3DAndTree(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Modelos 3D e Árvore de Modelo", (source, _) =>
            new MultimediaAnd3DStudioWindow(source, initialTabIndex: 1) { Owner = this }.ShowDialog());
    }

    private void OnVirtualPdfPrinter(object sender, RoutedEventArgs e)
    {
        new MultimediaAnd3DStudioWindow(initialTabIndex: 2) { Owner = this }.ShowDialog();
    }

    private async void OnOutputPreview(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Prévia de saída", (path, viewer) =>
            new OutputPreviewWindow(path, viewer.CurrentPage) { Owner = this }.ShowDialog());
    }

    private async void OpenSpreadsheetSplit(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.WithCurrentRevisionAsync("Dividir em quatro painéis", async (source, viewer) =>
        {
            using var document = await Task.Run(() => new PDFStudio.Rendering.PdfiumDocumentService().Open(source));
            var window = new SpreadsheetSplitWindow(document, viewer.CurrentPage) { Owner = this };
            window.ShowDialog();
            await window.Completion;
        });
    }

    private async void OnAccessibleReading(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ViewCurrentRevisionAsync("Leitura de texto", (path, viewer) =>
            new ReadingWindow(path,viewer.CurrentPage,vm.History) { Owner = this }.ShowDialog());
    }

    private void CheckFileAccessibility(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Title = "Verificar acessibilidade", Filter = "Arquivo PDF|*.pdf" };
        if (picker.ShowDialog(this) == true) new FileAccessibilityWindow(picker.FileName) { Owner = this }.ShowDialog();
    }

    private async void TagSelectedText(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem { Tag: string role } && ViewModel is { } vm) await vm.TagSelectedTextAsync(role);
    }

    private async void OnTaggedPdf(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        string? saved = null;
        await vm.ViewCurrentRevisionAsync("Acessibilidade e ordem de leitura", (path, viewer) =>
        {
            var window = new TaggedPdfWindow(path, viewer.FilePath, vm.Tabs.Select(t => t.FilePath).OfType<string>()) { Owner = this };
            if (window.ShowDialog() == true) saved = window.SavedPath;
        });
        if (saved is not null) await vm.OpenInNewTabAsync(saved);
    }

    private async void OnAreaRedaction(object sender, RoutedEventArgs e) => await OpenRedactionAsync(false);
    private async void OnTextRedaction(object sender, RoutedEventArgs e) => await OpenRedactionAsync(true);

    private async Task OpenRedactionAsync(bool search)
    {
        if (ViewModel is not { } vm) return;
        string? saved = null;
        await vm.ViewCurrentRevisionAsync("Tarjar áreas", (path, viewer) =>
        {
            var window = new AreaRedactionWindow(path, viewer.FilePath, viewer.CurrentPage - 1, vm.Tabs.Select(t => t.FilePath).OfType<string>(), vm.RecognizePublishedPixels) { Owner = this };
            if (search) window.OpenSearch();
            if (window.ShowDialog() == true) saved = window.SavedPath;
        });
        if (saved is not null) await vm.OpenInNewTabAsync(saved);
    }

    private async void OnPdfCraftClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        await vm.EditInPdfCraftAsync((source, document) =>
        {
            var window = new PdfCraftWindow(source, vm.Tabs.Select(t => t.FilePath).OfType<string>(),
                documentPath: document) { Owner = this };
            window.ShowDialog();
            return window.SavedPdf;
        });
    }

    private async void OnPdfCraftDesktop(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        await vm.EditInPdfCraftAsync((source, document) =>
        {
            var executable = PdfCraftDesktopWindow.FindDesktop();
            string? copy = null;
            if (source is not null)
            {
                var picker = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Salvar a cópia que será editada no PdfCraft desktop", Filter = "Documento PDF|*.pdf",
                    DefaultExt = ".pdf", AddExtension = true, InitialDirectory = System.IO.Path.GetDirectoryName(document),
                    FileName = System.IO.Path.GetFileNameWithoutExtension(document) + "-edicao.pdf"
                };
                if (picker.ShowDialog(this) != true) return null;
                copy = picker.FileName;
                PdfCraftDesktopWindow.PrepareWorkingCopy(source, copy, vm.Tabs.Select(tab => tab.FilePath).OfType<string>());
            }
            var window = new PdfCraftDesktopWindow(executable, copy) { Owner = this };
            window.ShowDialog();
            return window.ResultPath;
        });
    }

    private void OnCapabilitiesClick(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "Editar texto\nEm Editar PDF, clique duas vezes no texto para digitar. Use Aplicar e mover para escolher a nova posição com um clique nesta ou em outra página. Também é possível arrastar o texto na página.\n\n" +
        "Salvar\nUse Ctrl+S para gravar as alterações ou Arquivo → Salvar como para escolher outra cópia.\n\n" +
        "Encontrar uma ferramenta\nPressione Ctrl+K e digite parte do nome, como “recortar” ou “tarja”. O botão PdfCraft abre o editor incluído com uma cópia do documento atual.",
        "Editar e salvar PDFs", MessageBoxButton.OK, MessageBoxImage.Information);

    internal string? SelectedCommentText(object source, string? fallback)
    {
        if (PageComments.SelectedItems.Count < 2) return fallback;
        if (source != PageComments && (source is not DependencyObject target ||
            PageComments.ContainerFromElement(target) is not System.Windows.Controls.ListBoxItem { IsSelected: true })) return fallback;
        var selected = PageComments.SelectedItems.Cast<PDFStudio.DocumentModel.PdfAnnotationItem>().ToHashSet();
        return string.Join(Environment.NewLine, PageComments.Items.Cast<PDFStudio.DocumentModel.PdfAnnotationItem>()
            .Where(selected.Contains).Select(item => item.Text).Where(value => value.Length > 0));
    }

    private void EditComment(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PDFStudio.DocumentModel.PdfAnnotationItem item } ||
            ViewModel?.Viewer is not { } viewer || !item.CanEditComment) return;
        var window = new CommentTextWindow(item) { Owner = this };
        PDFStudio.UI.Viewing.SpellingReview.SetPreferences(window, PDFStudio.UI.Viewing.SpellingReview.GetPreferences(this));
        if (window.ShowDialog() == true) viewer.EditCommentText(item, window.Comment, window.AuthorBox.Text, window.SubjectBox.Text);
    }

    private void ToggleCommentPopup(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PDFStudio.DocumentModel.PdfAnnotationItem item } ||
            ViewModel?.Viewer is not { } viewer) return;
        viewer.GoToPage(item.PageNumber);
        viewer.ToggleCommentPopup(item);
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnFormChoiceChanged(object? sender, (PDFStudio.DocumentModel.PdfFormField Field, IReadOnlyList<int> Indices) e)
    {
        if (ViewModel?.SelectedFormField == e.Field)
            ViewModel.Viewer?.UpdateFormField(e.Field, "", false, choiceIndices: e.Indices);
    }

    private void OnFormEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt &&
            FormValueEditor.IsKeyboardFocusWithin && PreviousAnswers.Items.Count > 0)
        {
            e.Handled = PreviousAnswers.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            return;
        }
        if (e.Key != Key.Tab || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift) ||
            ViewModel?.SelectedFormField is not { } current) return;
        if (ViewModel.Viewer?.NavigateFormFields(Keyboard.Modifiers == ModifierKeys.Shift, current) != true) return;
        e.Handled = true;
        OnFocusFormValueRequested(this, EventArgs.Empty);
    }

    private void OnAddBarcodeField(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) model.AddBarcodeField((page, anchor, fields, name) =>
        {
            var dialog = new BarcodeFieldWindow(page, anchor, fields, name) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        });
    }

    private void UsePreviousFormAnswer(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: string answer } ||
            ViewModel is not { } vm || !vm.MatchingFormAnswers.Contains(answer)) return;
        vm.FormFieldEditValue = answer;
        FormValueEditor.Focus();
        FormValueEditor.CaretIndex = FormValueEditor.Text.Length;
    }

    private void ManageFormAnswers(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { History: { } history } vm) return;
        new FormAnswerHistoryWindow(history) { Owner = this }.ShowDialog();
        vm.LoadFieldSuggestions();
    }

    private void EditRichAnswer(object sender, RoutedEventArgs e) => RichFieldWindow.EditSelectedField(this, ViewModel);

    private void EditChoiceCopy(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedFormField: { CanConfigureChoiceCopy: true } field, Viewer: { } viewer } vm) return;
        var dialog = new ChoiceCopyWindow(field, vm.FormFields) { Owner = this };
        if (dialog.ShowDialog() == true) viewer.SetChoiceCopy(field, dialog.Rule);
    }

    private void EditSignatureLock(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { SelectedFormField: { CanConfigureSignatureLock: true } field, Viewer: { } viewer } vm) return;
        var dialog = new SignatureFieldLockWindow(field, vm.FormFields) { Owner = this };
        if (dialog.ShowDialog() == true) viewer.SetSignatureFieldLock(field, dialog.Rule);
    }

    private async void OnFormActionClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { SelectedFormField: { } field } vm) await vm.ActivateFormButtonAsync(field);
    }

    private void CreateFormAction(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || NewButtonAction.SelectedItem is not System.Windows.Controls.ComboBoxItem { Tag: string action }) return;
        var names = action is "HideFields" or "ShowFields"
            ? VisibilityFields.SelectedItems.Cast<PDFStudio.DocumentModel.PdfFormField>().Select(field => field.Name).Distinct().ToArray()
            : null;
        vm.AddFormButton(action, names);
    }

    private void OnFormDatePicked(object? sender, string value)
    {
        if (ViewModel is { } vm && sender is FrameworkElement element && element.DataContext == vm.SelectedFormField)
            vm.FormFieldEditValue = value;
    }

    private async void OnDuplicateFormField(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.DuplicateFormFieldAsync((page, count, fields) =>
        {
            var dialog = new DuplicateFieldWindow(page, count, fields, vm.SelectedFormField?.DisplayName) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        });
    }

    private async void OnCreateFieldGrid(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.CreateFieldGridAsync((page, fields, matrix, area) =>
        {
            var dialog = new FormFieldGridWindow(page, fields, vm.SelectedFormField?.DisplayName, matrix, area) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        });
    }

    private async void OnTryForm(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
            await vm.PreviewFormAsync(trial => new FormPreviewWindow(trial) { Owner = this }.ShowDialog());
    }

    private async void OnArrangeFormFields(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ArrangeFormFieldsAsync((page, fields) =>
        {
            var dialog = new FormFieldLayoutWindow(page, fields) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        });
    }

    private void OnFocusFormValueRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (ViewModel?.SelectedFormField is not { } field) return;
            if (field.IsActionButton) FormActionButton.Focus();
            else if (field.IsToggle) FormToggleEditor.Focus();
            else if (field.IsPassword && PasswordEditor.Content is System.Windows.Controls.PasswordBox password) password.Focus();
            else if (field.IsChoice && !field.IsEditableChoice) ChoiceEditor.FocusOptions();
            else { FormValueEditor.Focus(); FormValueEditor.SelectAll(); }
        });

    private void OnFocusSearchRequested(object? sender, EventArgs e)
    {
        if (ViewModel is { HasDocument: true, IsDocumentViewActive: false } vm)
        {
            vm.ShowDocumentViewCommand.Execute(null);
            UpdateLayout();
        }
        var box = ViewModel?.IsProtectedView == true
            ? ProtectedSearch
            : ViewModel?.IsArchiveReadOnly == true ? ArchiveSearch : SearchBox;
        box.Focus();
        box.SelectAll();
    }

    private async void EnableArchiveEditingClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.EnableArchiveEditingAsync();
    }

    private async void EnableProtectedViewClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.EnableProtectedViewAsync(trustParentFolder: false);
    }

    private async void TrustProtectedViewFolderClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.EnableProtectedViewAsync(trustParentFolder: true);
    }

    private async void ValidateArchiveClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) await model.ValidateDeclaredArchiveAsync();
    }

    private void ChooseOutputIcc(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Title = "Perfil ICC de saída", Filter = "Perfil ICC|*.icc;*.icm" };
        if (ViewModel is { } model && picker.ShowDialog(this) == true) model.OutputProfilePath = picker.FileName;
    }

    /// <summary>Item de menu: abre o painel de pre-processamento (T7).</summary>
    private async void OnOpenPreprocessClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.ConfigureOcrPreprocessingAsync((source, profile) =>
        {
            var window = new ImagePreprocessWindow(source, profile) { Owner = this };
            return window.ShowDialog() == true ? window.ViewModel.SelectedProfile?.Value : null;
        });
    }

    /// <summary>
    /// S16: abre a janela CRIAR PDF. E transient no DI — cada abertura recebe um
    /// <c>CreatePdfViewModel</c> fresco; fechar a janela o descarta (OnClosed).
    /// </summary>
    private void OnOpenCreatePdfRequested(object? sender, EventArgs e)
    {
        var window = _services.GetRequiredService<CreatePdfWindow>();
        window.Owner = this;
        window.ShowDialog();
    }

    /// <summary>
    /// S26: abre a janela de processamento em lote. Também transient no DI —
    /// cada abertura recebe um <c>BatchViewModel</c> fresco, e fechar a janela
    /// cancela o lote em andamento (OnClosed).
    /// </summary>
    private void OnOpenBatchRequested(object? sender, EventArgs e)
    {
        var window = _services.GetRequiredService<BatchWindow>();
        window.Owner = this;
        window.ShowDialog();
    }

    /// <summary>
    /// S24: abre o diálogo de compressão do documento que está aberto.
    /// </summary>
    /// <remarks>
    /// Ao contrário das outras janelas, esta precisa do <b>alvo</b>: o caminho do
    /// arquivo e o modelo analisado. O alvo chega por método (e não pelo
    /// construtor) porque a janela é resolvida pelo DI, e o documento só existe
    /// depois. Sem alvo não há o que abrir — o <c>CanExecute</c> do comando já
    /// barra o caso, e o teste aqui é a rede de segurança.
    /// </remarks>
    private async void OnOpenCompressionRequested(object? sender, EventArgs e)
    {
        if (ViewModel is { } model) await model.WithCompressionRevisionAsync(async (source, displayPath, pages) =>
        {
            var window = _services.GetRequiredService<CompressionWindow>();
            window.Inicializar(source, displayPath, pages);
            window.Owner = this;
            window.ShowDialog();
            await window.ViewModel.Completion;
        });
    }

    private async void OnOpenSplitRequested(object? sender, EventArgs e)
    {
        var window = _services.GetRequiredService<SplitWindow>();
        window.Owner = this;
        if (ViewModel is { Viewer: not null } vm)
            await vm.ViewCurrentRevisionAsync("Dividir PDF", (path, viewer) =>
            {
                window.Inicializar(path, viewer.FilePath);
                window.ShowDialog();
            });
        else { window.Inicializar(null); window.ShowDialog(); }
    }

    private async void OnOpenProtectPdfRequested(object? sender, bool protectMode)
    {
        var window = _services.GetRequiredService<ProtectPdfWindow>();
        window.Owner = this;
        if (protectMode && ViewModel is { Viewer: not null } vm)
            await vm.ViewCurrentRevisionAsync("Proteger PDF", (path, viewer) =>
            {
                window.Inicializar(viewer.FilePath, currentRevisionPath: path);
                window.ShowDialog();
            });
        else
        {
            window.Inicializar(ViewModel?.Viewer?.FilePath, protectMode, ViewModel?.HasUnsavedEdits == true);
            window.ShowDialog();
        }
    }

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeApproved || ViewModel is null) return;
        e.Cancel = true;
        if (CommentPlacementHost.Content is CommentPlacementPanel panel)
        {
            _closeAfterCommentPlacement=true;
            panel.Finish();
            return;
        }
        if (_closePending || ViewModel.IsBusy) return;
        _closePending = true;
        try
        {
            var selected = ViewModel.ActiveTab;
            if (await ViewModel.ConfirmWindowCloseAsync())
            {
                ViewModel.RememberOpenTabs(selected?.FilePath);
                await ViewModel.DisposeAsync();
                _closeApproved = true;
                // Even a completed confirmation task must let OnClosing return first.
                _ = Dispatcher.BeginInvoke(new Action(Close));
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha ao encerrar a janela principal.");
            MessageBox.Show(this, $"Não foi possível concluir o encerramento:\n{ex.Message}",
                "FolioForge", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _closePending = false; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _slideTimer?.Stop();
        if (ViewModel is not null)
        {
            ViewModel.FocusSearchRequested -= OnFocusSearchRequested;
            ViewModel.BookmarkLinkRequested -= OpenExternalLink;
            ViewModel.BookmarkFileRequested -= OpenBookmarkFile;
            ViewModel.FocusFormValueRequested -= OnFocusFormValueRequested;
            ViewModel.OpenCreatePdfRequested -= OnOpenCreatePdfRequested;
            ViewModel.OpenBatchRequested -= OnOpenBatchRequested;
            ViewModel.OpenCompressionRequested -= OnOpenCompressionRequested;
            ViewModel.OpenSplitRequested -= OnOpenSplitRequested;
            ViewModel.OpenProtectPdfRequested -= OnOpenProtectPdfRequested;
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.ComparisonReady -= OnComparisonReady;
            ViewModel.SetWindowTools();
        }

        ViewModel?.Dispose();
        if (Application.Current?.MainWindow == this && Application.Current.Windows.OfType<MainWindow>()
            .FirstOrDefault(window => window != this && window.IsVisible) is { } remaining)
            Application.Current.MainWindow = remaining;
        base.OnClosed(e);
    }
}
