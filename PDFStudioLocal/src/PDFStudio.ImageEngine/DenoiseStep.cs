using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Etapa — reduzir ruído (fastNlMeans, leve). Opera em tons de cinza.
/// </summary>
public static class DenoiseStep
{
    public static Mat Denoise(Mat src, double strength = 10.0, CancellationToken ct = default)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        ct.ThrowIfCancellationRequested();
        using var gray = ImageStats.EnsureGray(src);
        var dst = new Mat();
        Cv2.FastNlMeansDenoising(gray, dst, (float)strength, 7, 21);
        return dst;
    }
}
