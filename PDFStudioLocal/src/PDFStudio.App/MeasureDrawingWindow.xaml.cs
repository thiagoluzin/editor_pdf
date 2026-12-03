using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Globalization;
using PDFStudio.App.Services;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

public partial class MeasureDrawingWindow : Window
{
    private readonly string _source;
    private readonly int _page;
    private readonly PageGeometry _geometry;
    private readonly int _radius;
    private readonly List<PdfPoint> _points = [];
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy;
    private MeasurementType Mode => (MeasurementType)Kind.SelectedIndex;
    private bool SettingScale => Mode is MeasurementType.Calibration or MeasurementType.ScaleRatio;
    private int ReferencePoints => Mode == MeasurementType.ScaleRatio ? 0 : 2;
    internal DrawingMeasurement Measurement => SettingScale
        ? new(Mode, _points.Take(ReferencePoints).ToArray(), ReadScale()) : new(Mode, _points.ToArray());

    internal MeasureDrawingWindow(BitmapSource frame, string source, int page, PageGeometry geometry, MeasuringPreferences? defaults = null)
    {
        InitializeComponent();
        _source = source;
        _page = page;
        _geometry = geometry;
        defaults ??= new();
        _radius = defaults.Radius;
        Snap.ItemsSource = MeasuringPreferences.SnapLabels;
        Snap.SelectedIndex = (int)defaults.Snap;
        Unit.ItemsSource = DrawingCalibration.Units;
        Unit.SelectedItem = defaults.Unit;
        Precision.ItemsSource = Enumerable.Range(0, 7);
        Precision.SelectedItem = defaults.Precision;
        PaperUnit.ItemsSource = DrawingCalibration.PaperUnits;
        PaperUnit.SelectedItem = DrawingCalibration.PaperUnits.Contains(defaults.Unit) ? defaults.Unit : "mm";
        PaperUnit.SelectionChanged += (_, _) => UpdateScaleControls();
        Kind.SelectionChanged += (_, _) => UpdateScaleControls();
        KnownDistance.TextChanged += (_, _) => UpdateScaleControls();
        Unit.SelectionChanged += (_, _) => UpdateScaleControls();
        Precision.SelectionChanged += (_, _) => UpdateScaleControls();
        LimitRegion.Checked += (_, _) => UpdateScaleControls();
        LimitRegion.Unchecked += (_, _) => UpdateScaleControls();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Paper.Width = geometry.PixelWidth;
        Paper.Height = geometry.PixelHeight;
        Preview.Source = frame;
        Title = $"Medir desenho · Página {page}";
        Closed += (_, _) => _lifetime.Cancel();
    }

    private double DisplayScale => Math.Max(.001, Math.Min(Fit.ActualWidth / Paper.Width, Fit.ActualHeight / Paper.Height));

    private DrawingCalibration? ReadScale()
    {
        var text = KnownDistance.Text.Trim().Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double length) ||
            Unit.SelectedItem is not string unit || Precision.SelectedItem is not int precision) return null;
        PdfRect? region = null;
        if (LimitRegion.IsChecked == true)
        {
            if (_points.Count != ReferencePoints + 2) return null;
            var a = _points[ReferencePoints];
            var b = _points[ReferencePoints + 1];
            region = PdfRect.FromEdges(a.X, a.Y, b.X, b.Y);
        }
        return new(length, unit, precision, region, Mode == MeasurementType.ScaleRatio ? PaperUnit.SelectedItem as string : null);
    }

    private void UpdateScaleControls()
    {
        bool calibrating = SettingScale;
        ScalePanel.Visibility = calibrating ? Visibility.Visible : Visibility.Collapsed;
        bool regional = LimitRegion.IsChecked == true;
        RatioPanel.Visibility = Mode == MeasurementType.ScaleRatio ? Visibility.Visible : Visibility.Collapsed;
        Paper.Cursor = Mode == MeasurementType.ScaleRatio && !regional ? Cursors.Arrow : Cursors.Cross;
        Apply.Content = calibrating ? regional ? "Aplicar escala à região" : "Aplicar escala à página" : "Inserir medida";
        Apply.IsEnabled = !_busy && Measurement.CanSave;
        if (!calibrating && _points.Count == 0) Status.Text = "Clique na página para marcar o primeiro ponto.";
        if (calibrating) Status.Text = _points.Count switch
        {
            0 when Mode == MeasurementType.Calibration => "Marque dois pontos cuja distância real você conhece.",
            1 when Mode == MeasurementType.Calibration => "Marque o segundo ponto.",
            _ when Mode == MeasurementType.Calibration && _points[0] == _points[1] => "Remova o último ponto e escolha uma posição diferente.",
            _ when regional && _points.Count == ReferencePoints => "Marque um canto da região que usará esta escala.",
            _ when regional && _points.Count == ReferencePoints + 1 => "Marque o canto oposto da região.",
            _ when regional && (_points[^2].X == _points[^1].X || _points[^2].Y == _points[^1].Y) => "Marque uma região com largura e altura.",
            _ when Mode == MeasurementType.ScaleRatio => $"Informe a distância real que corresponde a 1 {PaperUnit.SelectedItem} no papel.",
            _ when !Measurement.CanSave => "Informe a distância real entre os dois pontos e escolha a unidade.",
            _ => $"Novas medidas {(regional ? "nesta região" : "nesta página")} usarão a escala de {KnownDistance.Text.Trim()} {Unit.SelectedItem} entre os pontos."
        };
    }

    private async void Pick(object sender, MouseButtonEventArgs e) => await PickAsync(e.GetPosition(Paper));
    internal async Task PickAsync(Point position)
    {
        int maximum = SettingScale ? ReferencePoints + (LimitRegion.IsChecked == true ? 2 : 0) : Mode == MeasurementType.Distance ? 2 : 2048;
        if (_busy || _points.Count >= maximum) return;
        var pdf = _geometry.ToPoints(position.X, position.Y);
        var point = new PdfPoint(pdf.X, _geometry.HeightPt - pdf.Y);
        await ChangeAsync(async token =>
        {
            var found = await DrawingMeasurement.SnapAsync(_source, _page, point, (MeasurementSnap)Snap.SelectedIndex,
                Math.Min(10000, _radius / (DisplayScale * _geometry.Scale)), token);
            string kind = found.Kind switch { "endpoint" => "Extremidade", "midpoint" => "Ponto médio",
                "intersection" => "Cruzamento", "path" => "Traçado", _ => "Ponto livre" };
            await SetPointsAsync([.. _points, found.Point], kind + (found.Limited ? " · Busca de encaixes limitada nesta página" : ""), token);
        });
    }

    private async void Remove(object sender, RoutedEventArgs e)
    {
        if (_points.Count > 0) await ChangeAsync(token => SetPointsAsync(_points.Take(_points.Count - 1).ToArray(), "", token));
    }

    private async Task SetPointsAsync(IReadOnlyList<PdfPoint> next, string detail, CancellationToken token)
    {
        var measurement = new DrawingMeasurement((MeasurementType)Kind.SelectedIndex, next);
        string reading = next.Count < 2 || SettingScale ? "" : await measurement.ReadAsync(_source, _page, token);
        token.ThrowIfCancellationRequested();
        _points.Clear();
        _points.AddRange(next);
        var display = new PointCollection(next.Select(p =>
        {
            var pixel = _geometry.ToPixels(p.X, _geometry.HeightPt - p.Y);
            return new Point(pixel.X, pixel.Y);
        }));
        Marks.Children.Clear();
        double radius = 4 / DisplayScale;
        if (display.Count > 1 && Mode != MeasurementType.ScaleRatio)
        {
            var line = new Polyline { Points = new PointCollection(Mode == MeasurementType.Calibration ? display.Take(2) : display),
                Stroke = Brushes.DodgerBlue, StrokeThickness = radius / 2 };
            if (measurement.Type == MeasurementType.Area && next.Count >= 3) line.Points.Add(display[0]);
            Marks.Children.Add(line);
        }
        if (SettingScale && LimitRegion.IsChecked == true && display.Count == ReferencePoints + 2)
        {
            var box = new Rect(display[ReferencePoints], display[ReferencePoints + 1]);
            Marks.Children.Add(new Rectangle { Width = box.Width, Height = box.Height, Stroke = Brushes.DodgerBlue,
                StrokeThickness = radius / 2, StrokeDashArray = [3, 2], RenderTransform = new TranslateTransform(box.X, box.Y) });
        }
        foreach (var p in display) Marks.Children.Add(new Ellipse { Width = radius * 2, Height = radius * 2, Fill = Brushes.DarkRed,
            Stroke = Brushes.White, StrokeThickness = radius / 3, RenderTransform = new TranslateTransform(p.X - radius, p.Y - radius) });
        Status.Text = next.Count == 0 ? "Clique na página para marcar o primeiro ponto." :
            string.Join(" · ", new[] { detail, $"{next.Count} ponto(s)", reading }.Where(s => s.Length > 0));
    }

    private async Task ChangeAsync(Func<CancellationToken, Task> change)
    {
        if (_busy) return;
        _busy = true;
        bool failed = false;
        Kind.IsEnabled = Snap.IsEnabled = Apply.IsEnabled = RemovePoint.IsEnabled = LimitRegion.IsEnabled = false;
        try { await change(_lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { failed = true; Status.Text = ex.Message; }
        finally
        {
            _busy = false;
            Kind.IsEnabled = _points.Count == 0;
            LimitRegion.IsEnabled = _points.Count <= ReferencePoints;
            Snap.IsEnabled = true;
            Apply.IsEnabled = Measurement.CanSave;
            RemovePoint.IsEnabled = _points.Count > 0;
            if (SettingScale && !failed) UpdateScaleControls();
        }
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!_busy && Measurement.CanSave) DialogResult = true;
    }
}
