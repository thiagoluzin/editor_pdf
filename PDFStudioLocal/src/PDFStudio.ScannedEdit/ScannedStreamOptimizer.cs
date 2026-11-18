using PDFStudio.Core.Editing;
using SkiaSharp;

namespace PDFStudio.ScannedEdit;

public enum ScannedStreamFormat
{
    FlateLossless,
    JpegCompact,
    ClearScanBinarized
}

/// <summary>
/// Codificador e otimizador de imagens de páginas escaneadas (<c>/FlateDecode</c>,
/// <c>/DCTDecode</c> JPEG compacto e limpeza de fundo estilo ClearScan).
/// </summary>
public static class ScannedStreamOptimizer
{
    public static ImageXObjectStream Encode(
        SKBitmap bitmap,
        ScannedStreamFormat format,
        int jpegQuality = 88)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        switch (format)
        {
            case ScannedStreamFormat.FlateLossless:
                return ImageStreamBuilder.BuildFromRgb(
                    SkiaBitmapBridge.ToRgb(bitmap),
                    bitmap.Width,
                    bitmap.Height);

            case ScannedStreamFormat.JpegCompact:
                using (var image = SKImage.FromBitmap(bitmap))
                using (var data = image.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(jpegQuality, 10, 100)))
                {
                    if (data is null)
                    {
                        return ImageXObjectStream.Refuse("Falha ao codificar o scan em JPEG.");
                    }

                    return ImageStreamBuilder.BuildFromBytes(data.ToArray(), "scan.jpg");
                }

            case ScannedStreamFormat.ClearScanBinarized:
                using (var cleaned = ApplyClearScanCleanup(bitmap))
                {
                    return ImageStreamBuilder.BuildFromRgb(
                        SkiaBitmapBridge.ToRgb(cleaned),
                        cleaned.Width,
                        cleaned.Height);
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Formato de stream escaneado inválido.");
        }
    }

    internal static SKBitmap ApplyClearScanCleanup(SKBitmap source)
    {
        var copy = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        if (!source.CopyTo(copy, SKColorType.Bgra8888))
        {
            using var canvas = new SKCanvas(copy);
            canvas.DrawBitmap(source, 0f, 0f, SKSamplingOptions.Default);
        }

        var pixels = copy.GetPixelSpan();
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var b = pixels[i];
            var g = pixels[i + 1];
            var r = pixels[i + 2];
            var lum = (299 * r + 587 * g + 114 * b) / 1000;

            if (lum >= 205)
            {
                // Fundo claro limpo para branco puro (#FFFFFF), reduzindo entropia no Flate.
                pixels[i] = 255;
                pixels[i + 1] = 255;
                pixels[i + 2] = 255;
            }
            else if (lum <= 95)
            {
                // Reforça a tinta escura mantendo suavização cromática.
                pixels[i] = (byte)(b * 0.45);
                pixels[i + 1] = (byte)(g * 0.45);
                pixels[i + 2] = (byte)(r * 0.45);
            }
            else
            {
                // Curva S suave na transição entre tinta e fundo.
                var t = (lum - 95.0) / 110.0;
                var target = (int)Math.Round(42.0 + (213.0 * t * t * (3.0 - (2.0 * t))));
                var delta = target - lum;
                pixels[i] = ClampByte(b + delta);
                pixels[i + 1] = ClampByte(g + delta);
                pixels[i + 2] = ClampByte(r + delta);
            }
        }

        return copy;
    }

    private static byte ClampByte(int value)
    {
        if (value <= 0) return 0;
        if (value >= 255) return 255;
        return (byte)value;
    }
}
