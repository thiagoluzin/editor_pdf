using CommunityToolkit.Mvvm.ComponentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// O retangulo que o usuario esta arrastando no modo "inserir texto" (S11d).
/// </summary>
/// <remarks>
/// <para>
/// As coordenadas estao no espaco do controle: (0,0) no canto superior esquerdo
/// da pagina, em DIPs — o mesmo espaco em que o mouse e medido e em que
/// <c>PageGeometry.ToPixels</c> devolve, quando a escala e o zoom do viewer.
/// </para>
/// <para>
/// <b>Nao confundir com a caixa que vai para o arquivo.</b> Esta e a borracha do
/// gesto, em DIPs, e serve so para desenhar enquanto o mouse anda. A caixa do
/// bloco e <c>ModelBounds</c>, em pontos da pagina, e nasce de
/// <c>TextInsertionPlanner.BoxFromDrag</c> — a unica conversao do gesto. Guardar
/// so a versao em DIPs e reconverter depois do arrasto daria um numero que
/// depende do zoom no momento do gesto.
/// </para>
/// </remarks>
public sealed class InsertBox : ObservableObject
{
    private double _x;
    private double _y;
    private double _width;
    private double _height;
    public int Angle { get; set => SetProperty(ref field, value); }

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

    /// <summary>Reaproveita o objeto para um novo retangulo.</summary>
    public void Set(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    /// <summary>
    /// Redimensiona a partir de dois cantos, em DIPs, <b>sem</b> normalizar
    /// ordem nenhuma.
    /// </summary>
    /// <remarks>
    /// O WPF aceita largura e altura negativas numa <c>Rectangle</c> e desenha a
    /// caixa igual, entao a borracha nao precisa ordenar cantos. Ordenar aqui
    /// seria uma segunda versao da normalizacao — e a que vale para o arquivo e
    /// a do modelo (<c>ModelBounds.FromEdges</c>), com teste.
    /// </remarks>
    public void FromCorners(double x0, double y0, double x1, double y1)
    {
        X = Math.Min(x0, x1);
        Y = Math.Min(y0, y1);
        Width = Math.Abs(x1 - x0);
        Height = Math.Abs(y1 - y0);
    }
}
