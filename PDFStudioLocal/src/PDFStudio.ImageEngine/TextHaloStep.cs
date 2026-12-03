using OpenCvSharp;

namespace PDFStudio.Imaging;

internal static class TextHaloStep
{
    private static readonly (int X, int Y)[] Samples =
        [(7, 0), (6, 3), (5, 5), (3, 6), (0, 7), (-3, 6), (-5, 5), (-6, 3),
         (-7, 0), (-6, -3), (-5, -5), (-3, -6), (0, -7), (3, -6), (5, -5), (6, -3)];

    internal static unsafe void Correct(Mat image, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var gray = ImageStats.EnsureGray(image);
        using var outer = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9));
        using var inner = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        using var edge = new Mat();
        Cv2.Dilate(gray, edge, outer);
        Cv2.Subtract(edge, gray, edge);
        Cv2.Threshold(edge, edge, 80, 255, ThresholdTypes.Binary);
        using var aroundInk = new Mat();
        using var protectedInk = new Mat();
        Cv2.Dilate(edge, aroundInk, outer);
        Cv2.Dilate(edge, protectedInk, inner);

        int channels = image.Channels(), width = image.Width, height = image.Height;
        long stride = image.Step(), maskStride = aroundInk.Step(), grayStride = gray.Step();
        var data = (byte*)image.Ptr(0);
        var mask = (byte*)aroundInk.Ptr(0);
        var shades = (byte*)gray.Ptr(0);
        Span<int> sums = stackalloc int[3], lows = stackalloc int[3], highs = stackalloc int[3];
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var band = (byte*)aroundInk.Ptr(y);
            var keep = (byte*)protectedInk.Ptr(y);
            var row = (byte*)image.Ptr(y);
            for (int x = 0; x < width; x++)
            {
                if (band[x] == 0 || keep[x] != 0) continue;
                // Only sample untouched paper outside the band. Require agreement between
                // samples to protect photographs, patterned paper and adjacent colored ink.
                int count = 0;
                sums.Clear();
                lows.Fill(255);
                highs.Clear();
                foreach (var (dx, dy) in Samples)
                {
                    int sx = x + dx, sy = y + dy;
                    if ((uint)sx >= width || (uint)sy >= height || mask[sy * maskStride + sx] != 0) continue;
                    if (shades[sy * grayStride + sx] < 105) continue;
                    var sample = data + sy * stride + sx * channels;
                    count++;
                    for (int c = 0; c < channels; c++)
                    {
                        lows[c] = Math.Min(lows[c], sample[c]);
                        highs[c] = Math.Max(highs[c], sample[c]);
                        sums[c] += sample[c];
                    }
                }
                if (count < 3) continue;
                var pixel = row + x * channels;
                int minShift = 255, maxShift = -255;
                bool uniform = true;
                for (int c = 0; c < channels; c++)
                {
                    uniform &= highs[c] - lows[c] <= 18;
                    sums[c] = (sums[c] + count / 2) / count;
                    int shift = sums[c] - pixel[c];
                    minShift = Math.Min(minShift, shift);
                    maxShift = Math.Max(maxShift, shift);
                }
                if (!uniform || maxShift - minShift > 16 || minShift < -80 || maxShift > 80 ||
                    (minShift < 6 && maxShift > -6)) continue;
                for (int c = 0; c < channels; c++) pixel[c] = (byte)sums[c];
            }
        }
    }
}
