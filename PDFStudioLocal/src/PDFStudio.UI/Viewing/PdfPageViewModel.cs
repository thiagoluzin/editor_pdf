using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Uma pagina na lista do viewer.
/// </summary>
/// <remarks>
/// O objeto existe para todas as paginas do documento (500 inclusive), mas so
/// as realizadas pelo panel virtualizado chegam a ter um <see cref="Image"/>.
/// Ele e leve: dois doubles e uma referencia.
/// </remarks>
public sealed partial class PdfPageViewModel : ObservableObject
{
    private double _width;
    private double _height;
    private BitmapSource? _image;
    private long _failedGeneration = -1;
    public bool RenderFailed => _failedGeneration >= 0;
    internal long FailedGeneration
    {
        get => _failedGeneration;
        set
        {
            if (SetProperty(ref _failedGeneration, value)) OnPropertyChanged(nameof(RenderFailed));
        }
    }
    private int _viewRotation;
    public int ViewRotation { get => _viewRotation; internal set => SetProperty(ref _viewRotation, value); }

    public PdfPageViewModel(int pageIndex)
    {
        PageIndex = pageIndex;
        Overlays = new ObservableCollection<HighlightBox>();
        ObjectOverlays = new ObservableCollection<ObjectOverlay>();
        ImageOverlays = new ObservableCollection<ObjectOverlay>();
        ImageHandles = new ObservableCollection<ResizeHandle>();
        CommentPopups = new ObservableCollection<CommentPopupOverlay>();
    }

    /// <summary>
    /// Retangulos desenhados sobre a pagina (selecao e ocorrencias de busca).
    /// </summary>
    /// <remarks>
    /// A colecao e criada para todas as paginas mas so e preenchida para as que
    /// realmente tem algo a desenhar: uma pagina sem ocorrencias nao paga nada.
    /// </remarks>
    public ObservableCollection<HighlightBox> Overlays { get; }
    public PageTextCursor? KeyboardCaret { get; internal set => SetProperty(ref field,value); }

    /// <summary>
    /// Quadrilateros dos objetos de texto (modo "Editar PDF", S09).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 6.</b> A colecao existe para todas as paginas, mas so e
    /// <b>preenchida</b> nas paginas que o painel virtualizado realizou. Sem
    /// isso, 500 paginas com 200 objetos cada dariam 100 mil elementos WPF.
    /// Como o <c>ItemsControl</c> do template so existe para o container
    /// realizado, preencher sob demanda e o que mantem a memoria plana.
    /// </para>
    /// <para>
    /// <b>Armadilha nº 5.</b> O estado de selecao e hover <b>nao</b> mora aqui:
    /// ele vive no <c>PdfViewerViewModel</c>, indexado pelo id do objeto, e e
    /// reaplicado quando a pagina volta a ser realizada (o container e
    /// reciclado ao rolar).
    /// </para>
    /// </remarks>
    public ObservableCollection<ObjectOverlay> ObjectOverlays { get; }

    public TextTransferPreview? TransferPreview { get; internal set => SetProperty(ref field, value); }
    public System.Windows.Media.Geometry? ErasingStrokes { get; internal set => SetProperty(ref field, value); }
    public System.Windows.Media.DrawingImage? CommentGestureArt { get; internal set => SetProperty(ref field,value); }

    /// <summary>
    /// Quadrilateros das imagens (modo "Editar PDF", S14c).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Colecao separada da de texto, e nao uma so com um discriminador.</b> A
    /// ordem de desenho importa: o PDF pinta a imagem e depois o texto por cima
    /// (medido no <c>hard-15</c>), entao o XAML desenha esta colecao
    /// <b>antes</b> da de texto. Duas listas deixam essa ordem escrita na
    /// estrutura em vez de depender da ordem de insercao numa lista unica — que
    /// o <c>ItemsControl</c> nao garante.
    /// </para>
    /// <para>
    /// Mesmas armadilhas nº 5 e nº 6 da colecao de texto: existe para todas as
    /// paginas, so e preenchida nas realizadas, e o estado de selecao nao mora
    /// aqui.
    /// </para>
    /// </remarks>
    public ObservableCollection<ObjectOverlay> ImageOverlays { get; }

    /// <summary>
    /// Alcas de redimensionamento da imagem selecionada (S14c).
    /// </summary>
    /// <remarks>
    /// Vazia quando nao ha imagem selecionada, ou quando a imagem selecionada
    /// <b>nao</b> aceita gesto (<c>ImageObject.CanTransform</c> falso, como a
    /// imagem inline do <c>hard-08</c>). Mostrar alca que nao responde ao arrasto
    /// e pior que nao mostrar.
    /// </remarks>
    public ObservableCollection<ResizeHandle> ImageHandles { get; }
    public ObservableCollection<CommentPopupOverlay> CommentPopups { get; }
    public InsertBox? TextBoxFrame { get; internal set => SetProperty(ref field, value); }

    /// <summary>
    /// Caixa de edicao no lugar (S11), ou <c>null</c> quando nada esta sendo
    /// editado nesta pagina.
    /// </summary>
    /// <remarks>
    /// O estado <b>nao</b> mora no container: ele e reciclado ao rolar (ver a
    /// armadilha nº 5 em <see cref="ObjectOverlays"/>). Quem decide qual pagina
    /// esta em edicao e o <c>PdfViewerViewModel</c>, que escreve aqui e reaplica
    /// quando o container volta a ser realizado.
    /// </remarks>
    public InlineTextEdit? InlineEdit
    {
        get => _inlineEdit;
        set => SetProperty(ref _inlineEdit, value);
    }

    private InlineTextEdit? _inlineEdit;

    /// <summary>
    /// Borracha do arrasto no modo "inserir texto" (S11d), ou <c>null</c> quando
    /// nao ha arrasto nesta pagina.
    /// </summary>
    /// <remarks>
    /// Mesma razao do <see cref="InlineEdit"/> para morar no ViewModel da pagina
    /// e nao no container: o container e reciclado ao rolar. So a pagina que
    /// recebeu o arrasto tem uma borracha — as outras nao pagam nada.
    /// </remarks>
    public InsertBox? InsertBox
    {
        get => _insertBox;
        set => SetProperty(ref _insertBox, value);
    }

    private InsertBox? _insertBox;

    /// <summary>Indice zero-based (o mesmo indice do PDFium).</summary>
    public int PageIndex { get; }

    /// <summary>Numero que aparece para o usuario (comeca em 1).</summary>
    public int PageNumber => PageIndex + 1;

    /// <summary>Largura em DIPs (ja com o zoom aplicado).</summary>
    public double Width
    {
        get => _width;
        set => SetProperty(ref _width, value);
    }

    /// <summary>Altura em DIPs (ja com o zoom aplicado).</summary>
    public double Height
    {
        get => _height;
        set => SetProperty(ref _height, value);
    }

    /// <summary>
    /// Pixels da pagina, ou <c>null</c> enquanto nao foi renderizada.
    /// O bitmap vem congelado (ver <see cref="SkiaBitmapConverter"/>).
    /// </summary>
    public BitmapSource? Image
    {
        get => _image;
        set
        {
            if (SetProperty(ref _image, value))
            {
                OnPropertyChanged(nameof(IsRendered));
            }
        }
    }

    public bool IsRendered => _image is not null;
}
