using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Etapa 1 — converter para tons de cinza. Idempotente se já for cinza.
/// </summary>
public static class GrayscaleStep
{
    public static Mat ToGrayscale(Mat src)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        return ImageStats.EnsureGray(src);
    }
}
