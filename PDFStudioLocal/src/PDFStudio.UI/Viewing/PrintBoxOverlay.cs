using System.Windows;
using System.Windows.Media;
using PDFStudio.Rendering;

namespace PDFStudio.UI.Viewing;

public sealed class PrintBoxOverlay : FrameworkElement
{
    public static readonly DependencyProperty ViewerProperty = DependencyProperty.Register(nameof(Viewer), typeof(PdfViewerViewModel),
        typeof(PrintBoxOverlay), new PropertyMetadata(null, Refresh));
    public static readonly DependencyProperty RevisionProperty = DependencyProperty.Register(nameof(Revision), typeof(string),
        typeof(PrintBoxOverlay), new PropertyMetadata(null, Refresh));
    public PdfViewerViewModel? Viewer { get => (PdfViewerViewModel?)GetValue(ViewerProperty); set => SetValue(ViewerProperty, value); }
    public string? Revision { get => (string?)GetValue(RevisionProperty); set => SetValue(RevisionProperty, value); }
    internal IReadOnlyList<PrintBox> Boxes { get; private set; } = [];
    private int _generation;
    public PrintBoxOverlay()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        IsVisibleChanged += (_, _) => RefreshBoxes();
        DataContextChanged += (_, _) => RefreshBoxes();
    }
    private static void Refresh(DependencyObject source, DependencyPropertyChangedEventArgs e) => ((PrintBoxOverlay)source).RefreshBoxes();
    private async void RefreshBoxes()
    {
        int generation = ++_generation;
        Boxes = [];
        InvalidateVisual();
        if (!IsVisible || Viewer is not { } viewer || DataContext is not PdfPageViewModel page) return;
        try
        {
            var boxes = await viewer.ReadPrintBoxesAsync(page.PageIndex);
            if (generation != _generation || boxes is null) return;
            Boxes = boxes;
            InvalidateVisual();
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Falha ao ler caixas de impressão da página {Pagina}.", page.PageIndex + 1); }
    }
    protected override void OnRender(DrawingContext context)
    {
        foreach (var box in Boxes)
        {
            var pen = box.Kind switch { PrintBoxKind.Art => Art, PrintBoxKind.Trim => Trim, _ => Bleed };
            var r = box.Fraction;
            context.DrawRectangle(null, pen, new Rect(r.Left * ActualWidth, r.Top * ActualHeight, r.Width * ActualWidth, r.Height * ActualHeight));
        }
    }
    private static Pen MakePen(Brush brush, DashStyle dash)
    {
        var pen = new Pen(brush, 1.5) { DashStyle = dash };
        pen.Freeze();
        return pen;
    }
    private static readonly Pen Art = MakePen(Brushes.DodgerBlue, DashStyles.Dot);
    private static readonly Pen Trim = MakePen(Brushes.ForestGreen, DashStyles.Solid);
    private static readonly Pen Bleed = MakePen(Brushes.Crimson, DashStyles.Dash);
}
