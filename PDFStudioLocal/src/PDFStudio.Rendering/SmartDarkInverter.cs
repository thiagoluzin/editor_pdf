using SkiaSharp;

namespace PDFStudio.Rendering;

/// <summary>
/// Aplica inversão inteligente de luminância para leitura em modo escuro,
/// transformando fundo claro em grafite escuro e texto escuro em texto claro
/// sem inverter os matizes de links, selos ou gráficos coloridos.
/// </summary>
public static class SmartDarkInverter
{
    public static void Apply(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.ColorType != SKColorType.Bgra8888 && bitmap.ColorType != SKColorType.Rgba8888)
        {
            return;
        }

        var pixels = bitmap.GetPixelSpan();
        var isBgra = bitmap.ColorType == SKColorType.Bgra8888;

        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var r = pixels[isBgra ? i + 2 : i];
            var g = pixels[i + 1];
            var b = pixels[isBgra ? i : i + 2];

            // Luminância Rec.601 em escala 0..255 e alvo confortável (#EAECEC .. #202024).
            var y = (299 * r + 587 * g + 114 * b) / 1000;
            var targetY = 236 - ((y * 204) / 255);
            var delta = targetY - y;

            var nr = ClampByte(r + delta);
            var ng = ClampByte(g + delta);
            var nb = ClampByte(b + delta);

            if (isBgra)
            {
                pixels[i] = nb;
                pixels[i + 1] = ng;
                pixels[i + 2] = nr;
            }
            else
            {
                pixels[i] = nr;
                pixels[i + 1] = ng;
                pixels[i + 2] = nb;
            }
        }
    }

    private static byte ClampByte(int value)
    {
        if (value <= 0) return 0;
        if (value >= 255) return 255;
        return (byte)value;
    }
}
