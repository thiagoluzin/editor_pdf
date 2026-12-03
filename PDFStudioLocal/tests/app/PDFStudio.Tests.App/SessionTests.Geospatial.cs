using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task LocalMapsConvertLocateMeasureExportAndRetainMarkers() => Sta(async () =>
    {
        using var f = new Fixture();
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PDFStudioLocal.slnx"))) dir = dir.Parent;
        string fixture = Path.Combine(dir!.FullName, "tests/app/PDFStudio.Tests.App/Fixtures/utm-sirgas23s");
        foreach (var extension in new[] { ".tif", ".jp2" })
        {
            await GeospatialMap.ImportAsync(fixture + extension, f.Other, default);
            var map = await GeospatialMap.OpenAsync(f.Other, 1, default);
            Assert.Contains("SIRGAS", map.CoordinateSystem);
            var center = await map.ReadAsync(50, 50, default);
            Assert.Equal(-23.5058631, center.Latitude, 6);
            Assert.Equal(-46.6600482, center.Longitude, 6);
            var found = await map.LocateAsync(center.Longitude, center.Latitude, default);
            Assert.Equal(50, found.X, 5);
            Assert.Equal(50, found.Y, 5);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => map.LocateAsync(0, 0, default));
        }
        var windowsMap = await GeospatialMap.OpenAsync(f.Other, 1, default);
        var marker = await windowsMap.ReadAsync(50, 50, default);
        var marked = Path.Combine(Path.GetDirectoryName(f.Other)!, "mapa-marcado.pdf");
        await GeospatialWindow.SaveMarkers(f.Other, marked, 1, windowsMap, [marker], default);
        using var pdf = PdfDocument.Open(marked);
        var note = Assert.Single(pdf.GetPage(1).GetAnnotations());
        Assert.Contains("-23.5058631", note.Content);
        Assert.Equal(50d, note.Rectangle.Left, 3);
        Assert.Equal(50d, note.Rectangle.Bottom, 3);
        var retained = await GeospatialMap.OpenAsync(marked, 1, default);
        Assert.Equal(marker, await retained.ReadAsync(50, 50, default));

        MapPosition[] square = [new(0, 0, 0, 0), new(0, 0, 1, 0), new(0, 0, 1, 1), new(0, 0, 0, 1)];
        var distance = await GeospatialMap.MeasureAsync(square[..2], default);
        Assert.Equal(111319.491, distance.LengthMetres, 3);
        var polygon = await GeospatialMap.MeasureAsync(square, default);
        Assert.Equal(443770.917, polygon.PerimeterMetres, 3);
        Assert.Equal(12308778361.47, polygon.AreaSquareMetres, 2);
        Assert.InRange(polygon.LengthMetres, 333000, 334000);
        var exported = JsonNode.Parse(GeospatialMap.ExportPoints([marker]))!["features"]![0]!["geometry"]!["coordinates"]!;
        Assert.Equal(marker.Longitude, (double)exported[0]!);
        Assert.Equal(marker.Latitude, (double)exported[1]!);
        Assert.Equal(-23.5, GeospatialWindow.ParseAngle("23°30′0″S", true));
        Assert.Throws<FormatException>(() => GeospatialWindow.ParseAngle("91°N", true));
        var window = new GeospatialWindow(f.Other, f.Other, 1, 1, [f.Other]) { Left = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            var timeout = DateTime.UtcNow.AddSeconds(20);
            var image = Assert.IsType<Image>(window.FindName("Preview"));
            while (image.Source is null && DateTime.UtcNow < timeout) await Task.Delay(40);
            Assert.NotNull(image.Source);
            Assert.Equal(100d, image.Source.Width);
        }
        finally { window.Close(); }
        var original = File.ReadAllBytes(f.Source);
        await Assert.ThrowsAsync<InvalidDataException>(() => GeospatialMap.ImportAsync(f.Source, marked, default));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        Assert.Equal(marker, await (await GeospatialMap.OpenAsync(marked, 1, default)).ReadAsync(50, 50, default));
    });
}
