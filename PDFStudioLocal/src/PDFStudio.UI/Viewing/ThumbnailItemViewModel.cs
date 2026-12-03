using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>Uma miniatura no painel lateral.</summary>
public sealed class ThumbnailItemViewModel : ObservableObject
{
    private BitmapSource? _image;
    private bool _isCurrent;
    private bool _isSelected;
    private double _width;
    private double _height;
    private int _displayNumber;
    public string? PageLabel { get; init; }
    public string Caption => PageLabel is { Length: > 0 } label && label != DisplayNumber.ToString() ? $"{label} ({DisplayNumber})" : DisplayNumber.ToString();
    private int _rotation;

    /// <param name="pageIndex">
    /// Indice da pagina <b>no arquivo</b>. E a chave de renderizacao e de cache:
    /// reordenar muda a posicao, nao o bitmap.
    /// </param>
    /// <param name="id">
    /// S15: identidade da pagina na sessao (<c>PageEntry.Id</c>). E o que faz a
    /// selecao sobreviver a um reordenamento — indice como identidade faria o
    /// conjunto selecionado apontar para outras paginas depois de mover.
    /// </param>
    public ThumbnailItemViewModel(int pageIndex, int id = 0)
    {
        PageIndex = pageIndex;
        Id = id;
        _displayNumber = pageIndex + 1;
    }

    public int PageIndex { get; }

    /// <summary>Identidade estavel na sessao (S15). Zero quando nao ha gerenciador.</summary>
    public int Id { get; }

    /// <summary>
    /// Numero exibido (posicao + 1). Diferente de <see cref="PageIndex"/> depois
    /// de reordenar: a terceira pagina do arquivo pode ser a primeira do painel.
    /// </summary>
    public int DisplayNumber
    {
        get => _displayNumber;
        set { if (SetProperty(ref _displayNumber, value)) OnPropertyChanged(nameof(Caption)); }
    }

    /// <summary>Rotacao em graus (0/90/180/270) para girar a miniatura na tela.</summary>
    public int Rotation
    {
        get => _rotation;
        set => SetProperty(ref _rotation, value);
    }

    /// <summary>
    /// Selecao multipla (Ctrl/Shift). E do item, nao do <c>ListBox</c>: a selecao
    /// tem de continuar nos mesmos <b>objetos</b> depois de reordenar.
    /// </summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public double Width
    {
        get => _width;
        set => SetProperty(ref _width, value);
    }

    public double Height
    {
        get => _height;
        set => SetProperty(ref _height, value);
    }

    /// <summary>
    /// Miniatura decodificada, ou <c>null</c> enquanto nao foi carregada — ou
    /// depois que a memoria a liberou (ela continua em disco).
    /// </summary>
    public BitmapSource? Image
    {
        get => _image;
        set => SetProperty(ref _image, value);
    }

    /// <summary>Pagina que o documento esta mostrando agora.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set => SetProperty(ref _isCurrent, value);
    }
}
