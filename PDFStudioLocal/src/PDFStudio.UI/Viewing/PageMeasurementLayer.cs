using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PDFStudio.UI.Viewing;

public readonly record struct PageGuide(bool Vertical, double Position);

public sealed class PageMeasurementLayer : FrameworkElement
{
    public static readonly DependencyProperty GuidesProperty = Register<IReadOnlyList<PageGuide>>(nameof(Guides), Array.Empty<PageGuide>());
    public IReadOnlyList<PageGuide> Guides { get => (IReadOnlyList<PageGuide>)GetValue(GuidesProperty); set => SetValue(GuidesProperty, value); }
    public static readonly DependencyProperty ShowGuidesProperty = Register(nameof(ShowGuides), true);
    public bool ShowGuides { get => (bool)GetValue(ShowGuidesProperty); set => SetValue(ShowGuidesProperty, value); }
    public static readonly DependencyProperty ScaleProperty = Register(nameof(Scale), 1d);
    public static readonly DependencyProperty GridSettingsProperty = Register(nameof(GridSettings), new PageGridSettings());
    public PageGridSettings GridSettings { get => (PageGridSettings)GetValue(GridSettingsProperty); set => SetValue(GridSettingsProperty, value); }
    public static readonly DependencyProperty GridVisibleProperty = Register(nameof(GridVisible), false);
    public static readonly DependencyProperty RulersVisibleProperty = Register(nameof(RulersVisible), false);
    private static DependencyProperty Register<T>(string name, T value) => DependencyProperty.Register(
        name, typeof(T), typeof(PageMeasurementLayer), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Scale { get => (double)GetValue(ScaleProperty); set => SetValue(ScaleProperty, value); }
    public bool GridVisible { get => (bool)GetValue(GridVisibleProperty); set => SetValue(GridVisibleProperty, value); }
    public bool RulersVisible { get => (bool)GetValue(RulersVisibleProperty); set => SetValue(RulersVisibleProperty, value); }
    private static readonly Pen GridPen = FrozenPen(Color.FromArgb(105, 25, 108, 156));
    private static readonly Pen TickPen = FrozenPen(Colors.DarkSlateGray);
    private static readonly Pen[] GuidePens = [FrozenPen(Color.FromRgb(0, 138, 183)), FrozenPen(Colors.DarkMagenta),
        FrozenPen(Colors.ForestGreen), FrozenPen(Colors.Black)];
    private static readonly Typeface Face = new("Segoe UI");
    private static Pen FrozenPen(Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 1);
        pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Scale <= 0) return;
        var settings = GridSettings;
        var step = settings.SpacingPt * Scale;
        var width = ActualWidth;
        var height = ActualHeight;
        if (ShowGuides && Guides is { Count: > 0 } guides)
            foreach (var guide in guides)
            {
                double at = guide.Position * Scale;
                var pen = GuidePens[(int)settings.Color];
                if (guide.Vertical) dc.DrawLine(pen, new Point(at, 0), new Point(at, height));
                else dc.DrawLine(pen, new Point(0, at), new Point(width, at));
            }
        if (!GridVisible && !RulersVisible) return;
        // Limit drawing on exceptionally long pages and merge grid lines at very low zoom.
        int stride = Math.Max(1, (int)Math.Ceiling(Math.Max(4, Math.Max(width, height) / 2048) / step));
        if (GridVisible)
        {
            for (double x = 0; x < width; x += step * stride) dc.DrawLine(GridPen, new Point(x, 0), new Point(x, height));
            for (double y = 0; y < height; y += step * stride) dc.DrawLine(GridPen, new Point(0, y), new Point(width, y));
        }
        if (!RulersVisible) return;
        dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, width, 16));
        dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, 16, height));
        int major = stride * 4 * Math.Max(1, (int)Math.Ceiling(54 / (step * stride * 4)));
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var unitLabel = new FormattedText(settings.Suffix, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Face, 9, Brushes.DarkSlateGray, pixelsPerDip);
        dc.DrawText(unitLabel, new Point(1, 1));
        for (int i = stride; i * step < Math.Max(width, height); i += stride)
        {
            double at = i * step;
            bool numbered = i % major == 0;
            if (at < width) dc.DrawLine(TickPen, new Point(at, numbered ? 7 : 11), new Point(at, 16));
            if (at < height) dc.DrawLine(TickPen, new Point(numbered ? 7 : 11, at), new Point(16, at));
            if (!numbered) continue;
            var label = new FormattedText((i * settings.SpacingPt / PageGridSettings.PointsPerUnit(settings.Unit)).ToString("0.###", CultureInfo.CurrentCulture),
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 10, Brushes.Black, pixelsPerDip);
            if (at < width) dc.DrawText(label, new Point(at + 2, 0));
            if (at < height)
            {
                dc.PushTransform(new RotateTransform(-90, 0, at));
                dc.DrawText(label, new Point(2, at));
                dc.Pop();
            }
        }
    }
}
