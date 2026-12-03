using System.Text.Json.Nodes;

namespace PDFStudio.Core.Pdf;

public enum MeasurementSnap { All, Endpoint, Midpoint, Intersection, Path, None }
public enum MeasurementType { Distance, Perimeter, Area, Calibration, ScaleRatio }

public sealed record DrawingCalibration(double Distance, string Unit, int Precision, PdfRect? Region = null, string? PaperUnit = null)
{
    public static IReadOnlyList<string> Units { get; } = ["mm", "cm", "m", "km", "in", "ft", "yd", "mi", "pt"];
    public static IReadOnlyList<string> PaperUnits { get; } = ["mm", "cm", "in", "pt"];
    public bool Valid => double.IsFinite(Distance) && Distance > 0 && Units.Contains(Unit) && Precision is >= 0 and <= 6 &&
        (Region is null || Region is { Width: > 0, Height: > 0 } r && double.IsFinite(r.Left) &&
            double.IsFinite(r.Top) && double.IsFinite(r.Right) && double.IsFinite(r.Bottom));
}

public sealed record DrawingMeasurement(MeasurementType Type, IReadOnlyList<PdfPoint> Points, DrawingCalibration? Calibration = null)
{
    public bool CanSave => Type switch
    {
        MeasurementType.Distance => Points.Count == 2,
        MeasurementType.Perimeter => Points.Count >= 2,
        MeasurementType.Area => Points.Count >= 3,
        MeasurementType.Calibration => Points.Count == 2 && Points[0] != Points[1] && Calibration?.Valid == true,
        MeasurementType.ScaleRatio => Calibration is { Valid: true, PaperUnit: { } u } && DrawingCalibration.PaperUnits.Contains(u),
        _ => false
    };

    public static async Task<(PdfPoint Point, string? Kind, bool Limited)> SnapAsync(string source, int page,
        PdfPoint point, MeasurementSnap mode, double tolerance, CancellationToken token)
    {
        if (mode == MeasurementSnap.None) return (point, null, false);
        var args = new JsonObject { ["doc"] = 1, ["page"] = page, ["at"] = new JsonArray(point.X, point.Y),
            ["tolerance"] = tolerance, ["endpoints"] = mode is MeasurementSnap.All or MeasurementSnap.Endpoint,
            ["midpoints"] = mode is MeasurementSnap.All or MeasurementSnap.Midpoint,
            ["intersections"] = mode is MeasurementSnap.All or MeasurementSnap.Intersection,
            ["paths"] = mode is MeasurementSnap.All or MeasurementSnap.Path };
        var reply = await PdfCraftCommands.OnDocumentAsync(source,
            [new JsonObject { ["tool"] = "measure_snap", ["args"] = args }], null, token).ConfigureAwait(false);
        var snap = reply["snap"];
        var final = snap?["point"] is JsonArray xy ? new PdfPoint((double)xy[0]!, (double)xy[1]!) : point;
        return (final, (string?)snap?["kind"], (bool?)reply["truncated"] == true || (bool?)reply["intersection_limited"] == true);
    }

    private async Task<JsonNode> RunAsync(string source, int page, string? destination, string? author, CancellationToken token)
    {
        string kind = Type is MeasurementType.Calibration or MeasurementType.ScaleRatio ? "distance" : Type.ToString().ToLowerInvariant();
        var args = new JsonObject { ["doc"] = 1, ["page"] = page,
            ["points"] = new JsonArray(Points.Select(p => (JsonNode)new JsonArray(p.X, p.Y)).ToArray()) };
        if (destination is null) args["type"] = kind;
        else if (!string.IsNullOrWhiteSpace(author)) args["author"] = author;
        return await PdfCraftCommands.OnDocumentAsync(source,
            [new JsonObject { ["tool"] = destination is null ? "measure_info" : "measure_" + kind, ["args"] = args }],
            destination, token).ConfigureAwait(false);
    }

    public async Task<string> ReadAsync(string source, int page, CancellationToken token) =>
        (string)(await RunAsync(source, page, null, null, token).ConfigureAwait(false))["reading"]!["label"]!;

    public Task WriteAsync(string source, int page, string destination, string author, CancellationToken token)
    {
        if (!CanSave) throw new InvalidOperationException("Selecione os pontos necessários para gravar a medida.");
        if (Type is MeasurementType.Calibration or MeasurementType.ScaleRatio && Calibration is { } scale)
        {
            var args = new JsonObject { ["doc"] = 1, ["page"] = page, ["unit"] = scale.Unit,
                ["distance"] = scale.Distance, ["precision"] = scale.Precision };
            if (Type == MeasurementType.ScaleRatio)
            {
                args["page_distance"] = 1;
                args["page_unit"] = scale.PaperUnit;
            }
            else args["points"] = new JsonArray(Points.Select(p => (JsonNode)new JsonArray(p.X, p.Y)).ToArray());
            if (scale.Region is { } r) args["rect"] = new JsonArray(r.Left, r.Top, r.Right, r.Bottom);
            return PdfCraftCommands.OnDocumentAsync(source,
                [new JsonObject { ["tool"] = "measure_scale", ["args"] = args }], destination, token);
        }
        return RunAsync(source, page, destination, author, token);
    }
}
