using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PDFStudio.UI.Viewing;

internal partial class PageOverviewWindow : Window
{
    private readonly PdfViewerControl _control;
    private readonly VisualBrush _paper = new() { Stretch = Stretch.Fill, AutoLayoutContent = false };
    private Rect _visible = Rect.Empty;
    private Vector? _grab;

    internal PageOverviewWindow(PdfViewerControl control)
    {
        InitializeComponent();
        _control = control;
        Paper.Fill = _paper;
        Loaded += (_, _) => { control.LayoutUpdated += Track; Track(this, EventArgs.Empty); };
        Closed += (_, _) => { control.LayoutUpdated -= Track; _paper.Visual = null; };
    }

    private void Track(object? sender, EventArgs e)
    {
        var state = _control.OverviewState();
        if (_paper.Visual != state?.Page) _paper.Visual = state?.Page;
        if (state is not { } view) { _visible = Rect.Empty; Viewport.Visibility = Visibility.Hidden; return; }
        _visible = view.Visible;
        Map.Height = Paper.Height = 300 * view.Page.ActualHeight / view.Page.ActualWidth;
        Paper.Width = Map.Width;
        ScaleLabel.Text = $"{view.Zoom * 100:0}%";
        PageLabel.Text = $"Página {view.Number}";
        Viewport.Visibility = _visible.IsEmpty ? Visibility.Hidden : Visibility.Visible;
        if (_visible.IsEmpty) return;
        Canvas.SetLeft(Viewport, _visible.X * Map.Width);
        Canvas.SetTop(Viewport, _visible.Y * Map.Height);
        Viewport.Width = _visible.Width * Map.Width;
        Viewport.Height = _visible.Height * Map.Height;
    }

    private Point Fraction(Point p) => new(Math.Clamp(p.X / Map.Width, 0, 1), Math.Clamp(p.Y / Map.Height, 0, 1));
    private void BeginPan(object sender, MouseButtonEventArgs e)
    {
        if (_visible.IsEmpty) return;
        var point = Fraction(e.GetPosition(Map));
        var center = new Point(_visible.X + _visible.Width / 2, _visible.Y + _visible.Height / 2);
        if (!Map.CaptureMouse()) return;
        _grab = _visible.Contains(point) ? center - point : new Vector();
        if (!_visible.Contains(point)) _control.PanOverview(point);
        e.Handled = true;
    }
    private void MovePan(object sender, MouseEventArgs e)
    {
        if (_grab is Vector offset) _control.PanOverview(Fraction(e.GetPosition(Map)) + offset);
    }
    private void EndPan(object sender, MouseButtonEventArgs e)
    {
        if (_grab is Vector offset) _control.PanOverview(Fraction(e.GetPosition(Map)) + offset);
        Map.ReleaseMouseCapture();
    }
    private void LostPan(object sender, MouseEventArgs e) => _grab = null;
    private void ZoomIn(object sender, RoutedEventArgs e) => _control.ZoomOverview(1.25);
    private void ZoomOut(object sender, RoutedEventArgs e) => _control.ZoomOverview(.8);
    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        _control.ZoomOverview(Math.Pow(1.1, e.Delta / 120d));
        e.Handled = true;
    }
    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        if (_visible.IsEmpty) return;
        Vector step = e.Key switch { Key.Left => new(-.1, 0), Key.Right => new(.1, 0),
            Key.Up => new(0, -.1), Key.Down => new(0, .1), _ => default };
        if (step == default) return;
        _control.PanOverview(new Point(_visible.X + _visible.Width / 2, _visible.Y + _visible.Height / 2) + step);
        e.Handled = true;
    }
}
