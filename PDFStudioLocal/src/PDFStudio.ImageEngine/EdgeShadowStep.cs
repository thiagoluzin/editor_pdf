using OpenCvSharp;

namespace PDFStudio.Imaging;

internal static class EdgeShadowStep
{
    // Estimate the paper across the middle of each scan line. Ink occupies a minority of those samples.
    internal static unsafe void Correct(Mat color, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var gray = ImageStats.EnsureGray(color);
        double scale = Math.Min(1, 720.0 / Math.Max(gray.Width, gray.Height));
        using var small = new Mat();
        Cv2.Resize(gray, small, new Size(Math.Max(1, (int)Math.Round(gray.Width * scale)),
            Math.Max(1, (int)Math.Round(gray.Height * scale))), interpolation: InterpolationFlags.Area);
        small.GetArray(out byte[] pixels);
        var columns = Profile(small.Width, small.Height, (x, y) => pixels[y * small.Width + x]);
        var rows = Profile(small.Height, small.Width, (y, x) => pixels[y * small.Width + x]);
        var horizontal = Corrections(columns, color.Width);
        var vertical = Corrections(rows, color.Height);
        int channels = color.Channels();
        for (int y = 0; y < color.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = new Span<byte>((void*)color.Ptr(y), color.Width * channels);
            for (int x = 0; x < color.Width; x++)
            {
                var adjustment = horizontal[x].Difference > vertical[y].Difference ? horizontal[x] : vertical[y];
                if (adjustment.Difference <= 0) continue;
                for (int c = x * channels; c < (x + 1) * channels; c++)
                    row[c] = (byte)Math.Clamp(Math.Round(row[c] * adjustment.Gain + adjustment.Offset), 0, 255);
            }
        }
    }

    private static byte[] Profile(int length, int cross, Func<int, int, byte> pixel)
    {
        var result = new byte[length];
        int inset = cross / 10;
        var samples = new byte[cross - 2 * inset];
        for (int i = 0; i < length; i++)
        {
            for (int j = 0; j < samples.Length; j++) samples[j] = pixel(i, j + inset);
            Array.Sort(samples);
            result[i] = samples[(samples.Length - 1) * 3 / 4];
        }
        return result;
    }

    private readonly record struct Adjustment(double Gain, double Offset, double Difference);

    private static Adjustment[] Corrections(byte[] profile, int fullLength)
    {
        var result = new Adjustment[fullLength];
        int margin = profile.Length / 5;
        if (margin < 3) return result;
        foreach (bool reverse in new[] { false, true })
        {
            int Index(int i) => reverse ? profile.Length - 1 - i : i;
            var inner = new byte[margin / 2];
            for (int i = 0; i < inner.Length; i++) inner[i] = profile[Index(margin + i)];
            Array.Sort(inner);
            int paper = inner[inner.Length / 2];
            if (paper < 110 || paper - profile[Index(0)] < 18 || paper - profile[Index(1)] < 15) continue;
            int end = 1;
            while (end < margin && paper - profile[Index(end)] > 4) end++;
            if (end == margin) continue; // No return to normal paper inside this edge.
            for (int i = 0; i < fullLength; i++)
            {
                double at = Math.Max(0, (i + .5) * profile.Length / fullLength - .5);
                if (at >= end) break;
                int left = (int)at;
                double shade = profile[Index(left)] + (at - left) * (profile[Index(left + 1)] - profile[Index(left)]);
                double gain = Math.Clamp(paper / Math.Max(1, shade), 1, 4);
                result[reverse ? fullLength - 1 - i : i] = new(gain, Math.Max(0, paper - shade * gain), paper - shade);
            }
        }
        return result;
    }
}
