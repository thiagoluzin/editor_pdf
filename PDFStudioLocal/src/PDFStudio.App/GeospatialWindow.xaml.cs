using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using PDFStudio.Analysis;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using Path = System.IO.Path;

namespace PDFStudio.App;

public partial class GeospatialWindow : Window
{
    private readonly string? _source;
    private readonly string? _document;
    private readonly HashSet<string> _protected;
    private readonly int _pages;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<MapPosition> _points = [];
    private GeospatialMap? _map;
    private int _page;
    private bool _busy;
    public string? SavedPath { get; private set; }

    public GeospatialWindow(string? source, string? document, int page, int pages, IEnumerable<string> openPaths)
    {
        InitializeComponent();
        _source = source;
        _document = document;
        _page = page;
        _pages = pages;
        _protected = openPaths.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (source is not null) _protected.Add(Path.GetFullPath(source));
        Loaded += async (_, _) => await LoadPage();
        Closed += (_, _) => _lifetime.Cancel();
    }

    private async Task LoadPage()
    {
        _points.Clear();
        _map = null;
        Drawing.Children.Clear();
        Preview.Source = null;
        Measurements.Text = "";
        PageLabel.Text = _pages == 0 ? "" : $"Página {_page} de {_pages}";
        RefreshButtons();
        if (_source is null) { Status.Text = "Importe uma imagem georreferenciada para criar um PDF."; return; }
        await Work(async token =>
        {
            var map = await GeospatialMap.OpenAsync(_source, _page, token);
            using var stream = new MemoryStream(await map.PreviewAsync(token));
            var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            bitmap.Freeze();
            _map = map;
            MapSurface.Width = bitmap.PixelWidth;
            MapSurface.Height = bitmap.PixelHeight;
            Preview.Source = bitmap;
            Status.Text = $"{map.CoordinateSystem}. Clique no mapa para marcar e medir.";
        });
    }

    private bool CanLeavePage() => _points.Count == 0 || MessageBox.Show(this,
        "Descartar os pontos desta página para mudar de página?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    private async void Back(object sender, RoutedEventArgs e) { if (_page > 1 && CanLeavePage()) { _page--; await LoadPage(); } }
    private async void Forward(object sender, RoutedEventArgs e) { if (_page < _pages && CanLeavePage()) { _page++; await LoadPage(); } }
    private async void Pick(object sender, MouseButtonEventArgs e)
    {
        if (_map is not { } map) return;
        var p = e.GetPosition(MapSurface);
        await Work(async token => await Add(await map.ReadAsync(p.X / MapSurface.Width * map.Width, p.Y / MapSurface.Height * map.Height, token), token));
    }

    private async void Locate(object sender, RoutedEventArgs e)
    {
        if (_map is not { } map) return;
        await Work(async token => await Add(await map.LocateAsync(ParseAngle(LongitudeInput.Text, false), ParseAngle(LatitudeInput.Text, true), token), token));
    }

    internal static double ParseAngle(string value, bool latitude)
    {
        string text = value.Trim().ToUpperInvariant().Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) &&
            double.IsFinite(number) && Math.Abs(number) <= (latitude ? 90 : 180)) return number;
        var match = Regex.Match(text, """^([+-]?\d{1,3}(?:\.\d+)?)\s*°?\s*(?:(\d{1,2}(?:\.\d+)?)\s*['′]\s*)?(?:(\d{1,2}(?:\.\d+)?)\s*["″]\s*)?([NSEWLO]?)$""",
            RegexOptions.CultureInvariant);
        if (match.Success)
        {
            double Part(int index) => match.Groups[index].Length == 0 ? 0 : double.Parse(match.Groups[index].Value, CultureInfo.InvariantCulture);
            string direction = match.Groups[4].Value;
            bool negative = text.StartsWith('-') || direction is "S" or "W" or "O";
            double degrees = Math.Abs(Part(1)), minutes = Part(2), seconds = Part(3);
            double absolute = degrees + minutes / 60 + seconds / 3600;
            if ((direction.Length == 0 || (latitude ? "NS" : "EWLO").Contains(direction, StringComparison.Ordinal)) &&
                !(text.StartsWith('-') && direction is "N" or "E" or "L") && minutes < 60 && seconds < 60 &&
                absolute <= (latitude ? 90 : 180)) return negative ? -absolute : absolute;
        }
        throw new FormatException(latitude ? "Latitude inválida. Exemplo: 23°30′0″S." : "Longitude inválida. Exemplo: 46°39′0″O.");
    }

    private async Task Add(MapPosition point, CancellationToken token)
    {
        var next = _points.Append(point).ToArray();
        var measure = await GeospatialMap.MeasureAsync(next, token);
        _points.Add(point);
        LatitudeInput.Text = point.Latitude.ToString("F7", CultureInfo.CurrentCulture);
        LongitudeInput.Text = point.Longitude.ToString("F7", CultureInfo.CurrentCulture);
        Draw(measure);
        Status.Text = $"Ponto {_points.Count} · latitude {LatitudeInput.Text}° · longitude {LongitudeInput.Text}° (WGS 84)";
    }

    private async void RemoveLast(object sender, RoutedEventArgs e)
    {
        if (_points.Count == 0) return;
        await Work(async token =>
        {
            var next = _points.Take(_points.Count - 1).ToArray();
            var measure = await GeospatialMap.MeasureAsync(next, token);
            _points.RemoveAt(_points.Count - 1);
            Draw(measure);
            Status.Text = $"{_points.Count} ponto(s) no mapa.";
        });
    }

    private void Draw(MapMeasurement measure)
    {
        if (_map is null) return;
        Drawing.Children.Clear();
        var vertices = new PointCollection(_points.Select(p => new Point(p.X / _map.Width * MapSurface.Width, p.Y / _map.Height * MapSurface.Height)));
        double size = Math.Clamp(Math.Max(MapSurface.Width, MapSurface.Height) / 140, 1.4, 10);
        if (vertices.Count > 1) Drawing.Children.Add(new Polyline { Points = vertices, Stroke = Brushes.DodgerBlue, StrokeThickness = size / 2 });
        foreach (var p in vertices)
        {
            var dot = new Ellipse { Width = size, Height = size, Fill = Brushes.Crimson, Stroke = Brushes.White, StrokeThickness = size / 7 };
            Canvas.SetLeft(dot, p.X - size / 2); Canvas.SetTop(dot, p.Y - size / 2); Drawing.Children.Add(dot);
        }
        Measurements.Text = _points.Count < 2 ? "" : $"Trajeto {measure.LengthMetres:N2} m" +
            (_points.Count >= 3 ? $"    Perímetro {measure.PerimeterMetres:N2} m    Área {measure.AreaSquareMetres:N2} m²" : "");
    }

    private string? ChooseOutput(string filter, string extension, string name)
    {
        var picker = new SaveFileDialog { Filter = filter, DefaultExt = extension, AddExtension = true, FileName = name };
        if (picker.ShowDialog(this) != true) return null;
        if (!_protected.Contains(Path.GetFullPath(picker.FileName))) return picker.FileName;
        Status.Text = "Escolha um nome diferente dos documentos abertos.";
        return null;
    }

    private async void Import(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Imagens georreferenciadas|*.tif;*.tiff;*.jp2;*.j2k" };
        if (picker.ShowDialog(this) != true) return;
        string? target = ChooseOutput("PDF|*.pdf", ".pdf", Path.GetFileNameWithoutExtension(picker.FileName) + ".pdf");
        if (target is null) return;
        await Work(async token => { await GeospatialMap.ImportAsync(picker.FileName, target, token); SavedPath = target; DialogResult = true; });
    }

    private async void ExportGeoJson(object sender, RoutedEventArgs e)
    {
        var file = ChooseOutput("Pontos GeoJSON|*.geojson", ".geojson", "pontos.geojson");
        if (file is null) return;
        await Work(async token =>
        {
            var stage = Path.Combine(Path.GetDirectoryName(file)!, $".pdfstudio-{Guid.NewGuid():N}.geojson");
            try { await File.WriteAllTextAsync(stage, GeospatialMap.ExportPoints(_points), token); token.ThrowIfCancellationRequested(); File.Move(stage, file, true); }
            finally { File.Delete(stage); }
            Status.Text = $"Pontos gravados em {file}.";
        });
    }

    private async void SaveMarked(object sender, RoutedEventArgs e)
    {
        if (_map is not { } map || _source is null) return;
        var target = ChooseOutput("PDF|*.pdf", ".pdf", Path.GetFileNameWithoutExtension(_document) + "-pontos.pdf");
        if (target is null) return;
        await Work(async token =>
        {
            await SaveMarkers(_source, target, _page, map, _points.ToArray(), token);
            SavedPath = target;
            DialogResult = true;
        });
    }

    internal static async Task SaveMarkers(string source, string target, int page, GeospatialMap map,
        IReadOnlyList<MapPosition> points, CancellationToken token)
    {
        string stage = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, $".pdfstudio-{Guid.NewGuid():N}.pdf");
        try
        {
            await Task.Run(() =>
            {
                var model = new PdfAnalyzer().Analyze(source).Pages[page - 1];
                foreach (var point in points)
                {
                    token.ThrowIfCancellationRequested();
                    var p = TextObjectHitTester.MediaPoint(model, point.X / map.Width, point.Y / map.Height);
                    var note = PdfAnnotationEngine.CreateStickyNote(model.PageIndex, p.X, p.Y,
                        FormattableString.Invariant($"WGS 84: {point.Latitude:F7}, {point.Longitude:F7}"));
                    note.Bounds = note.Bounds with { Width = 12, Height = 12 };
                    model.Annotations.Add(note);
                }
                new IncrementalPatchWriter().ApplyPageOverlaysAndOutlines(source, stage, [model]);
            }, token);
            _ = await GeospatialMap.OpenAsync(stage, page, token);
            token.ThrowIfCancellationRequested();
            File.Move(stage, target, true);
        }
        finally { File.Delete(stage); }
    }

    private async Task Work(Func<CancellationToken, Task> action)
    {
        if (_busy) return;
        _busy = true;
        Workspace.IsEnabled = false;
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { _busy = false; Workspace.IsEnabled = true; RefreshButtons(); }
    }

    private void RefreshButtons()
    {
        Previous.IsEnabled = _page > 1; Next.IsEnabled = _page < _pages;
        Search.IsEnabled = _map is not null;
        UndoPoint.IsEnabled = Export.IsEnabled = Mark.IsEnabled = _points.Count > 0;
    }
}
