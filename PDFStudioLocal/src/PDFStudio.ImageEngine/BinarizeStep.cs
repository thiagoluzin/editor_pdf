using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Etapa — binarizar (Otsu ou adaptativo). Se <paramref name="method"/> for
/// <see cref="BinarizeMethod.None"/>, devolve a imagem em cinza (clone).
/// </summary>
public static class BinarizeStep
{
    public static Mat Binarize(Mat src, BinarizeMethod method, CancellationToken ct = default)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        ct.ThrowIfCancellationRequested();
        using var gray = ImageStats.EnsureGray(src);

        if (method == BinarizeMethod.None)
            return gray.Clone();

        var dst = new Mat();
        if (method == BinarizeMethod.Adaptive)
        {
            Cv2.AdaptiveThreshold(
                gray, dst, 255, AdaptiveThresholdTypes.GaussianC,
                ThresholdTypes.Binary, 15, 10);
        }
        else // Otsu
        {
            Cv2.Threshold(gray, dst, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        }

        return dst;
    }
}
