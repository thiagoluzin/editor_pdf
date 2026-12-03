using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Sobreposição visual de uma janela de comentário aberta na página e sua linha conectora.
/// </summary>
public sealed class CommentPopupOverlay : ObservableObject
{
    private double _popupX;
    private double _popupY;
    private double _popupWidth;
    private double _popupHeight;
    private double _lineX1;
    private double _lineY1;
    private double _lineX2;
    private double _lineY2;
    private bool _showConnector;
    private string _headerText = "";
    private string _bodyText = "";

    internal CommentPopupOverlay(PdfAnnotationItem item, double pageHeightPt, double zoom, ModelBounds popupBounds, bool showConnector)
    {
        Item = item;
        var accent = Color.FromRgb(item.Color.R, item.Color.G, item.Color.B);
        var brush = new SolidColorBrush(accent);
        brush.Freeze();
        AccentBrush = brush;

        var headerBg = new SolidColorBrush(Color.FromArgb(40, item.Color.R, item.Color.G, item.Color.B));
        headerBg.Freeze();
        HeaderBackground = headerBg;

        UpdateGeometry(pageHeightPt, zoom, popupBounds, showConnector);
    }

    public PdfAnnotationItem Item { get; }
    public int PageIndex => Item.PageIndex;
    public Brush AccentBrush { get; }
    public Brush HeaderBackground { get; }
    public string HeaderText { get => _headerText; private set => SetProperty(ref _headerText, value); }
    public string BodyText { get => _bodyText; private set => SetProperty(ref _bodyText, value); }
    public bool CanMove => !Item.IsLocked && !Item.Removed;
    public ModelBounds CurrentPopupBounds { get; private set; }

    public double PopupX { get => _popupX; private set => SetProperty(ref _popupX, value); }
    public double PopupY { get => _popupY; private set => SetProperty(ref _popupY, value); }
    public double PopupWidth { get => _popupWidth; private set => SetProperty(ref _popupWidth, value); }
    public double PopupHeight { get => _popupHeight; private set => SetProperty(ref _popupHeight, value); }
    public double LineX1 { get => _lineX1; private set => SetProperty(ref _lineX1, value); }
    public double LineY1 { get => _lineY1; private set => SetProperty(ref _lineY1, value); }
    public double LineX2 { get => _lineX2; private set => SetProperty(ref _lineX2, value); }
    public double LineY2 { get => _lineY2; private set => SetProperty(ref _lineY2, value); }
    public bool ShowConnector { get => _showConnector; private set => SetProperty(ref _showConnector, value); }

    /// <summary>
    /// Atualiza as coordenadas do balão e da linha conectora em DIPs da página.
    /// </summary>
    public void UpdateGeometry(double pageHeightPt, double zoom, ModelBounds popupBounds, bool showConnector)
    {
        HeaderText = string.IsNullOrWhiteSpace(Item.Author)
            ? Item.DisplayType
            : $"{Item.Author} · {Item.DisplayType}";
        BodyText = Item.Text;
        CurrentPopupBounds = popupBounds;
        var markup = ToDipRect(Item.Bounds, pageHeightPt, zoom);
        var popup = ToDipRect(popupBounds, pageHeightPt, zoom);
        var ((x1, y1), (x2, y2)) = ComputeConnector(markup, popup);

        PopupX = popup.X;
        PopupY = popup.Y;
        PopupWidth = popup.Width;
        PopupHeight = popup.Height;
        LineX1 = x1;
        LineY1 = y1;
        LineX2 = x2;
        LineY2 = y2;
        ShowConnector = showConnector;
    }

    internal static Rect ToDipRect(ModelBounds bounds, double pageHeightPt, double zoom) => new(
        bounds.Left * zoom,
        (pageHeightPt - bounds.Top) * zoom,
        Math.Max(1, bounds.Width * zoom),
        Math.Max(1, bounds.Height * zoom));

    /// <summary>
    /// Calcula os extremos da linha conectora ligando a borda da marcação à borda da janela de comentário.
    /// </summary>
    internal static ((double X1, double Y1) Start, (double X2, double Y2) End) ComputeConnector(Rect markup, Rect popup)
    {
        double popupCenterX = popup.Left + (popup.Width / 2.0);
        double popupCenterY = popup.Top + (popup.Height / 2.0);
        double x1 = Math.Clamp(popupCenterX, markup.Left, markup.Right);
        double y1 = Math.Clamp(popupCenterY, markup.Top, markup.Bottom);
        double x2 = Math.Clamp(x1, popup.Left, popup.Right);
        double y2 = Math.Clamp(y1, popup.Top, popup.Bottom);
        return ((x1, y1), (x2, y2));
    }
}
