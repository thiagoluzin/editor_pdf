using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>Por que aquele retangulo esta pintado.</summary>
public enum HighlightKind
{
    /// <summary>Palavra escolhida com o mouse.</summary>
    Selection,

    /// <summary>Ocorrencia da busca.</summary>
    Search,

    /// <summary>Ocorrencia que o usuario esta visitando agora.</summary>
    CurrentMatch,
}

/// <summary>
/// Um retangulo desenhado sobre o bitmap da pagina.
/// </summary>
/// <remarks>
/// <para>
/// As coordenadas estao no espaco do controle: (0,0) no canto superior
/// esquerdo da pagina, em DIPs. É o mesmo espaço em que a
/// <see cref="PageGeometry"/> devolve <c>ToPixels</c> quando a escala e o zoom
/// do viewer (nao o zoom vezes o DPI) — por isso o destaque acompanha o texto
/// em qualquer zoom.
/// </para>
/// <para>
/// Os objetos sao reaproveitados entre atualizacoes: arrastar o mouse gera
/// dezenas de retangulos por segundo e recriar a lista inteira a cada movimento
/// fazia o ItemsControl reler o template todo.
/// </para>
/// </remarks>
public sealed class HighlightBox : ObservableObject
{
    private double _x;
    private double _y;
    private double _width;
    private double _height;
    private HighlightKind _kind;

    public HighlightBox(HighlightKind kind)
    {
        _kind = kind;
    }

    public double X
    {
        get => _x;
        set => SetProperty(ref _x, value);
    }

    public double Y
    {
        get => _y;
        set => SetProperty(ref _y, value);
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

    public HighlightKind Kind
    {
        get => _kind;
        set
        {
            if (SetProperty(ref _kind, value))
            {
                OnPropertyChanged(nameof(Fill));
                OnPropertyChanged(nameof(Opacity));
            }
        }
    }

    /// <summary>Pincel conforme o tipo; congelado para poder sair da thread de UI.</summary>
    public Brush Fill => _kind switch
    {
        HighlightKind.Selection => HighlightBrushes.Selection,
        HighlightKind.CurrentMatch => HighlightBrushes.CurrentMatch,
        _ => HighlightBrushes.Search,
    };

    public double Opacity => _kind is HighlightKind.CurrentMatch ? 0.55 : 0.35;

    /// <summary>Reaproveita o objeto para um novo retangulo.</summary>
    public void Set(HighlightKind kind, double x, double y, double width, double height)
    {
        Kind = kind;
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }
}

/// <summary>
/// Pinceis dos destaques. Congelados na construcao: um brush freezable e
/// compartilhado por centenas de retangulos e nao pode ser animado por acidente.
/// </summary>
internal static class HighlightBrushes
{
    public static Brush Selection { get; } = Frozen(Color.FromArgb(0xFF, 0x33, 0x66, 0xFF));

    public static Brush Search { get; } = Frozen(Color.FromArgb(0xFF, 0xFF, 0xD6, 0x3A));

    public static Brush CurrentMatch { get; } = Frozen(Color.FromArgb(0xFF, 0xFF, 0x8A, 0x00));

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
