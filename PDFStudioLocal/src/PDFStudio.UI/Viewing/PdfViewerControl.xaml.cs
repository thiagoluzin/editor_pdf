using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.ComponentModel;
using System.Text;
using PDFStudio.DocumentModel;
using PDFStudio.Analysis;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Controle de visualizacao: rolagem contínua de paginas com render sob demanda.
/// </summary>
/// <remarks>
/// Nao ha logica de negocio aqui, so a ponte entre o que o usuario faz (rolar,
/// redimensionar, Ctrl+roda) e o <see cref="PdfViewerViewModel"/>.
/// </remarks>
public partial class PdfViewerControl : UserControl
{
    private void RetryFailedPage(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PdfPageViewModel page }) ViewModel?.RetryPage(page.PageIndex);
    }

    public bool SelectToolByKey(Key key, object origin)
    {
        if (origin != PageList || ViewModel is not { TextDraft: null } viewer || Mouse.Captured is not null ||
            key is not (Key.H or Key.V or Key.E or Key.Z)) return false;
        CancelInkEraser();
        DismissAnnotationTools();
        CancelAreaZoom();
        viewer.IsInsertMode = false;
        viewer.IsImageInsertMode = false;
        viewer.IsEditMode = key == Key.E;
        viewer.UseHandTool = key == Key.H;
        if (key == Key.Z) ArmAreaZoom();
        return true;
    }

    public PdfViewerControl() : this(TextEditorLayoutStore.Default) { }

    private readonly TextEditorLayoutStore _editorLayout;
    internal PdfViewerControl(TextEditorLayoutStore editorLayout)
    {
        _editorLayout = editorLayout;
        InitializeComponent();
        _dragScroll = new DispatcherTimer(TimeSpan.FromMilliseconds(45), DispatcherPriority.Input,
            (_, _) => ScrollWhileDragging(), Dispatcher);
        _dragScroll.Stop();
        DraftHost.AddHandler(Thumb.DragDeltaEvent, new DragDeltaEventHandler(OnDraftDrag));
        DraftHost.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            if (!e.Canceled && e.OriginalSource is Thumb { Name: "SizeGrip" } && _preferredDraftSize is { } size)
                _editorLayout.WriteSize(false, size);
        }));
        PageList.LostMouseCapture += (_, _) =>
        {
            if (_commentGesture!=null && Mouse.Captured!=PageList) FinishPageComment(false);
            if (_inkGesture != null && Mouse.Captured != PageList) EndInkErase(false);
            if (_scanDrag != null && Mouse.Captured != PageList) EndScanDrag();
            if (_objectDragStart.HasValue && Mouse.Captured != PageList) FinishObjectGroup(false);
            if (_zoomImage is not null && Mouse.Captured != PageList) CancelAreaZoom();
            if (_guideDrag is not null && Mouse.Captured != PageList) CancelGuideDrag();
            if (_panOrigin is not null && Mouse.Captured != PageList) { _panOrigin = null; _linkPress = null; }
            if (Mouse.Captured != PageList) CancelTextDrag();
        };
        Loaded += OnLoaded;
        PageList.MouseLeave += (_, _) => { CoordinateBadge.Visibility = Visibility.Collapsed; HideLoupe(); ViewModel?.ClearHover(); };
        Unloaded += OnUnloaded;
        _readingScroll.Tick += AdvanceReadingScroll;
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) { StopAutomaticScroll(); CancelTextPlacement(); } };
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
        DraftLayer.SizeChanged += (_, _) => PositionDraft();
    }

    private PdfViewerViewModel? ViewModel => DataContext as PdfViewerViewModel;
    private PdfViewerViewModel? _attachedViewModel;
    private PdfFormField? _announcedField;
    private bool _textPressActive;
    private Point _moveStart;
    private Point _dragPointer;
    private double _grabZoom;
    private Point GrabAtZoom(double zoom) => new(_moveStart.X * zoom / _grabZoom, _moveStart.Y * zoom / _grabZoom);
    private int _dragSourcePage;
    private readonly DispatcherTimer _dragScroll;
    private long _edgeSince;
    private int _edgeDirection;
    private Point? _panOrigin;
    private Vector _panOffsets;
    private (PdfViewerViewModel Viewer, int Page, Point Press, Point Fraction)? _linkPress;
    private bool _moving;
    private bool _editOnClick;

    private ScrollViewer? ScrollViewer
    {
        get
        {
            if (VisualTreeHelper.GetChildrenCount(PageList) == 0)
            {
                return null;
            }

            // Template do ListBox: Border -> ScrollViewer -> ItemsPresenter.
            return (VisualTreeHelper.GetChild(PageList, 0) as Decorator)?.Child as ScrollViewer;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(ViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopDragScroll();
        AttachViewModel(null);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // The shell is loaded before a PDF is opened. Loaded alone cannot wire
        // navigation, and a document switch must detach the previous session.
        if (IsLoaded) AttachViewModel(ViewModel);
    }

    private void AttachViewModel(PdfViewerViewModel? model)
    {
        if (ReferenceEquals(_attachedViewModel, model)) return;
        DismissAnnotationTools();
        CancelInkEraser();
        CancelTextDrag();
        CancelTextPlacement();
        EndScanDrag();
        ClearObjectGroup();
        StopAutomaticScroll();
        EndHandPan();
        _linkPress = null;
        _overview?.Close();
        HideLoupe();
        CancelAreaZoom();
        CancelGuideDrag();
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.ScrollToOffsetRequested -= OnScrollToOffsetRequested;
            _attachedViewModel.ScrollToHorizontalOffsetRequested -= OnHorizontalOffsetRequested;
            _attachedViewModel.PropertyChanged -= OnDraftChanged;
        }
        _attachedViewModel = model;
        WatchFormFocus(model?.FocusedFormField);
        RemoveDraftPanel();
        if (model is null) return;
        var initialPage = model.CurrentPage - 1;
        var initialNavigation = model.PageNavigationSerial;
        model.DpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        model.ScrollToOffsetRequested += OnScrollToOffsetRequested;
        model.ScrollToHorizontalOffsetRequested += OnHorizontalOffsetRequested;
        model.PropertyChanged += OnDraftChanged;
        if (model.TextDraft is not null) QueueDraftPanel();
        ReportViewport();
        // Fitting the new document and hiding the empty-document panels can
        // change the viewport twice. Restore its requested page after layout,
        // rather than leaving the first page scrolled into its middle.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (IsLoaded && ReferenceEquals(_attachedViewModel, model) && model.PageNavigationSerial == initialNavigation)
                model.ScrollToPage(initialPage);
        }));
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ReportViewport();
        PositionDraft();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // ViewportWidth/Height podem vir zerados durante o primeiro layout.
        ReportViewport(e.ViewportWidth, e.ViewportHeight);
        PositionDraft();
        if (_textPressActive && _moving) RefreshTextDragPreview();
        if (ViewModel?.ShowLoupe == true && PageList.IsMouseOver) QueueLoupe(Mouse.GetPosition(this));
    }

    private void OnScrollToOffsetRequested(object? sender, double offset)
    {
        if (!ReferenceEquals(sender, _attachedViewModel)) return;
        ScrollViewer?.ScrollToVerticalOffset(offset);
    }

    private void OnHorizontalOffsetRequested(object? sender, double offset)
    {
        if (ReferenceEquals(sender, _attachedViewModel)) ScrollViewer?.ScrollToHorizontalOffset(offset);
    }

    // ------------------------------------------------- S06: selecao de texto ----
    //
    // O hit-test acontece no nivel da lista porque as paginas sao virtualizadas:
    // nao existe um controle por pagina para receber o evento. O que se faz e
    // olhar de quem partiu o clique — o Image do item, cujo DataContext e o
    // PdfPageViewModel — e medir a posicao local dentro dele.

    /// <summary>
    /// Localiza (pagina, ponto-na-pagina) a partir de um evento de mouse.
    /// </summary>
    private static (PdfPageViewModel Page, Point Position)? HitTest(MouseEventArgs e)
    {
        // Os retangulos de destaque tem IsHitTestVisible falso, entao o que
        // sobra na frente do cursor e o proprio Image da pagina.
        if (e.OriginalSource is not Image image || image.DataContext is not PdfPageViewModel page)
        {
            return null;
        }

        return (page, e.GetPosition(image));
    }

    private void OnPageCommentMenu(object sender, MouseButtonEventArgs e)
    {
        if (HitTest(e) is not { } hit || CommentMenuAt(hit.Page.PageIndex, hit.Position) is not { } menu) return;
        menu.IsOpen = true;
        e.Handled = true;
    }

    public event EventHandler<PdfAnnotationItem>? CommentPropertiesRequested;
    internal ContextMenu? CommentMenuAt(int pageIndex, Point point)
    {
        if (ViewModel?.CommentAt(pageIndex, point.X, point.Y, requireText: false) is not { } item) return null;
        var menu = string.IsNullOrWhiteSpace(item.Text) ? new ContextMenu { PlacementTarget = this } : CommentTextClipboard.MenuFor(this, item.Text);
        if (PdfViewerViewModel.SupportsCommentPopup(item))
        {
            var open = ViewModel.IsCommentPopupOpen(item);
            var togglePopup = new MenuItem { Header = open ? "Fechar janela do comentário" : "Abrir janela do comentário" };
            togglePopup.Click += (_, _) => ViewModel?.ToggleCommentPopup(item);
            menu.Items.Add(togglePopup);
        }
        if (CommentPropertiesRequested != null && !ViewModel.IsRestrictedReadOnly && Core.Annotations.CommentAppearance.Editable(item))
        {
            var properties = new MenuItem { Header = "Aparência do comentário…" };
            properties.Click += (_, _) => CommentPropertiesRequested?.Invoke(this, item);
            menu.Items.Add(properties);
        }
        return menu.Items.Count == 0 ? null : menu;
    }

    private async void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsAutoScrolling) StopAutomaticScroll();
        _linkPress = null;
        var hit = HitTest(e);
        if (hit is null || ViewModel is null)
        {
            return;
        }
        if (_textToPlace != null)
        {
            e.Handled = true;
            await PlaceDraftTextAsync(hit.Value.Page.PageIndex, hit.Value.Position);
            return;
        }

        // Foco no viewer: e o que faz o Tab chegar aqui e nao no painel de
        // propriedades (armadilha nº 4). O Tab e tratado no PreviewKeyDown
        // DESTE controle; nao ha KeyBinding global para Tab.
        ViewModel.FocusDisplayedPage(hit.Value.Page.PageIndex);
        PageList.Focus();
        if (_armedComment!=null && e.OriginalSource is Image commentImage)
        {
            if (BeginPageComment(commentImage,hit.Value.Position) && !Mouse.Capture(PageList,CaptureMode.SubTree)) FinishPageComment(false);
            e.Handled=true;
            return;
        }
        if (_inkEraserArmed && e.OriginalSource is Image inkImage)
        {
            if (BeginInkErase(inkImage, hit.Value.Position) && !Mouse.Capture(PageList, CaptureMode.SubTree)) EndInkErase(false);
            e.Handled = true;
            return;
        }
        if (_areaZoomArmed && e.OriginalSource is Image zoomPage)
        {
            BeginAreaZoom(zoomPage, hit.Value.Position);
            if (!Mouse.Capture(PageList, CaptureMode.SubTree)) CancelAreaZoom();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && SelectPageComment(hit.Value.Page.PageIndex, hit.Value.Position))
        {
            e.Handled = true;
            return;
        }
        if (e.OriginalSource is Image guidePage && BeginGuideDrag(guidePage, hit.Value.Position, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
        {
            if (!Mouse.Capture(PageList, CaptureMode.SubTree)) CancelGuideDrag();
            e.Handled = true;
            return;
        }

        // Modo "inserir texto novo" (S11d): o ARRASTO define a caixa do bloco.
        //
        // Testado ANTES do modo edicao de proposito: os dois usam o botao
        // esquerdo, mas o gesto e outro (arrastar cria, clicar seleciona). Com o
        // modo edicao respondendo primeiro, o clique selecionaria o texto que
        // estiver embaixo da caixa nova e o arrasto nunca comecaria.
        if (ViewModel.CanInsertText)
        {
            if (ViewModel.BeginInsertDrag(
                    hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y))
            {
                Mouse.Capture(PageList, CaptureMode.SubTree);
                e.Handled = true;
            }

            return;
        }

        // Modo "inserir imagem" (S14d): mesmo desenho do "inserir texto" — o
        // arrasto define a caixa e o dialogo de arquivo vem no botao solto.
        //
        // A ordem entre os dois blocos de insercao NAO e o que decide quem
        // responde: os dois modos sao mutuamente exclusivos (armar um desarma o
        // outro, no view model), entao no maximo um dos dois `Can*` e verdadeiro.
        if (ViewModel.CanInsertImage)
        {
            if (ViewModel.BeginImageInsertDrag(
                    hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y))
            {
                Mouse.Capture(PageList, CaptureMode.SubTree);
                e.Handled = true;
            }

            return;
        }

        // Modo "Editar PDF": o clique seleciona um objeto, nao um trecho de
        // texto. Sem objeto sob o cursor, limpa a selecao (armadilha nº 12).
        if (ViewModel.IsEditMode && ViewModel.CanInspectObjects)
        {
            var hitObj = ViewModel.HitTestPageObject(hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y);
            if (_objectGroup == null && hitObj.Text is not { IsInvisible: false } && Keyboard.Modifiers == ModifierKeys.None &&
                e.OriginalSource is Image scan && PressScannedLine(scan, hit.Value.Position, e.ClickCount))
            {
                if (_scanDrag != null && !Mouse.Capture(PageList, CaptureMode.SubTree)) EndScanDrag();
                e.Handled = true;
                return;
            }
            if (e.OriginalSource is Image groupPage && PickObjectGroup(groupPage, hit.Value.Position,
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Control)))
            {
                if (_objectDragStart.HasValue && !Mouse.Capture(PageList, CaptureMode.SubTree)) FinishObjectGroup(false);
                e.Handled = true;
                return;
            }
            // Duplo clique ou clique no objeto de texto ja selecionado abre a edicao no lugar.
            var alreadySelectedText = hitObj.Text is not null &&
                string.Equals(hitObj.Text.Id, ViewModel.SelectedObjectId, StringComparison.Ordinal);
            if ((e.ClickCount >= 2 || (alreadySelectedText && hitObj.Text?.CanMove != true)) &&
                ViewModel.BeginInlineEdit(
                    hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y) is not null)
            {
                e.Handled = true;
                return;
            }

            if (hitObj.Text is { CanMove: true } && e.OriginalSource is Image pageImage)
            {
                BeginTextDrag(pageImage, hit.Value.Page.PageIndex, hit.Value.Position, alreadySelectedText);
                if (!Mouse.Capture(PageList, CaptureMode.SubTree)) CancelTextDrag();
                e.Handled = true;
                return;
            }

            ViewModel.ClearSelection();

            // S14c: o clique escolhe o objeto pelo picker mesclado — texto ou
            // imagem, quem estiver desenhado por cima — e, quando e imagem, ja
            // arma o gesto (mover, ou redimensionar pela alca). Quem sabe a
            // geometria e o view model; aqui so se captura o mouse.
            if (ViewModel.BeginObjectGesture(
                    hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y))
            {
                Mouse.Capture(PageList, CaptureMode.SubTree);
            }

            e.Handled = true;
            return;
        }

        // Clicar fora de uma selecao comeca outra; nao ha por que manter a
        // anterior e confundir o Ctrl+C.
        var columnSelection = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        if (!columnSelection && ViewModel.InvokeFormFieldAt(hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y))
        {
            e.Handled = true;
            return;
        }
        if (!columnSelection && e.ClickCount == 1 && !ViewModel.IsEditMode && hit.Value.Page.Width > 0 && hit.Value.Page.Height > 0)
            _linkPress = (ViewModel, hit.Value.Page.PageIndex, e.GetPosition(this),
                new Point(hit.Value.Position.X / hit.Value.Page.Width, hit.Value.Position.Y / hit.Value.Page.Height));
        if (!columnSelection && ViewModel.UseHandTool)
        {
            if (BeginHandPan(e.GetPosition(this)) && !Mouse.Capture(PageList, CaptureMode.SubTree)) EndHandPan();
            e.Handled = true;
            return;
        }
        ViewModel.BeginSelection(hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y, columnSelection);

        // Captura para continuar recebendo os movimentos mesmo quando o cursor
        // sai de cima da pagina (arrastar para baixo alem da borda).
        Mouse.Capture(PageList, CaptureMode.SubTree);
        e.Handled = true;
    }

    internal bool BeginHandPan(Point point)
    {
        if (ViewModel?.UseHandTool != true || ScrollViewer is not { } scroll) return false;
        _panOrigin = point;
        _panOffsets = new Vector(scroll.HorizontalOffset, scroll.VerticalOffset);
        return true;
    }

    internal void UpdateHandPan(Point point)
    {
        if (_panOrigin is not { } origin || ScrollViewer is not { } scroll) return;
        var distance = point - origin;
        scroll.ScrollToHorizontalOffset(_panOffsets.X - distance.X);
        scroll.ScrollToVerticalOffset(_panOffsets.Y - distance.Y);
    }

    internal void EndHandPan()
    {
        if (!_panOrigin.HasValue) return;
        _panOrigin = null;
        if (Mouse.Captured == PageList) PageList.ReleaseMouseCapture();
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_commentImage is { } commentImage) { PreviewPageComment(e.GetPosition(commentImage)); e.Handled=true; return; }
        if (_inkImage is { } inkImage) { SweepInk(e.GetPosition(inkImage)); e.Handled = true; return; }
        if (_scanDrag is { } scan)
        {
            UpdateScanDrag(e.GetPosition(scan.Image));
            e.Handled = true;
            return;
        }
        if (_objectDragStart.HasValue && _objectGroup is { } group)
        {
            PreviewObjectGroup(e.GetPosition(group.PageImage));
            e.Handled = true;
            return;
        }
        if (_zoomImage is { } zoomPage)
        {
            if (_dynamicZoom) QueueDragZoom(e.GetPosition(this));
            else DrawAreaZoom(e.GetPosition(zoomPage));
            e.Handled = true;
            return;
        }
        if (_guideDrag is { } guide)
        {
            PositionGuide(e.GetPosition(guide.Image));
            e.Handled = true;
            return;
        }
        if (ViewModel?.ShowLoupe == true) QueueLoupe(e.GetPosition(this));
        if (_linkPress is { } press)
        {
            var delta = e.GetPosition(this) - press.Press;
            if (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance) _linkPress = null;
        }
        if (ViewModel is { ShowPointerCoordinates: true }) UpdatePointerCoordinates(e.GetPosition(this));
        if (_panOrigin.HasValue)
        {
            UpdateHandPan(e.GetPosition(this));
            e.Handled = true;
            return;
        }
        if (ViewModel is null)
        {
            return;
        }

        if (_textPressActive)
        {
            UpdateTextDrag(e.GetPosition(this));
            return;
        }

        // Arrasto da caixa do bloco novo (S11d): so atualiza a borracha.
        //
        // A borracha so anda enquanto o ponteiro esta SOBRE a pagina. Arrastar
        // para fora congela o retangulo no ultimo ponto dentro dela — que e o
        // que o usuario quer, porque a caixa nao pode passar da folha.
        if (ViewModel.IsInsertDragging)
        {
            if (HitTest(e) is { } alvo)
            {
                ViewModel.UpdateInsertDrag(
                    alvo.Page.PageIndex, alvo.Position.X, alvo.Position.Y);
            }

            return;
        }

        // Arrasto da caixa da imagem a inserir (S14d): mesma regra da borracha
        // do texto — so anda enquanto o ponteiro esta sobre a pagina.
        if (ViewModel.IsImageInsertDragging)
        {
            if (HitTest(e) is { } alvo)
            {
                ViewModel.UpdateImageInsertDrag(
                    alvo.Page.PageIndex, alvo.Position.X, alvo.Position.Y);
            }

            return;
        }

        // Gesto de imagem (S14c): mover ou redimensionar. So a moldura anda — o
        // comando unico do gesto e montado no botao solto.
        //
        // Testado ANTES do hover: durante o gesto o modo edicao continua ligado, e
        // passar pelo hover marcaria o proprio objeto arrastado como "sob o
        // cursor", trocando a cor da moldura no meio do movimento.
        if (ViewModel.IsImageDragging)
        {
            // Fora da pagina o ponteiro congela a caixa no ultimo ponto dentro
            // dela, como a borracha da S11d: a captura e SubTree, entao o evento
            // so chega com a posicao local enquanto o cursor esta sobre a pagina.
            if (HitTest(e) is { } alvo)
            {
                ViewModel.UpdateImageDrag(
                    alvo.Page.PageIndex, alvo.Position.X, alvo.Position.Y);
            }

            return;
        }

        // Hover dos objetos: so camada WPF, sem render (armadilha nº 7).
        if (ViewModel.IsEditMode && ViewModel.CanInspectObjects)
        {
            var hover = HitTest(e);
            if (hover is null)
            {
                ViewModel.ClearHover();
            }
            else
            {
                ViewModel.SetHover(hover.Value.Page.PageIndex, hover.Value.Position.X, hover.Value.Position.Y);
                ViewModel.SetPageHover(hover.Value.Page.PageIndex, hover.Value.Position.X, hover.Value.Position.Y);
            }

            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (HitTest(e) is { } read) ViewModel.SetPageHover(read.Page.PageIndex, read.Position.X, read.Position.Y);
            else ViewModel.ClearHover();
            return;
        }

        var hit = HitTest(e);
        if (hit is null)
        {
            // Arrastou para fora da pagina: usa o item sob o cursor pelo
            // container, caindo na pagina do ultimo item conhecido.
            return;
        }

        ViewModel.ExtendSelection(hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y);
    }

    /// <summary>
    /// <c>Tab</c>/<c>Shift+Tab</c> navegam pelos objetos no modo edicao e
    /// <c>Delete</c> apaga a imagem selecionada.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 4.</b> O tratamento esta no <b>controle do viewer</b>, e
    /// nao numa <c>KeyBinding</c> da janela, exatamente para o <c>Tab</c> normal
    /// continuar funcionando nos campos do painel de propriedades. Como o painel
    /// e outro controle, o <c>Tab</c> de la nunca chega aqui.
    /// </para>
    /// <para>
    /// <c>Esc</c> limpa a selecao, mas vive como <c>KeyBinding</c> da janela: e
    /// global de proposito (nao conflita com campo nenhum) e precisa funcionar
    /// tambem com o foco no painel. Aqui so o <c>Tab</c> e o <c>Delete</c>.
    /// </para>
    /// <para>
    /// <b><c>Delete</c> so apaga imagem (S14c).</b> O <c>DeleteObjectCommand</c>
    /// de texto existe no Core com teste, mas liga-lo e escopo de outra sessao —
    /// e um atalho que apaga texto por engano nao e o mesmo risco de um que
    /// apaga uma imagem que o usuario acabou de selecionar.
    /// </para>
    /// </remarks>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _textBoxResize is { } resize)
        {
            resize.Grip.CancelDrag();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _textToPlace != null)
        {
            CancelTextPlacement();
            e.Handled = true;
            return;
        }
        if (e.Key==Key.Escape && AnnotationBar.Visibility==Visibility.Visible)
        {
            if (_commentGesture!=null) FinishPageComment(false);
            else DismissAnnotationTools();
            e.Handled=true; return;
        }
        if (e.Key == Key.Escape && _inkEraserArmed) { CancelInkEraser(); e.Handled = true; return; }
        if (e.Key == Key.Escape && _scanDrag != null) { EndScanDrag(); e.Handled = true; return; }
        if (GroupKey(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.None && ChangeAutomaticScroll(e.Key)) { e.Handled = true; return; }
        if (e.Key == Key.Escape && _areaZoomArmed)
        {
            CancelAreaZoom();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _guideDrag is not null)
        {
            CancelGuideDrag();
            PageList.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (ViewModel is null) return;
        if (e.Key == Key.F6 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            var direction = Keyboard.Modifiers == ModifierKeys.Shift ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next;
            e.Handled = PageList.MoveFocus(new TraversalRequest(direction));
            return;
        }
        if (!ViewModel.IsEditMode)
        {
            if (HandleReadingCursor(e.Key,Keyboard.Modifiers,e.OriginalSource))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
                e.Handled = ViewModel.NavigateFormFields(Keyboard.Modifiers == ModifierKeys.Shift);
            else if (e.Key is Key.Space or Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
                e.Handled = ViewModel.ActivateFocusedFormField();
            return;
        }

        switch (e.Key)
        {
            case Key.Tab when Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift:
                ViewModel.SelectAdjacentObject(
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                AnnounceSelection();
                e.Handled = true;
                break;

            case Key.Enter when Keyboard.Modifiers == ModifierKeys.None && ViewModel.EditSelectedTextCommand.CanExecute(null):
                ViewModel.EditSelectedTextCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Left or Key.Right or Key.Up or Key.Down when
                Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift && !_textPressActive:
                var distance = Keyboard.Modifiers == ModifierKeys.Shift ? 10 : 1;
                var dx = e.Key == Key.Left ? -distance : e.Key == Key.Right ? distance : 0;
                var dy = e.Key == Key.Up ? -distance : e.Key == Key.Down ? distance : 0;
                e.Handled = ViewModel.NudgeSelectedObject(dx,dy);
                if (e.Handled) AnnounceSelection();
                break;

            case Key.Delete:
                if (ViewModel.HasImageSelection)
                {
                    ViewModel.DeleteSelectedImage();
                    e.Handled = true;
                }
                else if (ViewModel.HasObjectSelection)
                {
                    ViewModel.DeleteSelectedText();
                    e.Handled = true;
                }

                break;

            case Key.Escape:
                if (_textPressActive)
                {
                    CancelTextDrag();
                    e.Handled = true;
                    break;
                }
                // S14d — Esc cancela o arrasto da caixa da imagem, e SO ele.
                //
                // Marcado como tratado pelo motivo de sempre (armadilha do
                // OnInlineEditorKeyDown, logo abaixo): sem isto o Esc sobe e o
                // comando global de limpar selecao o consome, deixando a borracha
                // na tela e o modo armado. Durante o gesto o mouse esta capturado
                // por este controle, entao a tecla chega aqui.
                if (ViewModel.IsImageInsertDragging)
                {
                    ViewModel.CancelImageInsertDrag();
                    e.Handled = true;
                }

                break;

            default:
                break;
        }
    }

    internal bool HandleReadingCursor(Key key,ModifierKeys modifiers,object origin)
    {
        if (origin != PageList || ViewModel is not { KeyboardCursor: true, IsEditMode: false } viewer ||
            (modifiers & ~(ModifierKeys.Shift | ModifierKeys.Control)) != 0) return false;
        bool control = modifiers.HasFlag(ModifierKeys.Control);
        CursorMotion? motion = key switch
        {
            Key.Left => control ? CursorMotion.PreviousWord : CursorMotion.Previous,
            Key.Right => control ? CursorMotion.NextWord : CursorMotion.Next,
            Key.Up when !control => CursorMotion.Up,
            Key.Down when !control => CursorMotion.Down,
            Key.Home => control ? CursorMotion.DocumentStart : CursorMotion.LineStart,
            Key.End => control ? CursorMotion.DocumentEnd : CursorMotion.LineEnd,
            _ => null
        };
        if (motion == null || !viewer.MoveReadingCursor(motion.Value,modifiers.HasFlag(ModifierKeys.Shift))) return false;
        Announce(viewer.CursorAnnouncement(),"reading-cursor");
        var page = viewer.Pages[viewer.CurrentPage-1];
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(() =>
        {
            if (ViewModel != viewer || page.KeyboardCaret is not { } caret || RealizedImage(page) is not { } image) return;
            var rect = new Rect(new Point(caret.X1,caret.Y1),new Point(caret.X2,caret.Y2));
            rect.Inflate(3,3);
            image.BringIntoView(rect);
        }));
        return true;
    }

    private void StopDragScroll()
    {
        _dragScroll.Stop();
        _edgeDirection = 0;
        TransferHint.Visibility = Visibility.Collapsed;
        HideTextTransfer();
        _transferArtwork = null;
        _grabSurface = null;
    }

    private void CancelTextDrag()
    {
        if (!_textPressActive) return;
        _textPressActive = false;
        StopDragScroll();
        PageList.ClearValue(CursorProperty);
        _attachedViewModel?.FinishTextMove(false);
        if (Mouse.Captured == PageList) PageList.ReleaseMouseCapture();
    }

    internal void BeginTextDrag(Image image, int page, Point grab, bool editOnClick)
    {
        if (ViewModel is not { } viewer) return;
        viewer.SelectObjectAt(page, grab.X, grab.Y);
        _textPressActive = true;
        _dragSourcePage = page;
        _grabSurface = image.Source;
        _moveStart = grab;
        _grabZoom = viewer.Zoom;
        _dragPointer = image.TranslatePoint(grab, this);
        _moving = false;
        _editOnClick = editOnClick;
    }

    internal void UpdateTextDrag(Point point)
    {
        if (!_textPressActive) return;
        if (!_moving)
        {
            var delta = point - _dragPointer;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _moving = true;
            PageList.Cursor = Cursors.SizeAll;
            _dragScroll.Start();
        }
        _dragPointer = point;
        RefreshTextDragPreview();
    }

    private void RefreshTextDragPreview()
    {
        if (ViewModel is not { } viewer) return;
        var hit = PageAt(_dragPointer);
        if (hit?.Page.PageIndex != _dragSourcePage) viewer.FinishTextMove(false);
        if (hit is { } target && target.Page.PageIndex != _dragSourcePage)
        {
            TransferMessage.Text = ShowTextTransfer(viewer, target.Page, target.Local)
                ? $"Solte para mover o texto à página {target.Page.PageNumber}."
                : "Este trecho não pode ser posicionado nesta página.";
            TransferHint.Visibility = Visibility.Visible;
        }
        else
        {
            HideTextTransfer();
            TransferHint.Visibility = Visibility.Collapsed;
            if (hit is { } source)
            {
                var delta = source.Local - GrabAtZoom(viewer.Zoom);
                viewer.PreviewTextMove(delta.X, delta.Y, pointerDrag: true);
            }
        }
    }

    private void ScrollWhileDragging()
    {
        if (!_textPressActive || ScrollViewer is not { } scroll || ViewModel is not { } viewer)
        { StopDragScroll(); return; }
        // The ListBox template leaves padding above and below the scrollable paper.
        var viewport = scroll.Template.FindName("PART_ScrollContentPresenter", scroll) as FrameworkElement ?? scroll;
        var point = TranslatePoint(_dragPointer, viewport);
        var width = viewport.ActualWidth;
        var height = viewport.ActualHeight;
        if (width <= 0 || height <= 0 || point.X < -70 || point.X > width + 70 ||
            point.Y < -70 || point.Y > height + 70) { _edgeDirection = 0; return; }
        static int Direction(double position, double extent) => position <= 26 ? -1 : position >= extent - 26 ? 1 : 0;
        var sideways = Direction(point.X, width);
        if (sideways != 0)
        {
            double left = Math.Clamp(scroll.HorizontalOffset + sideways * 20, 0, scroll.ScrollableWidth);
            if (Math.Abs(left - scroll.HorizontalOffset) > .1)
            {
                scroll.ScrollToHorizontalOffset(left);
                _edgeSince = Environment.TickCount64;
            }
        }
        int direction = Direction(point.Y, height);
        if (direction != _edgeDirection)
        {
            _edgeDirection = direction;
            _edgeSince = Environment.TickCount64;
        }
        if (direction == 0) return;
        var next = Math.Clamp(scroll.VerticalOffset + direction * 20, 0, scroll.ScrollableHeight);
        if (Math.Abs(next - scroll.VerticalOffset) > .1)
        {
            scroll.ScrollToVerticalOffset(next);
            _edgeSince = Environment.TickCount64;
        }
        else if (!viewer.IsContinuous && Environment.TickCount64 - _edgeSince >= 850)
        {
            if (direction > 0) viewer.GoToNextPage(); else viewer.GoToPreviousPage();
            _edgeSince = Environment.TickCount64;
        }
    }

    internal void UpdatePointerCoordinates(Point point)
    {
        if (ViewModel is { ShowPointerCoordinates: true } model && PageAt(point) is { } hit)
        {
            CoordinateText.Text = $"Página {hit.Page.PageNumber}   X {model.GridSettings.FormatCoordinate(hit.Local.X / model.Zoom)}   Y {model.GridSettings.FormatCoordinate(hit.Local.Y / model.Zoom)}";
            CoordinateBadge.Visibility = Visibility.Visible;
        }
        else CoordinateBadge.Visibility = Visibility.Collapsed;
    }

    public (PdfPageViewModel Page, Point Local)? PageAt(Point point)
    {
        if (InputHitTest(point) is not DependencyObject element ||
            ItemsControl.ContainerFromElement(PageList, element) is not ListBoxItem item) return null;
        var target = element;
        while (target is not null && target != item && target is not FrameworkElement { DataContext: PdfPageViewModel })
            target = VisualTreeHelper.GetParent(target);
        if (target is not FrameworkElement { DataContext: PdfPageViewModel page } || FindPageImage(item, page) is not { } image) return null;
        var local = TranslatePoint(point, image);
        return new Rect(image.RenderSize).Contains(local) ? (page, local) : null;
    }

    internal async Task EndTextDragAtAsync(Point point)
    {
        if (!_textPressActive || ViewModel is not { } viewer) return;
        UpdateTextDrag(point);
        var hit = PageAt(point);
        var dropPoint = hit?.Page.TransferPreview?.DropPoint;
        StopDragScroll();
        var moving = _moving;
        _textPressActive = false;
        PageList.ClearValue(CursorProperty);
        if (Mouse.Captured == PageList) PageList.ReleaseMouseCapture();
        if (moving && hit is { } target && target.Page.PageIndex != _dragSourcePage)
        {
            var scroll = ScrollViewer;
            var pointer = scroll is null ? default : TranslatePoint(point, scroll);
            await viewer.DropTextOnAnotherPageAsync(target.Page.PageIndex, _moveStart, target.Local, _grabZoom);
            if (scroll != null && dropPoint is { } at && ViewModel is { SelectedObject: { } moved } reopened && reopened != viewer)
            {
                // A new revision replaces the virtualized page containers.
                await Dispatcher.InvokeAsync(() =>
                {
                    PageList.UpdateLayout();
                    if (ViewModel != reopened || reopened.SelectedObject != moved || reopened.CurrentPage != moved.PageIndex + 1 ||
                        RealizedImage(reopened.Pages[moved.PageIndex]) is not { } image ||
                        reopened.GetPageModel(moved.PageIndex) is not { } page) return;
                    var actual = image.TranslatePoint(new Point(at.X * reopened.Zoom, (page.HeightPt - at.Y) * reopened.Zoom), scroll);
                    scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + actual.X - pointer.X);
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + actual.Y - pointer.Y);
                }, DispatcherPriority.ContextIdle);
            }
            return;
        }
        if (moving && hit is { } same && same.Page.PageIndex == _dragSourcePage)
            await viewer.FinishPointerTextMoveAsync(_dragSourcePage,_moveStart,same.Local,_grabZoom);
        else viewer.FinishTextMove(false);
        if (!moving && _editOnClick && hit is { } source && source.Page.PageIndex == _dragSourcePage)
            viewer.BeginInlineEdit(_dragSourcePage, source.Local.X, source.Local.Y);
    }

    private async void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_commentImage is { } commentImage) { PreviewPageComment(e.GetPosition(commentImage)); FinishPageComment(true); e.Handled=true; return; }
        if (_inkImage is { } inkImage) { SweepInk(e.GetPosition(inkImage)); EndInkErase(true); e.Handled = true; return; }
        if (_scanDrag is { } scan)
        {
            e.Handled = true;
            await FinishScanDragAsync(e.GetPosition(scan.Image));
            return;
        }
        if (_objectDragStart.HasValue && _objectGroup is { } group)
        {
            PreviewObjectGroup(e.GetPosition(group.PageImage));
            FinishObjectGroup(true);
            e.Handled = true;
            return;
        }
        if (_zoomImage is { } zoomPage)
        {
            if (_dynamicZoom) FinishDragZoom(e.GetPosition(this));
            else FinishAreaZoom(e.GetPosition(zoomPage));
            e.Handled = true;
            return;
        }
        if (_guideDrag is { } guide)
        {
            FinishGuideDrag(e.GetPosition(guide.Image));
            PageList.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        var link = _linkPress;
        _linkPress = null;
        if (_panOrigin is not null)
        {
            UpdateHandPan(e.GetPosition(this));
            EndHandPan();
            e.Handled = true;
            if (link.HasValue) await FollowClickedLinkAsync(link.Value, e.GetPosition(this));
            return;
        }
        if (_textPressActive)
        {
            e.Handled = true;
            await EndTextDragAtAsync(e.GetPosition(this));
            return;
        }

        if (Mouse.Captured is not null)
        {
            Mouse.Capture(null);
        }

        if (ViewModel is null)
        {
            return;
        }

        // Fim do gesto de imagem (S14c): um comando por gesto, empilhado aqui.
        //
        // Soltar FORA da pagina nao cancela, ao contrario da caixa nova da S11d:
        // a imagem ja existe e a posicao foi congelada no ultimo ponto dentro da
        // folha, que e onde o usuario a deixou. Descartar o movimento faria a
        // imagem voltar sozinha depois de um arrasto ate a borda.
        if (ViewModel.IsImageDragging)
        {
            ViewModel.EndImageDrag();
            return;
        }

        // Fim do arrasto do bloco novo (S11d): converte os cantos na caixa da
        // pagina e abre a digitacao.
        if (ViewModel.IsInsertDragging)
        {
            if (HitTest(e) is { } alvo)
            {
                ViewModel.EndInsertDrag(
                    alvo.Page.PageIndex, alvo.Position.X, alvo.Position.Y);
            }
            else
            {
                // O botao subiu fora da pagina: cancela em vez de criar um bloco
                // num lugar que o usuario nao escolheu.
                ViewModel.CancelInsertDrag();
            }

            return;
        }

        // Fim do arrasto da caixa da imagem (S14d): abre o dialogo de arquivo e
        // empilha UM comando.
        //
        // Soltar FORA da pagina CANCELA, como na caixa de texto (S11d) e ao
        // contrario do gesto de mover imagem (S14c): aqui nao ha posicao ja
        // escolhida para preservar, e abrir um dialogo modal por causa de um
        // solta-fora seria abri-lo sem o usuario ter pedido.
        if (ViewModel.IsImageInsertDragging)
        {
            if (HitTest(e) is { } alvo)
            {
                ViewModel.EndImageInsertDrag(
                    alvo.Page.PageIndex, alvo.Position.X, alvo.Position.Y);
            }
            else
            {
                ViewModel.CancelImageInsertDrag();
            }

            return;
        }

        ViewModel.EndSelection();
        if (link.HasValue) await FollowClickedLinkAsync(link.Value, e.GetPosition(this));
    }

    public event EventHandler<Uri>? ExternalLinkRequested;
    public event EventHandler<PDFStudio.Core.Pdf.LinkedArticleFile>? ArticleFileRequested;
    public event EventHandler<PDFStudio.Core.Pdf.EmbeddedPdfLink>? EmbeddedLinkRequested;

    internal async Task FollowClickedLinkAsync((PdfViewerViewModel Viewer, int Page, Point Press, Point Fraction) click, Point released)
    {
        if (ViewModel != click.Viewer || PageAt(released)?.Page.PageIndex != click.Page) return;
        try
        {
            var target = await click.Viewer.ReadLinkAsync(click.Page, click.Fraction.X, click.Fraction.Y);
            if (target is null || ViewModel != click.Viewer || !IsVisible) return;
            if (target.Address is { } address) ExternalLinkRequested?.Invoke(this, address);
            else if (target.Layers is { } layers) await click.Viewer.ApplyLayerLinkAsync(layers);
            else if (target.Embedded is { } embedded) EmbeddedLinkRequested?.Invoke(this, embedded);
            else if (target.ArticleFile is { } file) ArticleFileRequested?.Invoke(this, file);
            else click.Viewer.FollowDestination(target);
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Não foi possível ler o link da página {Page}", click.Page + 1); }
    }

    /// <summary>Ctrl + roda do mouse muda o zoom (padrao de leitores de PDF).</summary>
    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ViewModel is null) return;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (!ViewModel.IsContinuous && ScrollViewer is { } scroll && e.Delta != 0)
            {
                if (e.Delta < 0 && scroll.VerticalOffset >= scroll.ScrollableHeight - .5)
                { ViewModel.GoToNextPage(); e.Handled = true; }
                else if (e.Delta > 0 && scroll.VerticalOffset <= .5)
                { ViewModel.GoToPreviousPage(); e.Handled = true; }
            }
            return;
        }

        ZoomAt(e.GetPosition(this), ViewModel.Zoom * Math.Pow(1.10, e.Delta / 120d));
        e.Handled = true;
    }

    public void ZoomAt(Point point, double zoom)
    {
        if (ViewModel is not { } viewer || ScrollViewer is not { } scroll) return;
        if (InputHitTest(point) is not Image { DataContext: PdfPageViewModel page } image ||
            image.ActualWidth <= 0 || image.ActualHeight <= 0)
        {
            viewer.SetZoom(zoom);
            return;
        }
        var local = TranslatePoint(point, image);
        double x = local.X / image.ActualWidth, y = local.Y / image.ActualHeight;
        ZoomPageAt(point, zoom, viewer, page, scroll, x, y, false);
    }

    private void ZoomPageAt(Point point, double zoom, PdfViewerViewModel viewer, PdfPageViewModel page, ScrollViewer scroll,
        double x, double y, bool drag)
    {
        viewer.SetZoomAt(zoom, page.PageIndex, viewer.RotateFraction(x, y).Y, TranslatePoint(point, scroll).Y, () =>
        {
            if (!IsLoaded || ViewModel != viewer || viewer.Zoom != Math.Clamp(zoom, PdfViewerViewModel.MinZoom, PdfViewerViewModel.MaxZoom) ||
                RealizedImage(page) is not { } target) return;
            var located = target.TranslatePoint(new Point(x * target.ActualWidth, y * target.ActualHeight), this);
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + located.X - point.X);
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + located.Y - point.Y);
        }, drag);
    }

    private TextDraftWindow? _draftWindow;
    private Window? _draftOwner;
    private TextDraftPanel? _panel;
    private Size? _preferredDraftSize;
    private Point? _draftPosition;

    private void OnDraftDrag(object sender, DragDeltaEventArgs e)
    {
        if (e.OriginalSource is not Thumb { Name: "MoveGrip" or "SizeGrip" } grip) return;
        var origin = new Point(Canvas.GetLeft(DraftHost), Canvas.GetTop(DraftHost));
        if (grip.Name == "MoveGrip")
            _draftPosition = new Point(origin.X + e.HorizontalChange, origin.Y + e.VerticalChange);
        else
        {
            _draftPosition = origin;
            _preferredDraftSize = new Size(Math.Max(300, Math.Min(DraftLayer.ActualWidth - 8, DraftHost.Width + e.HorizontalChange)),
                Math.Max(185, Math.Min(DraftLayer.ActualHeight - 8, DraftHost.Height + e.VerticalChange)));
        }
        PositionDraft();
        e.Handled = true;
    }

    private void OnDraftChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_textToPlace != null && !TextPlacementIsCurrent()) CancelTextPlacement();
        if (_armedComment!=null && ViewModel is { } current && (current.IsEditMode || current.UseHandTool || current.IsInsertMode ||
            current.IsImageInsertMode || !current.ShowComments || current.IsRestrictedReadOnly)) DismissAnnotationTools();
        if (_commentGesture!=null && e.PropertyName is nameof(PdfViewerViewModel.Zoom) or nameof(PdfViewerViewModel.ViewRotation))
            FinishPageComment(false);
        if (_inkEraserArmed && ViewModel is { } v && (v.IsEditMode || v.UseHandTool || v.IsInsertMode || v.IsImageInsertMode || !v.ShowComments || v.IsRestrictedReadOnly))
            CancelInkEraser();
        if (_inkGesture != null && e.PropertyName is nameof(PdfViewerViewModel.Zoom) or nameof(PdfViewerViewModel.ViewRotation))
            EndInkErase(false);
        if (e.PropertyName == nameof(PdfViewerViewModel.IsEditMode) && ViewModel?.IsEditMode != true)
            CancelTextDrag();
        if (_objectGroup is not null)
        {
            if (e.PropertyName is nameof(PdfViewerViewModel.IsEditMode) or nameof(PdfViewerViewModel.CurrentPage)
                or nameof(PdfViewerViewModel.ViewRotation) or nameof(PdfViewerViewModel.TextDraft))
                ClearObjectGroup();
            else if (e.PropertyName == nameof(PdfViewerViewModel.Zoom))
            {
                FinishObjectGroup(false);
                _objectGroup?.InvalidateVisual();
            }
        }
        if (e.PropertyName is nameof(PdfViewerViewModel.ShowLoupe) or nameof(PdfViewerViewModel.RenderGeneration) or nameof(PdfViewerViewModel.ViewRotation))
        {
            var point = PageList.IsMouseOver ? Mouse.GetPosition(this) : _lastLoupePoint;
            HideLoupe();
            if (point.HasValue && ViewModel?.ShowLoupe == true) QueueLoupe(point.Value);
        }
        if (e.PropertyName == nameof(PdfViewerViewModel.FocusedFormField)) WatchFormFocus(ViewModel?.FocusedFormField);
        if (e.PropertyName == nameof(PdfViewerViewModel.SelectedObject) && ViewModel?.SelectedObject is null)
            AutomationProperties.SetItemStatus(PageList, string.Empty);
        if (e.PropertyName != nameof(PdfViewerViewModel.TextDraft)) return;
        if (ViewModel?.TextDraft is null)
        {
            _draftWindow?.Close();
            RemoveDraftPanel();
            return;
        }
        QueueDraftPanel();
    }

    private void AnnounceSelection()
    {
        if (ViewModel?.SelectedObject is not { } text) return;
        var box = text.BoundingBox;
        var sample = text.CurrentText.Trim();
        if (sample.Length > 100) sample = string.Concat(sample.EnumerateRunes().Take(96)) + "…";
        var summary = $"Página {text.PageIndex + 1}. Texto em {box.Left:0.#}, {box.Bottom:0.#} pontos. {text.CurrentFontFamily ?? text.Font?.BaseFont}, {text.CurrentFontSize ?? text.FontSize:0.#} pontos. {sample}";
        Announce(summary, "text-selection");
    }

    private void WatchFormFocus(PdfFormField? field)
    {
        if (_announcedField is not null)
            PropertyChangedEventManager.RemoveHandler(_announcedField, OnToggleChanged, nameof(PdfFormField.IsChecked));
        _announcedField = field;
        if (field is null)
        {
            AutomationProperties.SetItemStatus(PageList, string.Empty);
            return;
        }
        if (field.IsToggle) PropertyChangedEventManager.AddHandler(field, OnToggleChanged, nameof(PdfFormField.IsChecked));
        AnnounceFormFocus(field);
    }

    private void OnToggleChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is PdfFormField field && field == _announcedField) AnnounceFormFocus(field);
    }

    private void AnnounceFormFocus(PdfFormField field)
    {
        var role = field.Kind switch
        {
            PdfFormFieldKind.CheckBox => "Caixa de seleção",
            PdfFormFieldKind.RadioButton => "Opção",
            PdfFormFieldKind.PushButton => "Botão",
            PdfFormFieldKind.ComboBox => "Lista de opções",
            _ when field.IsPassword => "Campo de senha",
            _ => "Campo de texto"
        };
        var state = field.IsToggle ? (field.IsChecked ? " Selecionado." : " Desmarcado.") : "";
        var required = field.IsRequired ? " Obrigatório." : "";
        Announce($"Página {field.PageIndex + 1}. {role}. {field.AccessibleName}.{state}{required}", "form-focus");
    }

    private void Announce(string summary, string activity)
    {
        AutomationProperties.SetItemStatus(PageList, summary);
        if (AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(PageList)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, summary, activity);
    }

    private void QueueDraftPanel()
    {
        var model = _attachedViewModel;
        if (model?.TextDraft is not { } draft) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || !ReferenceEquals(ViewModel?.TextDraft, draft) || ReferenceEquals(_panel?.DataContext, draft) ||
                Window.GetWindow(this) is not { IsVisible: true } owner) return;
            RemoveDraftPanel();
            _panel = new TextDraftPanel(model, draft, _editorLayout);
            _preferredDraftSize ??= _panel.LayoutStore.ReadSize(false);
            _draftPosition = null;
            _panel.ExpandRequested += ExpandDraft;
            if ((model.IsInsertingText || model.SelectedObject is { CanMove: true }) &&
                model.PlaceTextAtPoint != null && model.TransferPageGeometry != null &&
                draft.ParagraphLines?.Any(line => !line.CanMove) != true)
            {
                _panel.MoveTextButton.Visibility = Visibility.Visible;
                _panel.PlacementRequested += BeginTextPlacement;
            }
            _draftOwner = owner;
            owner.PreviewMouseDown += CommitBeforeLeavingDraft;
            if (_panel.OpenExpanded.IsChecked)
            {
                ExpandDraft(_panel, EventArgs.Empty);
                return;
            }
            DraftHost.Child = _panel;
            DraftHost.Visibility = Visibility.Visible;
            PositionDraft();
        });
    }

    private void RemoveDraftPanel()
    {
        if (_draftOwner is not null) _draftOwner.PreviewMouseDown -= CommitBeforeLeavingDraft;
        if (_panel is not null)
        {
            _panel.ExpandRequested -= ExpandDraft;
            _panel.PlacementRequested -= BeginTextPlacement;
        }
        _draftOwner = null;
        _panel = null;
        DraftHost.Child = null;
        DraftHost.Visibility = Visibility.Collapsed;
    }

    private void PositionDraft()
    {
        if (_panel?.DataContext is not InlineTextEdit draft || DraftHost.Visibility != Visibility.Visible) return;
        var viewport = DraftLayer.RenderSize;
        var width = Math.Min(Math.Max(0, viewport.Width - 8), _preferredDraftSize?.Width ?? Math.Clamp(draft.Width + 180, 460, 760));
        var height = Math.Min(Math.Max(0, viewport.Height - 8), _preferredDraftSize?.Height ?? Math.Clamp(viewport.Height * 0.40, 230, 420));
        DraftHost.Width = width;
        DraftHost.Height = height;
        var anchor = new Point(4, viewport.Height - height - 4);
        if (ViewModel is { } viewer && viewer.Pages.ElementAtOrDefault(draft.PageIndex) is { } page &&
            RealizedImage(page) is { ActualWidth: > 0 } image)
        {
            var rect = draft.PageRect;
            var paper = viewer.PageSizes[draft.PageIndex];
            rect.Scale(image.ActualWidth / paper.Width, image.ActualHeight / paper.Height);
            var selected = image.TransformToVisual(DraftLayer).TransformBounds(rect);
            if (selected.Bottom + height + 8 <= viewport.Height)
                anchor = new Point(selected.Left, selected.Bottom + 4);
            else if (selected.Top >= height + 8)
                anchor = new Point(selected.Left, selected.Top - height - 4);
            else if (selected.Right + width + 8 <= viewport.Width)
                anchor = new Point(selected.Right + 4, selected.Top);
            else if (selected.Left >= width + 8)
                anchor = new Point(selected.Left - width - 4, selected.Top);
            else
                anchor = new Point(selected.Left, selected.Top > viewport.Height - selected.Bottom ? 4 : viewport.Height - height - 4);
        }
        anchor = _draftPosition ?? anchor;
        Canvas.SetLeft(DraftHost, Math.Clamp(anchor.X, 4, Math.Max(4, viewport.Width - width - 4)));
        Canvas.SetTop(DraftHost, Math.Clamp(anchor.Y, 4, Math.Max(4, viewport.Height - height - 4)));

    }

    private Image? RealizedImage(PdfPageViewModel page)
    {
        object item = page;
        if (ViewModel is { DisplayMode: PdfPageDisplay.FacingContinuous } viewer)
        {
            int row = (page.PageIndex + (viewer.ShowCoverPage ? 1 : 0)) / 2;
            if ((uint)row >= viewer.DisplayedSpreads.Count) return null;
            item = viewer.DisplayedSpreads[row];
        }
        return PageList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container ? FindPageImage(container, page) : null;
    }

    private static Image? FindPageImage(DependencyObject parent, PdfPageViewModel? page = null)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Image { Name: "PageImage", DataContext: PdfPageViewModel owner } img && (page is null || owner == page)) return img;
            if (FindPageImage(child, page) is { } found) return found;
        }
        return null;
    }

    private void CommitBeforeLeavingDraft(object sender, MouseButtonEventArgs e)
    {
        if (_draftWindow is not null || _panel is null || _panel.IsMouseOver ||
            e.OriginalSource is Visual v && _panel.IsAncestorOf(v)) return;
        if (ViewModel?.CommitPendingText() == false) e.Handled = true;
    }

    private void ExpandDraft(object? sender, EventArgs e)
    {
        if (_draftWindow is not null) { _draftWindow.Close(); return; }
        if (_panel is not { } panel || _draftOwner is not { } owner || ViewModel is not { } model) return;
        var draft = model.TextDraft;
        DraftHost.Child = null;
        DraftHost.Visibility = Visibility.Collapsed;
        var dialog = new TextDraftWindow(panel) { Owner = owner };
        _draftWindow = dialog;
        try { dialog.ShowDialog(); }
        finally
        {
            _draftWindow = null;
            dialog.Content = null;
            if (owner.IsVisible && ReferenceEquals(_panel, panel) && ReferenceEquals(model.TextDraft, draft))
            {
                panel.SetExpanded(false);
                DraftHost.Child = panel;
                DraftHost.Visibility = Visibility.Visible;
                PositionDraft();
            }
        }
    }

    private void ReportViewport(double? width = null, double? height = null)
    {
        if (ViewModel is null)
        {
            return;
        }

        var scrollViewer = ScrollViewer;
        ViewModel.UpdateViewport(
            scrollViewer?.VerticalOffset ?? 0,
            height ?? scrollViewer?.ViewportHeight ?? 0,
            width ?? scrollViewer?.ViewportWidth ?? 0, scrollViewer?.HorizontalOffset ?? 0);
    }
}
