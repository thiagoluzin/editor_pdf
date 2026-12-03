using OpenCvSharp;

namespace PDFStudio.Imaging;

internal static class ScanCleanup
{
    internal static void Apply(Mat source, PreprocessOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.Channels() is not (1 or 3 or 4))
            throw new ArgumentException("A limpeza aceita imagens em cinza, RGB ou RGBA.", nameof(source));
        if (source.Depth() == MatType.CV_8U) { Apply8Bit(source, options, token); return; }
        if (source.Depth() != MatType.CV_16U)
            throw new ArgumentException("A limpeza aceita imagens com 8 ou 16 bits por canal.", nameof(source));
        using var working = new Mat();
        source.ConvertTo(working, MatType.CV_8U, 1.0 / 257);
        using var baseline = working.Clone();
        Apply8Bit(working, options, token);
        using var changed = new Mat();
        Cv2.Absdiff(working, baseline, changed);
        using var corrected = new Mat();
        working.ConvertTo(corrected, MatType.CV_16U, 257);
        corrected.CopyTo(source, changed);
    }

    private static void Apply8Bit(Mat source, PreprocessOptions options, CancellationToken token)
    {
        using var bgr = source.Channels() == 4 ? source.CvtColor(ColorConversionCodes.BGRA2BGR) : null;
        var color = bgr ?? source;
        if (options.RemoveTextHalos) TextHaloStep.Correct(color, token);
        if (options.RemoveEdgeShadows) EdgeShadowStep.Correct(color, token);
        if (options.RemovePaperBackground)
        {
            token.ThrowIfCancellationRequested();
            // Estimate the paper at low resolution so that letters do not enter the illumination field.
            double scale = Math.Min(1, 720.0 / Math.Max(color.Width, color.Height));
            using var paper = new Mat();
            Cv2.Resize(color, paper, new Size(Math.Max(1, (int)Math.Round(color.Width * scale)),
                Math.Max(1, (int)Math.Round(color.Height * scale))), interpolation: InterpolationFlags.Area);
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(19, 19));
            Cv2.MorphologyEx(paper, paper, MorphTypes.Close, kernel, borderType: BorderTypes.Replicate);
            Cv2.GaussianBlur(paper, paper, new Size(0, 0), 2, borderType: BorderTypes.Replicate);
            using var illumination = new Mat();
            Cv2.Resize(paper, illumination, color.Size(), interpolation: InterpolationFlags.Linear);
            using var gray = ImageStats.EnsureGray(illumination);
            using var lightPaper = new Mat();
            Cv2.Threshold(gray, lightPaper, 110, 255, ThresholdTypes.Binary);
            // A low channel value can belong to a saturated drawing; keep its ink.
            Cv2.Max(illumination, Scalar.All(110), illumination);
            using var normalized = new Mat();
            Cv2.Divide(color, illumination, normalized, 255);
            normalized.CopyTo(color, lightPaper);
        }
        if (options.RemoveIsolatedSpecks)
        {
            token.ThrowIfCancellationRequested();
            using var gray = ImageStats.EnsureGray(color);
            using var ink = new Mat();
            using var ring = new Mat(9, 9, MatType.CV_8UC1, Scalar.All(1));
            Cv2.MorphologyEx(gray, ink, MorphTypes.Close, ring);
            Cv2.Subtract(ink, gray, ink);
            Cv2.Threshold(ink, ink, 35, 255, ThresholdTypes.Binary);
            using (var center = new Mat(ring, new Rect(3, 3, 3, 3))) center.SetTo(Scalar.All(0));
            using var neighbours = new Mat();
            Cv2.Dilate(ink, neighbours, ring);
            Cv2.BitwiseNot(neighbours, neighbours);
            Cv2.BitwiseAnd(ink, neighbours, ink);
            using var median = new Mat();
            Cv2.MedianBlur(color, median, 3);
            median.CopyTo(color, ink);
        }
        if (options.ReduceHalftone)
        {
            token.ThrowIfCancellationRequested();
            using var smoothed = new Mat();
            Cv2.GaussianBlur(color, smoothed, new Size(0, 0), 1.6, borderType: BorderTypes.Replicate);
            using var gray = ImageStats.EnsureGray(smoothed);
            using var gradient = new Mat();
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
            Cv2.MorphologyEx(gray, gradient, MorphTypes.Gradient, kernel);
            using var flat = new Mat();
            Cv2.Threshold(gradient, flat, 42, 255, ThresholdTypes.BinaryInv);
            smoothed.CopyTo(color, flat);
        }
        token.ThrowIfCancellationRequested();
        if (bgr is not null) Cv2.MixChannels([bgr], [source], [0, 0, 1, 1, 2, 2]);
    }
}
