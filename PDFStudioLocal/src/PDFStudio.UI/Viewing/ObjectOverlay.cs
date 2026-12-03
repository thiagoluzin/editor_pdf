using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFStudio.Core.Pdf;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Um objeto de texto desenhado sobre o bitmap da pagina, como
/// <b>poligono</b> — nao como retangulo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que poligono.</b> Em texto de angulo quebrado o AABB cobre area que
/// nao e texto: medido em <c>hard-16</c> (30 graus), 4,29x a area do
/// quadrilatero real. Desenhar o AABB mostraria uma caixa que nao corresponde ao
/// que o clique seleciona — e a armadilha nº 2 e justamente essa.
/// </para>
/// <para>
/// <b>Coordenadas.</b> Os pontos ja vem em <b>pixels de dispositivo</b> (DIPs,
/// origem no canto superior esquerdo da pagina), calculados por
/// <c>TextObjectHitTester.DeviceCorners</c> sobre a <c>PageGeometry</c>. Este
/// objeto nao conhece zoom nem rotacao (armadilha nº 1).
/// </para>
/// <para>
/// <b>Borda de 1 px.</b> Como o desenho esta no espaco do dispositivo,
/// <c>StrokeThickness = 1</c> e exatamente 1 px em qualquer zoom (armadilha
/// nº 3). A espessura <b>nao</b> e convertida para unidades de pagina.
/// </para>
/// </remarks>
public sealed class ObjectOverlay : ObservableObject
{
    private bool _isSelected;
    private bool _isHovered;
    private bool _isNonEditable;
    private bool _isInvisible;
    private PointCollection _points = [];

    /// <summary>Cantos do quadrilatero, em pixels de dispositivo (4 pontos).</summary>
    /// <remarks>
    /// <para>
    /// <b>Colecao trocada inteira, nunca mutada no lugar — e o defeito que a
    /// S14c mediu na captura.</b> Com um <c>PointCollection</c> <i>get-only</i>
    /// mutado por <c>Clear</c>/<c>Add</c>, o valor da dependencia
    /// <c>Polygon.Points</c> e sempre a <b>mesma instancia</b>: nada avisa o
    /// WPF, o poligono nao volta a medir nem a desenhar, e o objeto reaproveitado
    /// fica desenhado onde estava. Medido: depois de arrastar a imagem do
    /// <c>hard-15</c> 200 px para a direita, as <b>alcas</b> foram para o lugar
    /// novo e a <b>moldura</b> ficou em <c>x[285,1047]</c> — a antiga. As alcas
    /// andavam porque <c>ImageHandles</c> e limpa e repreenchida a cada gesto (o
    /// <c>ItemsControl</c> recria os elementos), e o poligono nao, porque a lista
    /// de overlays e <b>reaproveitada</b> de proposito (ver
    /// <c>EnsureImageCapacity</c>).
    /// </para>
    /// <para>
    /// <b>O padrao que funciona neste projeto e o do <see cref="HighlightBox"/>:</b>
    /// propriedade escalar com <c>SetProperty</c>, uma por coordenada. Aqui o
    /// <c>Polygon</c> precisa de uma colecao, entao a notificacao vem de trocar a
    /// instancia.
    /// </para>
    /// <para>
    /// <b>Congelada ao ser publicada.</b> Um <c>Freezable</c> congelado e o valor
    /// recomendado para uma dependencia: e imutavel, dispensa o custo de
    /// acompanhar mudancas e nao pode ser animado por acidente. Como a colecao
    /// so e montada para ser entregue, congelar no fim de
    /// <see cref="SetPoints"/> nao tira nada.
    /// </para>
    /// </remarks>
    public PointCollection Points
    {
        get => _points;
        private set => SetProperty(ref _points, value);
    }

    /// <summary>
    /// Id do <c>TextObject</c> que este poligono representa (<c>p0/t3</c>).
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 5.</b> O container da pagina e <b>reciclado</b> ao rolar.
    /// Sem esta identidade nao haveria como reaplicar a selecao quando a pagina
    /// volta a ser realizada, nem distinguir "o mesmo objeto" de "o mesmo
    /// indice na lista".
    /// </remarks>
    public string? ObjectId { get; set; }

    private ImageBrush? _dragImage;

    internal void SetDragImage(ImageSource? surface, Rect region = default)
    {
        if (surface is null)
        {
            if (_dragImage is null) return;
            _dragImage = null;
        }
        else
        {
            if (_dragImage?.ImageSource == surface && _dragImage.Viewbox == region) return;
            var brush = new ImageBrush(surface) { ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                Viewbox = region, Stretch = Stretch.Fill, Opacity = 0.86 };
            brush.Freeze();
            _dragImage = brush;
        }
        OnPropertyChanged(nameof(Fill));
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                NotifyVisual();
            }
        }
    }

    public bool IsHovered
    {
        get => _isHovered;
        set
        {
            if (SetProperty(ref _isHovered, value))
            {
                NotifyVisual();
            }
        }
    }

    /// <summary>Objeto que a edicao nativa nao vai conseguir tratar.</summary>
    public bool IsNonEditable
    {
        get => _isNonEditable;
        set
        {
            if (SetProperty(ref _isNonEditable, value))
            {
                NotifyVisual();
            }
        }
    }

    /// <summary>
    /// Texto invisivel (<c>Tr 3</c>/<c>Tr 7</c>): existe no arquivo mas nao
    /// aparece na pagina, entao a caixa <b>nao</b> pode ser solida.
    /// </summary>
    public bool IsInvisible
    {
        get => _isInvisible;
        set
        {
            if (SetProperty(ref _isInvisible, value))
            {
                NotifyVisual();
            }
        }
    }

    /// <summary>Texto do tooltip: motivo legivel da nao-editabilidade.</summary>
    public string? Tooltip { get; set; }

    public Brush Stroke => _isSelected
        ? OverlayBrushes.SelectedStroke
        : _isNonEditable
            ? OverlayBrushes.NonEditableStroke
            : _isHovered
                ? OverlayBrushes.HoverStroke
                : OverlayBrushes.Stroke;

    /// <summary>
    /// Preenchimento: hachura cinza quando nao editavel, realce leve quando
    /// selecionado ou sob o cursor, transparente no caso normal.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 7.</b> Isto e so camada WPF: nenhum destes estados pede
    /// render novo no PDFium. Se o hover disparasse render, a rolagem engasgaria.
    /// </remarks>
    public Brush Fill => _dragImage ?? (_isSelected
        ? OverlayBrushes.SelectedFill
        : _isNonEditable
            ? OverlayBrushes.HatchFill
            : _isHovered
                ? OverlayBrushes.HoverFill
                : OverlayBrushes.NoFill);

    /// <summary>1 px sempre: o desenho esta no espaco do dispositivo.</summary>
    public double StrokeThickness => _isSelected ? 2.0 : 1.0;

    /// <summary>Tracejado para o texto invisivel; solido no resto.</summary>
    public DoubleCollection? StrokeDashArray => _isInvisible ? OverlayBrushes.Dashes : null;

    /// <summary>
    /// Define os 4 cantos do quadrilatero. Os pontos vem em
    /// <see cref="PdfPoint"/> (o que <c>TextObjectHitTester.DeviceCorners</c>
    /// devolve) e sao convertidos aqui para <see cref="Point"/> do WPF — a
    /// conversao existe em <b>um</b> lugar so.
    /// </summary>
    /// <remarks>
    /// <b>Monta uma colecao nova, congela e publica.</b> Mutar a existente
    /// deixaria o poligono desenhado na posicao antiga sem erro nenhum aparecer —
    /// a medicao esta em <see cref="Points"/>. Nao ha nada a preservar entre uma
    /// geometria e a seguinte, entao trocar a instancia nao custa nada.
    /// </remarks>
    public void SetPoints(PdfPoint p0, PdfPoint p1, PdfPoint p2, PdfPoint p3)
    {
        var pontos = new PointCollection(4)
        {
            new Point(p0.X, p0.Y),
            new Point(p1.X, p1.Y),
            new Point(p2.X, p2.Y),
            new Point(p3.X, p3.Y),
        };

        pontos.Freeze();
        Points = pontos;
    }

    private void NotifyVisual()
    {
        OnPropertyChanged(nameof(Stroke));
        OnPropertyChanged(nameof(Fill));
        OnPropertyChanged(nameof(StrokeThickness));
        OnPropertyChanged(nameof(StrokeDashArray));
    }
}

/// <summary>
/// Pinceis do overlay de objetos. Congelados: sao compartilhados por centenas de
/// poligonos e nao podem ser animados por acidente.
/// </summary>
internal static class OverlayBrushes
{
    public static Brush Stroke { get; } = Frozen(Color.FromArgb(0x38, 0x14, 0x73, 0xE6));

    public static Brush HoverStroke { get; } = Frozen(Color.FromArgb(0xFF, 0x14, 0x73, 0xE6));

    public static Brush SelectedStroke { get; } = Frozen(Color.FromArgb(0xFF, 0xE1, 0x25, 0x1B));

    public static Brush NonEditableStroke { get; } = Frozen(Color.FromArgb(0x70, 0x88, 0x88, 0x88));

    public static Brush NoFill { get; } = Frozen(Color.FromArgb(0x00, 0x00, 0x00, 0x00));

    public static Brush HoverFill { get; } = Frozen(Color.FromArgb(0x18, 0x14, 0x73, 0xE6));

    public static Brush SelectedFill { get; } = Frozen(Color.FromArgb(0x1C, 0xE1, 0x25, 0x1B));

    /// <summary>Hachura cinza: marca "isto nao da para editar" sem tapar o texto.</summary>
    public static Brush HatchFill { get; } = CreateHatch();

    public static DoubleCollection Dashes { get; } = CreateDashes();

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Brush CreateHatch()
    {
        var geometry = new GeometryGroup();
        geometry.Children.Add(new LineGeometry(new Point(0, 4), new Point(4, 0)));
        geometry.Children.Add(new LineGeometry(new Point(0, 8), new Point(8, 0)));
        geometry.Children.Add(new LineGeometry(new Point(4, 8), new Point(8, 4)));

        var pen = new Pen(Frozen(Color.FromArgb(0x99, 0x88, 0x88, 0x88)), 1.0);
        pen.Freeze();

        var brush = new DrawingBrush(new GeometryDrawing(null, pen, geometry))
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };

        brush.Freeze();
        return brush;
    }

    private static DoubleCollection CreateDashes()
    {
        var dashes = new DoubleCollection([3, 2]);
        dashes.Freeze();
        return dashes;
    }
}
