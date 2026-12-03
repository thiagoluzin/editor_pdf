namespace PDFStudio.App.Services;

public sealed class ScannerPreset
{
    private const int MaximizeQuality = 0x20000;
    private const int MinimizeSize = 0x10000;
    private const int Color = 1, Grayscale = 2, Text = 4;

    private ScannerPreset(string id, string label, int intent, int bias) =>
        (Id, Label, Intent, Bias) = (id, label, intent, bias);

    internal string Id { get; }
    public string Label { get; }
    internal int Intent { get; }
    internal int Bias { get; }

    public static IReadOnlyList<ScannerPreset> All { get; } = Array.AsReadOnly<ScannerPreset>([
        new("auto", "Automático", 0, MaximizeQuality),
        new("text", "Texto preto e branco", Text, MaximizeQuality),
        new("gray", "Escala de cinza", Grayscale, MaximizeQuality),
        new("color", "Cores em alta qualidade", Color, MaximizeQuality),
        new("compact", "Documento compacto", Grayscale, MinimizeSize)
    ]);

    internal static ScannerPreset FromId(string? id) => All.FirstOrDefault(preset => preset.Id == id) ?? All[0];
}
