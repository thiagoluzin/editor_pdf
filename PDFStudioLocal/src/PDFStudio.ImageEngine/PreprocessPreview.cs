using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Gera o par antes/depois (PNG) para o preview lado a lado da UI. O motor não
/// conhece WPF: devolve bytes, quem chamar converte para BitmapSource.
/// </summary>
public static class PreprocessPreview
{
    public static (byte[] Before, byte[] After) Generate(
        Mat src, PreprocessOptions options, CancellationToken ct = default)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        byte[] before = EncodePng(src);
        using var afterMat = ImagePreprocessor.Process(src, options, ct);
        byte[] after = EncodePng(afterMat);
        return (before, after);
    }

    private static byte[] EncodePng(Mat m) => m.ImEncode(".png");
}
