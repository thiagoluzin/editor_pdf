using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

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
    public PdfViewerControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
    }

    private PdfViewerViewModel? ViewModel => DataContext as PdfViewerViewModel;
    private PdfViewerViewModel? _attachedViewModel;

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
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.ScrollToOffsetRequested -= OnScrollToOffsetRequested;
        }
        _attachedViewModel = model;
        if (model is null) return;
        var initialPage = model.CurrentPage - 1;
        model.DpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        model.ScrollToOffsetRequested += OnScrollToOffsetRequested;
        ReportViewport();
        // Fitting the new document and hiding the empty-document panels can
        // change the viewport twice. Restore its requested page after layout,
        // rather than leaving the first page scrolled into its middle.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (IsLoaded && ReferenceEquals(_attachedViewModel, model)) model.ScrollToPage(initialPage);
        }));
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ReportViewport();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // ViewportWidth/Height podem vir zerados durante o primeiro layout.
        ReportViewport(e.ViewportWidth, e.ViewportHeight);
    }

    private void OnScrollToOffsetRequested(object? sender, double offset)
    {
        if (!ReferenceEquals(sender, _attachedViewModel)) return;
        ScrollViewer?.ScrollToVerticalOffset(offset);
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

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var hit = HitTest(e);
        if (hit is null || ViewModel is null)
        {
            return;
        }

        // Foco no viewer: e o que faz o Tab chegar aqui e nao no painel de
        // propriedades (armadilha nº 4). O Tab e tratado no PreviewKeyDown
        // DESTE controle; nao ha KeyBinding global para Tab.
        PageList.Focus();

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
            // Duplo clique ou clique no objeto de texto ja selecionado abre a edicao no lugar.
            var hitObj = ViewModel.HitTestPageObject(hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y);
            var alreadySelectedText = hitObj.Text is not null &&
                string.Equals(hitObj.Text.Id, ViewModel.SelectedObjectId, StringComparison.Ordinal);
            if ((e.ClickCount >= 2 || alreadySelectedText) &&
                ViewModel.BeginInlineEdit(
                    hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y) is not null)
            {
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
        ViewModel.BeginSelection(hit.Value.Page.PageIndex, hit.Value.Position.X, hit.Value.Position.Y);

        // Captura para continuar recebendo os movimentos mesmo quando o cursor
        // sai de cima da pagina (arrastar para baixo alem da borda).
        Mouse.Capture(PageList, CaptureMode.SubTree);
        e.Handled = true;
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (ViewModel is null)
        {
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
            }

            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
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
        if (ViewModel is null || !ViewModel.IsEditMode)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Tab:
                ViewModel.SelectAdjacentObject(
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                e.Handled = true;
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

    private void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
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
    }

    /// <summary>Ctrl + roda do mouse muda o zoom (padrao de leitores de PDF).</summary>
    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || ViewModel is null)
        {
            return;
        }

        ViewModel.SetZoom(ViewModel.Zoom * (e.Delta > 0 ? 1.10 : 1 / 1.10));
        e.Handled = true;
    }

    // ------------------------------------------- S11: edicao no lugar ----

    /// <summary>
    /// A caixa acabou de aparecer: recebe o foco e seleciona tudo, para o
    /// usuario substituir o texto em vez de editar letra por letra.
    /// </summary>
    private void OnInlineEditorLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        box.Focus();
        box.SelectAll();
    }

    /// <summary>
    /// <c>Enter</c> commita, <c>Esc</c> cancela.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Sempre marca o evento como tratado: senao o <c>Enter</c> sobe para o
    /// <c>PreviewKeyDown</c> do ListBox e o <c>Esc</c> chega ao comando global
    /// de limpar selecao — que fecharia a caixa por fora e perderia o commit.
    /// </para>
    /// <para>
    /// <b>A mesma caixa serve a dois pedidos (S11d).</b> Sobre um objeto que ja
    /// existe ela edita o texto dele; sobre uma caixa arrastada no modo de
    /// insercao ela apenas recolhe o texto digitado, que passa a viver no painel.
    /// O que decide e <see cref="PdfViewerViewModel.IsInsertingText"/>, e nao o
    /// controle — quem empilha comando e o "Aplicar", uma vez so.
    /// </para>
    /// </remarks>
    private void OnInlineEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox || ViewModel is null)
        {
            return;
        }

        var inserindo = ViewModel.IsInsertingText;

        switch (e.Key)
        {
            case Key.Enter:
                if (inserindo && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    // Shift+Enter insere quebra de linha ao digitar bloco novo no canvas.
                    return;
                }

                if (inserindo)
                {
                    ViewModel.CommitInsertText();
                }
                else
                {
                    ViewModel.CommitInlineEdit();
                }

                e.Handled = true;
                PageList.Focus();
                break;

            case Key.Escape:
                if (inserindo)
                {
                    ViewModel.CancelInsertText();
                }
                else
                {
                    ViewModel.CancelInlineEdit();
                }

                e.Handled = true;
                PageList.Focus();
                break;
        }
    }

    /// <summary>
    /// Clicar fora commita, como em todo editor de PDF.
    /// </summary>
    /// <remarks>
    /// O commit recusa o texto que nao cabe e mantem a caixa aberta
    /// (<see cref="PdfViewerViewModel.CommitInlineEdit"/>), entao perder o foco
    /// nao joga fora o que o usuario digitou sem avisar.
    /// </remarks>
    private void OnInlineEditorLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox || ViewModel is null)
        {
            return;
        }

        if (ViewModel.IsInsertingText)
        {
            ViewModel.CommitInsertText();
        }
        else
        {
            ViewModel.CommitInlineEdit();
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
            width ?? scrollViewer?.ViewportWidth ?? 0);
    }
}
