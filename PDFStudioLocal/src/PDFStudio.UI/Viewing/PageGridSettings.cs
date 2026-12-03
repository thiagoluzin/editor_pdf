namespace PDFStudio.UI.Viewing;

public enum RulerUnit { Points, Millimeters, Centimeters, Inches }
public enum GuideColor { Cyan, Magenta, Green, Black }

public sealed record PageGridSettings(RulerUnit Unit = RulerUnit.Points, double SpacingPt = 18, GuideColor Color = GuideColor.Cyan)
{
    public static bool ValidSpacing(double points) => points is >= 0.1 and <= 1440;
    public static double PointsPerUnit(RulerUnit unit) => unit switch
    {
        RulerUnit.Millimeters => 72 / 25.4,
        RulerUnit.Centimeters => 72 / 2.54,
        RulerUnit.Inches => 72,
        _ => 1
    };
    public string Suffix => Unit switch { RulerUnit.Millimeters => "mm", RulerUnit.Centimeters => "cm", RulerUnit.Inches => "pol", _ => "pt" };
    public string FormatCoordinate(double points) => (points / PointsPerUnit(Unit)).ToString(
        Unit is RulerUnit.Inches or RulerUnit.Centimeters ? "0.00" : "0.0") + " " + Suffix;
}
