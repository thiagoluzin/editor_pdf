using PDFStudio.Core.Pdf;

namespace PDFStudio.App.Services;

internal sealed record MeasuringPreferences(MeasurementSnap Snap = MeasurementSnap.All, int Radius = 8,
    string Unit = "cm", int Precision = 2)
{
    internal static IReadOnlyList<string> SnapLabels { get; } =
        ["Todos os elementos", "Extremidade", "Ponto médio", "Cruzamento", "Traçado", "Ponto livre"];
}
