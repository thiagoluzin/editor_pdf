using System.Text.Json;

namespace PDFStudio.OCR;

public sealed record OcrRecognitionProfile(string Id, string Title, string File, string Sha256)
{
    public static readonly OcrRecognitionProfile Default = new("latin-fast", "Português e idiomas latinos (rápido)",
        OcrModelSet.RecognitionFileName, OcrModelSet.ExpectedSha256[OcrModelSet.RecognitionFileName]);
    public static IReadOnlyList<OcrRecognitionProfile> All { get; } = Read();
    private static IReadOnlyList<OcrRecognitionProfile> Read()
    {
        using var json = typeof(OcrRecognitionProfile).Assembly.GetManifestResourceStream("PDFStudio.OCR.recognition-models.json")!;
        return [Default, .. JsonSerializer.Deserialize<OcrRecognitionProfile[]>(json)!];
    }
}
