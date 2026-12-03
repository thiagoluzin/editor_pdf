using System.Windows;
using System.Windows.Media;

namespace PDFStudio.UI.Viewing;

/// <summary>Paints only the two outer strips, even when the page bitmap is highly magnified.</summary>
public sealed class PageEdgeShadow : FrameworkElement
{
    public static readonly DependencyProperty ShowShadowsProperty = DependencyProperty.RegisterAttached(
        "ShowShadows", typeof(bool), typeof(PageEdgeShadow),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    public static void SetShowShadows(DependencyObject target, bool value) => target.SetValue(ShowShadowsProperty, value);
    public static bool GetShowShadows(DependencyObject target) => (bool)target.GetValue(ShowShadowsProperty);

    private static readonly Brush Bottom = Fade(new Point(0, 1));
    private static readonly Brush Right = Fade(new Point(1, 0));

    private static Brush Fade(Point end)
    {
        var brush = new LinearGradientBrush(Color.FromArgb(80, 0, 0, 0), Colors.Transparent, new Point(0, 0), end);
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth - 2, height = ActualHeight - 3;
        if (!GetShowShadows(this) || width < 2 || height < 2) return;
        dc.DrawRectangle(Bottom, null, new Rect(1, height, width, 3));
        dc.DrawRectangle(Right, null, new Rect(width, 1, 2, height - 1));
    }
}
