using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Etapa — estimar e corrigir inclinação (deskew).
/// A estimativa usa o método de perfil de projeção horizontal sobre a imagem
/// binarizada (texto em branco): a inclinação que maximiza a variância da
/// projeção por linha é a que deixa as linhas horizontais.
/// </summary>
public static class SkewStep
{
    /// <summary>
    /// Devolve o ângulo de correção (graus, anti-horário) que alinha o texto.
    /// Aplicar <see cref="Deskew"/> com esse valor deixa a página nivelada.
    /// </summary>
    public static double EstimateSkew(Mat src, double maxAngle = 15.0, CancellationToken ct = default)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        using var gray = ImageStats.EnsureGray(src);
        using var bin = ImageStats.ThresholdForeground(gray);

        // Estima em cópia reduzida (rápido); a correção final é aplicada na imagem cheia.
        int maxDim = Math.Max(bin.Width, bin.Height);
        double scale = maxDim > 1000 ? 1000.0 / maxDim : 1.0;
        using var work = scale < 1 ? Resize(bin, scale) : bin.Clone();

        int lo = (int)Math.Floor(-maxAngle);
        int hi = (int)Math.Ceiling(maxAngle);

        double best = lo;
        double bestScore = -1.0;
        for (int a = lo; a <= hi; a++)
        {
            ct.ThrowIfCancellationRequested();
            using var rot = ImageStats.RotateImage(work, a, Scalar.All(0));
            double s = ImageStats.HorizontalProjectionVariance(rot);
            if (s > bestScore)
            {
                bestScore = s;
                best = a;
            }
        }

        // Refina em passos de 0,5° em torno do melhor inteiro.
        double bestFine = best;
        double bestFineScore = bestScore;
        for (double a = best - 1.0; a <= best + 1.0 + 1e-9; a += 0.5)
        {
            ct.ThrowIfCancellationRequested();
            using var rot = ImageStats.RotateImage(work, a, Scalar.All(0));
            double s = ImageStats.HorizontalProjectionVariance(rot);
            if (s > bestFineScore)
            {
                bestFineScore = s;
                bestFine = a;
            }
        }

        // Imagem sem texto (variância nula) -> não há inclinação para corrigir.
        if (bestFineScore < 1e-6)
            return 0.0;

        return bestFine;
    }

    /// <summary>
    /// Corrige a inclinação girando <paramref name="src"/> pelo ângulo de correção.
    /// </summary>
    public static Mat Deskew(Mat src, double angle, CancellationToken ct = default)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        ct.ThrowIfCancellationRequested();
        return ImageStats.RotateImage(src, angle, Scalar.All(255));
    }

    private static Mat Resize(Mat src, double scale)
    {
        var dst = new Mat();
        Cv2.Resize(src, dst, new Size(0, 0), scale, scale, InterpolationFlags.Area);
        return dst;
    }
}
