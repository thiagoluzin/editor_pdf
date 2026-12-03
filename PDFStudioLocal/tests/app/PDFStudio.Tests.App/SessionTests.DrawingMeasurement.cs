using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.Core.Pdf;
using PDFStudio.Tests.Unit.Support;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ASpecifiedDrawingRatioAppliesToTheChosenRegionOrWholeSheet(bool region) => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        var outside = new DrawingMeasurement(MeasurementType.Distance, [new(15, 20), new(87, 20)]);
        var inside = outside with { Points = [new(105,100), new(177,100)] };
        var previous = await outside.ReadAsync(f.Source, 1, default);
        Exception? failed = null;
        await f.Vm.MeasureDrawingAsync((frame, source, page, geometry) =>
        {
            var w = new MeasureDrawingWindow(frame, source, page, geometry, new(Snap: MeasurementSnap.None)) { Left = -16000, ShowInTaskbar = false };
            w.ContentRendered += async (_, _) =>
            {
                try
                {
                    w.Kind.SelectedIndex = (int)MeasurementType.ScaleRatio;
                    w.PaperUnit.SelectedItem = "mm";
                    w.KnownDistance.Text = "100";
                    w.Unit.SelectedItem = "mm";
                    w.Precision.SelectedItem = 1;
                    Assert.True(w.Apply.IsEnabled);
                    if (region)
                    {
                        w.LimitRegion.IsChecked = true;
                        Assert.False(w.Apply.IsEnabled);
                        await w.PickAsync(new(100, 50));
                        await w.PickAsync(new(200, 150));
                        Assert.True(w.Apply.IsEnabled);
                    }
                    w.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { failed = ex; w.Close(); }
            };
            return w.ShowDialog() == true ? w.Measurement : null;
        });
        if (failed != null) throw failed;
        Assert.Contains("Escala calibrada", f.Vm.StatusText);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal("2540.0 mm", await inside.ReadAsync(f.Source, 1, default));
        Assert.Equal(region ? previous : "2540.0 mm", await outside.ReadAsync(f.Source, 1, default));
    });

    [Fact]
    public Task CalibratingTwoPointsPersistsTheChosenScaleAndPreservesOlderMeasurements() => Sta(async () =>
    {
        await using var profile = new Fixture();
        string config = Path.Combine(profile.Folder, "medicao.json");
        File.WriteAllText(config, """{"MeasuringRadius":"antigo","MeasuringSnap":"desconhecido","MeasuringUnit":false}""");
        var history = new DocumentHistory(config);
        await using var f = new Fixture(history);
        Assert.Equal(new MeasuringPreferences(), f.Vm.MeasuringDefaults);
        var settings = new DocumentPreferencesWindow(history) { Left = -16000, ShowInTaskbar = false };
        Exception? failed = null;
        settings.ContentRendered += (_, _) =>
        {
            try
            {
                settings.MeasureSnap.SelectedIndex = (int)MeasurementSnap.None;
                settings.CalibrationUnit.SelectedItem = "m";
                settings.CalibrationPrecision.Text = "3";
                settings.SnapRadius.Text = "0";
                settings.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(settings.MeasuringTab, settings.Categories.SelectedItem);
                settings.SnapRadius.Text = "12";
                settings.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { failed = ex; settings.Close(); }
        };
        Assert.True(settings.ShowDialog());
        if (failed != null) throw failed;
        var expected = new MeasuringPreferences(MeasurementSnap.None, 12, "m", 3);
        Assert.Equal(expected, f.Vm.MeasuringDefaults);
        Assert.Equal(expected, new DocumentHistory(config).Read().Measuring);

        static byte[] B(string text) => Encoding.ASCII.GetBytes(text);
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 300 200] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Resources << >> >>")), (4,B("<< /Type /Page /Parent 2 0 R /Resources << >> >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var sample = new DrawingMeasurement(MeasurementType.Distance, [new(20,20), new(70,20)]);
        var before = await sample.ReadAsync(f.Source, 1, default);
        await f.Vm.MeasureDrawingAsync((_, _, _, _) => sample);
        Assert.True(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        await f.Vm.MeasureDrawingAsync((frame, source, page, geometry) =>
        {
            var w = new MeasureDrawingWindow(frame, source, page, geometry, f.Vm.MeasuringDefaults) { Left = -16000, ShowInTaskbar = false };
            w.ContentRendered += async (_, _) =>
            {
                try
                {
                    w.Kind.SelectedIndex = (int)MeasurementType.Calibration;
                    Assert.Equal((int)MeasurementSnap.None, w.Snap.SelectedIndex);
                    Assert.Equal("m", w.Unit.SelectedItem);
                    Assert.Equal(3, w.Precision.SelectedItem);
                    await w.PickAsync(new(20,20));
                    await w.PickAsync(new(120,20));
                    Assert.False(w.Apply.IsEnabled);
                    w.KnownDistance.Text = "0";
                    Assert.False(w.Apply.IsEnabled);
                    w.KnownDistance.Text = "12,75";
                    Assert.True(w.Apply.IsEnabled);
                    w.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { failed = ex; w.Close(); }
            };
            return w.ShowDialog() == true ? w.Measurement : null;
        });
        if (failed != null) throw failed;
        Assert.Contains("Escala calibrada", f.Vm.StatusText);
        await f.Vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(before, await sample.ReadAsync(f.Vm.Viewer!.SourcePath, 1, default));
        await f.Vm.RedoCommand.ExecuteAsync(null);
        Assert.Equal("6.375 m", await sample.ReadAsync(f.Vm.Viewer!.SourcePath, 1, default));
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await f.Vm.MeasureDrawingAsync((_, _, _, _) => sample);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        Assert.Equal("6.375 m", await sample.ReadAsync(f.Source, 1, default));
        Assert.Equal(before, await sample.ReadAsync(f.Source, 2, default));
        var pdf = JsonNode.Parse(await ReadQpdfAsync("--json", f.Source))!;
        var labels = pdf["qpdf"]![1]!.AsObject().Select(o => o.Value?["value"]).OfType<JsonObject>()
            .Where(o => (string?)o["/Subtype"] == "/Line").Select(o => (string?)o["/Contents"]).ToArray();
        Assert.Equal(2, labels.Length);
        Assert.Contains("u:" + before, labels);
        Assert.Contains("u:6.375 m", labels);

        // A second calibration must take precedence over the viewport saved by the first.
        var recalibrated = Path.Combine(f.Folder, "segunda-escala.pdf");
        var scale = new DrawingMeasurement(MeasurementType.Calibration, [new(20,20), new(120,20)], new(40, "cm", 1));
        await scale.WriteAsync(f.Source, 1, recalibrated, "", default);
        Assert.Equal("20.0 cm", await sample.ReadAsync(recalibrated, 1, default));
        Assert.Equal("6.375 m", await sample.ReadAsync(f.Source, 1, default));

        f.Vm.Viewer!.ViewRotation = 90;
        await f.Vm.MeasureDrawingAsync((frame, source, page, geometry) =>
        {
            var w = new MeasureDrawingWindow(frame, source, page, geometry, expected) { Left = -16000, ShowInTaskbar = false };
            w.ContentRendered += async (_, _) =>
            {
                try
                {
                    w.Kind.SelectedIndex = (int)MeasurementType.Calibration;
                    w.LimitRegion.IsChecked = true;
                    w.KnownDistance.Text = "40";
                    w.Unit.SelectedItem = "cm";
                    w.Precision.SelectedItem = 1;
                    async Task Pick(double x, double y)
                    {
                        var p = geometry.ToPixels(x, geometry.HeightPt - y);
                        await w.PickAsync(new(p.X, p.Y));
                    }
                    await Pick(100, 50);
                    await Pick(200, 50);
                    Assert.False(w.Apply.IsEnabled);
                    await Pick(210, 140);
                    await Pick(100, 50);
                    Assert.Equal(new PdfRect(100,50,110,90), w.Measurement.Calibration?.Region);
                    Assert.True(w.Apply.IsEnabled);
                    w.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { failed = ex; w.Close(); }
            };
            return w.ShowDialog() == true ? w.Measurement : null;
        });
        if (failed != null) throw failed;
        await f.Vm.SaveCommand.ExecuteAsync(null);
        var inset = sample with { Points = [new(150, 90), new(200, 90)] };
        var outside = sample with { Points = [new(220, 90), new(270, 90)] };
        Assert.Equal("20.0 cm", await inset.ReadAsync(f.Source, 1, default));
        Assert.Equal("6.375 m", await outside.ReadAsync(f.Source, 1, default));
        Assert.Equal("6.375 m", await sample.ReadAsync(f.Source, 1, default));
    });

    [Fact]
    public Task SnappingADistanceOnARotatedViewSavesItsVectorEndpointsAndScale() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string paths = "1 w 20 120 m 120 120 l S 80 140 m 80 40 l S\n";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 160] /Resources << >> /Contents 4 0 R >>")),
            (4,B($"<< /Length {paths.Length} >>\nstream\n{paths}endstream"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        vm.Viewer!.ViewRotation = 90;
        Exception? failure = null;
        await vm.MeasureDrawingAsync((frame, source, page, geometry) =>
        {
            var picker = new MeasureDrawingWindow(frame, source, page, geometry) { Left = -16000, ShowInTaskbar = false };
            picker.ContentRendered += async (_, _) =>
            {
                try
                {
                    foreach (var (mode, x, y, expected) in new[] {
                        (MeasurementSnap.Midpoint, 70.5, 40.5, new PdfPoint(70,40)),
                        (MeasurementSnap.Path, 55d, 40.5, new PdfPoint(55,40)),
                        (MeasurementSnap.All, 190d, 110d, new PdfPoint(190,110)) })
                    {
                        picker.Snap.SelectedIndex = (int)mode;
                        var p = geometry.ToPixels(x, 160 - y);
                        await picker.PickAsync(new Point(p.X, p.Y));
                        Assert.Equal(expected, Assert.Single(picker.Measurement.Points));
                        Assert.False(picker.Apply.IsEnabled);
                        picker.RemovePoint.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Empty(picker.Measurement.Points);
                    }
                    picker.Snap.SelectedIndex = (int)MeasurementSnap.Endpoint;
                    await picker.PickAsync(new Point(119.5, 20.5));
                    picker.Snap.SelectedIndex = (int)MeasurementSnap.Intersection;
                    await picker.PickAsync(new Point(120.5, 80.5));
                    Assert.Equal(new PdfPoint[] {new(20,40), new(80,40)}, picker.Measurement.Points);
                    Assert.Contains("0.83 in", picker.Status.Text);
                    Assert.True(picker.Apply.IsEnabled);
                    picker.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception e) { failure = e; picker.Close(); }
            };
            return picker.ShowDialog() == true ? picker.Measurement : null;
        });
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        Assert.True(vm.HasUnsavedEdits, vm.StatusText);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits);
        await vm.RedoCommand.ExecuteAsync(null);
        Assert.Equal(original, File.ReadAllBytes(f.Source));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        var dump = JsonNode.Parse(await ReadQpdfAsync("--json", f.Source))!;
        var annotation = Assert.Single(dump["qpdf"]![1]!.AsObject().Select(e => e.Value?["value"]),
            v => v is JsonObject && (string?)v["/Subtype"] == "/Line")!;
        Assert.Equal(new double[] {20,120,80,120}, annotation["/L"]!.AsArray().Select(n => (double)n!));
        Assert.NotNull(annotation["/Measure"]);
    });

    [Theory]
    [InlineData(MeasurementType.Perimeter, "/PolyLine", "60.00 cm")]
    [InlineData(MeasurementType.Area, "/Polygon", "450.00 cm^2")]
    public Task MeasuringAScaledRotatedPageKeepsItsVerticesAndAuthorsUnits(MeasurementType type, string subtype, string reading) => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string viewport = "/VP [<< /Type /Viewport /BBox [10 10 220 150] /Measure << /Type /Measure /Subtype /RL /R (1 pt = 0.5 cm) /X [<< /Type /NumberFormat /C 0.5 /U (cm) /D 100 >>] /D [<< /C 1 /U (cm) /D 100 >>] /A [<< /C 1 /U (cm^2) /D 100 >>] >> >>]";
        var original = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")), (2,B("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3,B($"<< /Type /Page /Parent 2 0 R /Rotate 90 /MediaBox [0 0 240 160] /CropBox [10 10 220 150] /Resources << >> {viewport} >>"))]);
        File.WriteAllBytes(f.Source, original);
        await f.Open();
        var vm = f.Vm;
        Exception? failure = null;
        await vm.MeasureDrawingAsync((frame, source, page, geometry) =>
        {
            var picker = new MeasureDrawingWindow(frame, source, page, geometry) { Left = -16000, ShowInTaskbar = false };
            picker.ContentRendered += async (_, _) =>
            {
                try
                {
                    Assert.Equal(140, geometry.WidthPt);
                    Assert.Equal(210, geometry.HeightPt);
                    picker.Kind.SelectedIndex = (int)type;
                    picker.Snap.SelectedIndex = (int)MeasurementSnap.None;
                    await picker.PickAsync(new(110,10));
                    await picker.PickAsync(new(110,70));
                    Assert.Equal(type == MeasurementType.Perimeter, picker.Apply.IsEnabled);
                    await picker.PickAsync(new(50,70));
                    Assert.Contains(reading, picker.Status.Text);
                    picker.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception e) { failure = e; picker.Close(); }
            };
            return picker.ShowDialog() == true ? picker.Measurement : null;
        });
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        Assert.True(vm.HasUnsavedEdits, vm.StatusText);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedEdits, vm.StatusText);
        var dump = JsonNode.Parse(await ReadQpdfAsync("--json", f.Source))!;
        var saved = Assert.Single(dump["qpdf"]![1]!.AsObject().Select(e => e.Value?["value"]),
            v => v is JsonObject && (string?)v["/Subtype"] == subtype)!;
        Assert.Equal("u:" + reading, (string?)saved["/Contents"]);
        Assert.Equal("u:" + vm.CommentAuthor, (string?)saved["/T"]);
        Assert.Equal(new double[] {20,120,80,120,80,60}, saved["/Vertices"]!.AsArray().Select(p => (double)p!));
    });
}
