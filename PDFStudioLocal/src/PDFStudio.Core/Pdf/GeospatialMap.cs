using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Pdf;

public sealed record MapPosition(double X, double Y, double Longitude, double Latitude);
public sealed record MapMeasurement(double LengthMetres, double PerimeterMetres, double AreaSquareMetres);

/// <summary>Coordinates on the preview use GDAL pixel/line coordinates at 72 dpi, from the upper left.</summary>
public sealed class GeospatialMap
{
    private readonly string _dataset;
    private readonly ModelMatrix? _pixelToMap;
    private readonly (double X, double Y)[] _neatline;
    public int Width { get; }
    public int Height { get; }
    public string CoordinateSystem { get; }

    private GeospatialMap(string dataset, JsonNode metadata)
    {
        _dataset = dataset;
        var size = metadata["size"]!;
        Width = (int)size[0]!;
        Height = (int)size[1]!;
        var wkt = (string?)metadata["coordinateSystem"]?["wkt"] ?? (string?)metadata["gcps"]?["coordinateSystem"]?["wkt"];
        if (Width <= 0 || Height <= 0 || string.IsNullOrWhiteSpace(wkt))
            throw new InvalidDataException("A página não informa um sistema de coordenadas geográficas.");
        CoordinateSystem = wkt.Split('"').ElementAtOrDefault(1) ?? wkt;
        if (metadata["geoTransform"] is JsonArray { Count: 6 } transform)
            _pixelToMap = new((double)transform[1]!, (double)transform[4]!, (double)transform[2]!,
                (double)transform[5]!, (double)transform[0]!, (double)transform[3]!);
        else if (metadata["gcps"]?["gcpList"] is not JsonArray { Count: >= 3 })
            throw new InvalidDataException("Faltam pontos de controle para localizar este mapa.");
        var boundary = (string?)metadata["metadata"]?[""]?["NEATLINE"];
        _neatline = [];
        if (boundary is not null && _pixelToMap is { } affine && affine.TryInvert(out var inverse))
        {
            if (!boundary.StartsWith("POLYGON", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("O limite geográfico desta página não é um polígono simples.");
            var vertices = boundary[7..].Trim().Trim('(', ')').Split(',');
            _neatline = vertices.Select(pair => { var (x, y) = ParsePair(pair); return inverse.Transform(x, y); }).ToArray();
        }
    }

    public static async Task<GeospatialMap> OpenAsync(string path, int page, CancellationToken token)
    {
        if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));
        var dataset = $"PDF:{page}:{Path.GetFullPath(path)}";
        var metadata = await Run("gdalinfo", ["-json", "-noct", "-norat", "-if", "PDF", dataset], null, token);
        return new GeospatialMap(dataset, JsonNode.Parse(metadata)!);
    }

    public static async Task ImportAsync(string source, string destination, CancellationToken token)
    {
        string input = Path.GetFullPath(source), target = Path.GetFullPath(destination);
        if (string.Equals(input, target, StringComparison.OrdinalIgnoreCase)) throw new IOException("Escolha outro arquivo para o PDF.");
        var metadata = await Run("gdalinfo", ["-json", "-nomd", "-noct", "-norat", "-if", "GTiff", "-if", "JP2OpenJPEG", input], null, token);
        _ = new GeospatialMap(input, JsonNode.Parse(metadata)!);
        var stage = Path.Combine(Path.GetDirectoryName(target)!, $".pdfstudio-{Guid.NewGuid():N}.pdf");
        try
        {
            await Run("gdal_translate", ["-q", "-of", "PDF", "-co", "GEO_ENCODING=ISO32000", "-co", "DPI=72", input, stage], null, token);
            _ = await OpenAsync(stage, 1, token);
            token.ThrowIfCancellationRequested();
            File.Move(stage, target, true);
        }
        finally { File.Delete(stage); }
    }

    public async Task<MapPosition> ReadAsync(double x, double y, CancellationToken token)
    {
        CheckPixel(x, y);
        var (longitude, latitude) = await Transform(x, y, false, token);
        CheckCoordinates(longitude, latitude);
        return new(x, y, longitude, latitude);
    }

    public async Task<byte[]> PreviewAsync(CancellationToken token)
    {
        double scale = Math.Min(1, 1400d / Math.Max(Width, Height));
        string file = Path.Combine(Path.GetTempPath(), $"pdfstudio-map-{Guid.NewGuid():N}.png");
        try
        {
            await Run("gdal_translate", ["-q", "-of", "PNG", "-outsize",
                Math.Max(1, (int)Math.Round(Width * scale)).ToString(CultureInfo.InvariantCulture),
                Math.Max(1, (int)Math.Round(Height * scale)).ToString(CultureInfo.InvariantCulture), _dataset, file], null, token);
            return await File.ReadAllBytesAsync(file, token);
        }
        finally { File.Delete(file); }
    }

    public async Task<MapPosition> LocateAsync(double longitude, double latitude, CancellationToken token)
    {
        CheckCoordinates(longitude, latitude);
        var (x, y) = await Transform(longitude, latitude, true, token);
        CheckPixel(x, y);
        return new(x, y, longitude, latitude);
    }

    private async Task<(double X, double Y)> Transform(double x, double y, bool inverse, CancellationToken token)
    {
        List<string> args = ["-output_xy", "-t_srs", "EPSG:4326"];
        if (inverse) args.Add("-i");
        args.Add(_dataset);
        return ParsePair(await Run("gdaltransform", args, FormattableString.Invariant($"{x:R} {y:R}\n"), token));
    }

    private void CheckPixel(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < -1e-6 || y < -1e-6 || x > Width + 1e-6 || y > Height + 1e-6)
            throw new ArgumentOutOfRangeException(null, "O ponto está fora da página.");
        if (_neatline.Length == 0) return;
        bool inside = false;
        for (int i = 0, j = _neatline.Length - 1; i < _neatline.Length; j = i++)
        {
            var (ax, ay) = _neatline[i];
            var (bx, by) = _neatline[j];
            double dx = bx - ax, dy = by - ay;
            if (Math.Abs((x - ax) * dy - (y - ay) * dx) <= 1e-6 * Math.Max(1, double.Hypot(dx, dy)) &&
                x >= Math.Min(ax, bx) - 1e-6 && x <= Math.Max(ax, bx) + 1e-6 &&
                y >= Math.Min(ay, by) - 1e-6 && y <= Math.Max(ay, by) + 1e-6) return;
            if ((ay > y) != (by > y) && x < ax + (y - ay) * dx / dy) inside = !inside;
        }
        if (!inside) throw new ArgumentOutOfRangeException(null, "O ponto está fora do limite georreferenciado do mapa.");
    }

    private static void CheckCoordinates(double longitude, double latitude)
    {
        if (!double.IsFinite(longitude) || !double.IsFinite(latitude) || Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180)
            throw new ArgumentOutOfRangeException(null, "Confira a latitude (−90 a 90) e a longitude (−180 a 180).");
    }

    private static (double X, double Y) ParsePair(string text)
    {
        string[] parts = text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) || !double.IsFinite(x) || !double.IsFinite(y))
            throw new InvalidDataException("O motor geográfico não conseguiu transformar estas coordenadas.");
        return (x, y);
    }

    public static async Task<MapMeasurement> MeasureAsync(IReadOnlyList<MapPosition> points, CancellationToken token)
    {
        if (points.Count < 2) return new(0, 0, 0);
        var coordinates = points.Select(p => new[] { p.Longitude, p.Latitude }).ToArray();
        var features = new List<object> { Feature("LineString", coordinates) };
        if (points.Count >= 3) features.Add(Feature("Polygon", new[] { coordinates.Append(coordinates[0]).ToArray() }));
        string file = Path.Combine(Path.GetTempPath(), $"pdfstudio-measure-{Guid.NewGuid():N}.geojson");
        try
        {
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new { type = "FeatureCollection", name = "shape", features }), token);
            const string sql = "SELECT MAX(CASE WHEN kind='LineString' THEN ST_Length(geometry,1) ELSE 0 END) AS length, " +
                "MAX(CASE WHEN kind='Polygon' THEN ST_Perimeter(geometry,1) ELSE 0 END) AS perimeter, " +
                "MAX(CASE WHEN kind='Polygon' THEN ST_Area(geometry,1) ELSE 0 END) AS area FROM shape";
            var output = await Run("ogrinfo", ["-ro", "-json", "-features", "-nocount", "-noextent", "-dialect", "sqlite", "-sql", sql, file], null, token);
            var values = JsonNode.Parse(output)!["layers"]![0]!["features"]![0]!["properties"]!;
            return new((double)values["length"]!, (double)values["perimeter"]!, (double)values["area"]!);
        }
        finally { File.Delete(file); }
    }

    private static object Feature(string type, object coordinates) => new { type = "Feature", properties = new { kind = type }, geometry = new { type, coordinates } };

    public static string ExportPoints(IReadOnlyList<MapPosition> points) => JsonSerializer.Serialize(new
    {
        type = "FeatureCollection",
        features = points.Select((p, i) => new { type = "Feature", properties = new { ponto = i + 1 },
            geometry = new { type = "Point", coordinates = new[] { p.Longitude, p.Latitude } } })
    }, new JsonSerializerOptions { WriteIndented = true });

    internal static async Task<string> Run(string tool, IEnumerable<string> args, string? input, CancellationToken token)
    {
        string executable = BundledComponent.PathFor($"geospatial/{tool}.exe");
        string folder = Path.GetDirectoryName(executable)!;
        if (!File.Exists(executable)) throw new FileNotFoundException("O componente geográfico local está ausente.", executable);
        var info = new ProcessStartInfo(executable) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        info.Environment["GDAL_DATA"] = Path.Combine(folder, "gdal-data");
        info.Environment["PROJ_DATA"] = Path.Combine(folder, "maxrev.gdal.core.libshared");
        info.Environment["PROJ_NETWORK"] = "OFF";
        info.Environment["GDAL_PAM_ENABLED"] = "NO";
        info.Environment["GDAL_PDF_DPI"] = "72";
        foreach (var arg in args) info.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException("Falha ao iniciar o motor geográfico.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            if (input is not null) await process.StandardInput.WriteAsync(input.AsMemory(), token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync();
            throw;
        }
        await Task.WhenAll(output, error);
        if (process.ExitCode != 0) throw new InvalidDataException($"{tool} encerrou com código 0x{process.ExitCode:X8}. {error.Result.Trim()}");
        return output.Result;
    }
}
