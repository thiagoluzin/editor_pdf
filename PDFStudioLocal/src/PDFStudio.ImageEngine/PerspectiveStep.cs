using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Etapa opcional — corrigir perspectiva (contorno da folha).
/// Canny -> maior contorno de 4 vértices acima de 30% da área -> unwarp para
/// um retângulo. Se não achar uma folha clara, devolve a imagem inalterada
/// (clone) para não piorar o resultado.
/// </summary>
public static class PerspectiveStep
{
    public static (Mat Image, bool Corrected) Correct(Mat src, CancellationToken ct = default) => Correct(src, out _, ct);

    internal static (Mat Image, bool Corrected) Correct(Mat src, out double[]? inverse, CancellationToken ct)
    {
        inverse = null;
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        ct.ThrowIfCancellationRequested();
        using var gray = ImageStats.EnsureGray(src);
        using var edges = new Mat();
        Cv2.Canny(gray, edges, 50, 150);

        Cv2.FindContours(
            edges, out Point[][] contours, out _,
            RetrievalModes.List, ContourApproximationModes.ApproxSimple);

        Point2f[]? best = null;
        double bestArea = 0;
        foreach (var c in contours)
        {
            double area = Cv2.ContourArea(c);
            if (area < gray.Width * gray.Height * 0.3)
                continue;

            double peri = Cv2.ArcLength(c, true);
            Point[] approx = Cv2.ApproxPolyDP(c, 0.02 * peri, true);
            if (approx.Length != 4 || !Cv2.IsContourConvex(approx))
                continue;

            if (area > bestArea)
            {
                bestArea = area;
                best = Array.ConvertAll(approx, p => new Point2f(p.X, p.Y));
            }
        }

        if (best is null)
            return (src.Clone(), false);

        Point2f[] ordered = OrderCorners(best);
        if (ordered.Distinct().Count() != 4) return (src.Clone(), false);
        float w = Math.Max(Distance(ordered[0], ordered[1]), Distance(ordered[2], ordered[3]));
        float h = Math.Max(Distance(ordered[0], ordered[3]), Distance(ordered[1], ordered[2]));

        // Quadrilátero degenerado (folha "achatada"): warp daria uma imagem de
        // tamanho zero e o pipeline quebraria adiante. Melhor não corrigir.
        if (w < 1 || h < 1)
            return (src.Clone(), false);

        Point2f[] target =
        {
            new(0, 0), new(w, 0), new(w, h), new(0, h),
        };

        using var m = Cv2.GetPerspectiveTransform(ordered, target);
        using var reverse = Cv2.GetPerspectiveTransform(target, ordered);
        reverse.GetArray(out double[] coefficients);
        inverse = coefficients;
        var dst = new Mat();
        Cv2.WarpPerspective(src, dst, m, new Size((int)w, (int)h));
        return (dst, true);
    }

    private static Point2f[] OrderCorners(Point2f[] pts)
    {
        var bySum = pts.OrderBy(p => p.X + p.Y).ToArray();
        Point2f tl = bySum[0];
        Point2f br = bySum[3];
        var rest = new[] { bySum[1], bySum[2] }.OrderByDescending(p => p.X - p.Y).ToArray();
        Point2f tr = rest[0];
        Point2f bl = rest[1];
        return new[] { tl, tr, br, bl };
    }

    private static float Distance(Point2f a, Point2f b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }
}
