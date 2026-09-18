using System.Runtime.InteropServices;
using SkiaSharp;

namespace PDFStudio.Compression;

/// <summary>
/// Reamostra os pixels de uma imagem. É a única peça desta sessão que toca em
/// bitmap — e é pura: recebe pixels, devolve pixels (ou bytes já codificados).
/// Não abre PDF, não conhece XObject, não grava arquivo.
/// </summary>
public interface IImageResampler
{
    /// <summary>
    /// Reduz (ou amplia) uma imagem RGB para as dimensões dadas, devolvendo os
    /// pixels crus em RGB. O deflate/empacotamento fica com o chamador — aqui é
    /// só geometria de pixels.
    /// </summary>
    byte[] ResampleToRgb(ReadOnlySpan<byte> rgb, int srcWidth, int srcHeight, int dstWidth, int dstHeight);

    /// <summary>
    /// O mesmo, mas codificando em JPEG. Devolve <c>null</c> quando o codec
    /// pedido não é JPEG.
    /// </summary>
    byte[]? ResampleToJpeg(
        ReadOnlySpan<byte> rgb,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        int quality);

    /// <summary>
    /// O mesmo, codificando em PNG — o caminho sem perda, para conteúdo que não
    /// é foto (desenho, índice, poucas cores).
    /// </summary>
    byte[]? ResampleToPng(
        ReadOnlySpan<byte> rgb,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight);
}

/// <inheritdoc cref="IImageResampler"/>
public sealed class ImageResampler : IImageResampler
{
    /// <summary>Qualidade JPEG padrão. 85 é o ponto em que a perda para de ser visível em papel.</summary>
    public const int DefaultJpegQuality = 85;

    /// <inheritdoc />
    public byte[] ResampleToRgb(
        ReadOnlySpan<byte> rgb,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight)
    {
        using var scaled = Resample(rgb, srcWidth, srcHeight, dstWidth, dstHeight);
        return ToRgb(scaled, dstWidth, dstHeight);
    }

    /// <inheritdoc />
    public byte[]? ResampleToJpeg(
        ReadOnlySpan<byte> rgb,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        int quality)
    {
        using var scaled = Resample(rgb, srcWidth, srcHeight, dstWidth, dstHeight);
        using var image = SKImage.FromBitmap(scaled);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);

        return data?.ToArray();
    }

    /// <inheritdoc />
    public byte[]? ResampleToPng(
        ReadOnlySpan<byte> rgb,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight)
    {
        using var scaled = Resample(rgb, srcWidth, srcHeight, dstWidth, dstHeight);
        using var image = SKImage.FromBitmap(scaled);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);

        return data?.ToArray();
    }

    /// <summary>
    /// O redimensionamento em si. Usa Mitchell (cúbico) de propósito: é o
    /// resampler que melhor preserva borda de texto em redução forte, que é o
    /// caso desta sessão (300 → 150 dpi). Bilinear borraria o texto; o vizinho
    /// mais próximo serrilharia.
    /// </summary>
    private static SKBitmap Resample(
        ReadOnlySpan<byte> rgb,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(srcWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(srcHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dstWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dstHeight);

        var expected = srcWidth * srcHeight * 3;
        if (rgb.Length < expected)
        {
            throw new ArgumentException(
                $"Esperados {expected} bytes de RGB para {srcWidth}x{srcHeight}, " +
                $"recebidos {rgb.Length}.",
                nameof(rgb));
        }

        using var source = FromRgb(rgb, srcWidth, srcHeight);

        var info = new SKImageInfo(dstWidth, dstHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);

        return source.Resize(info, sampling)
               ?? throw new InvalidOperationException(
                   $"O SkiaSharp recusou redimensionar {srcWidth}x{srcHeight} " +
                   $"para {dstWidth}x{dstHeight}.");
    }

    /// <summary>
    /// Monta um bitmap RGBA a partir de RGB cru. O alpha é opaco: PDF não tem
    /// canal de transparência num XObject de imagem simples, e deixar o alpha
    /// em zero produziria uma imagem inteira transparente — silenciosamente.
    /// </summary>
    private static SKBitmap FromRgb(ReadOnlySpan<byte> rgb, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        var pixels = bitmap.GetPixels(out var length);

        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4 + 0] = rgb[i * 3 + 0];
            rgba[i * 4 + 1] = rgb[i * 3 + 1];
            rgba[i * 4 + 2] = rgb[i * 3 + 2];
            rgba[i * 4 + 3] = 255;
        }

        Marshal.Copy(rgba, 0, pixels, Math.Min(rgba.Length, length.ToInt32()));
        return bitmap;
    }

    /// <summary>Lê o bitmap de volta para RGB cru, descartando o alpha.</summary>
    private static byte[] ToRgb(SKBitmap bitmap, int width, int height)
    {
        var pixels = bitmap.GetPixels(out var length);
        var rgba = new byte[Math.Min(width * height * 4, length.ToInt32())];
        Marshal.Copy(pixels, rgba, 0, rgba.Length);

        var rgb = new byte[width * height * 3];
        var count = Math.Min(width * height, rgba.Length / 4);
        for (var i = 0; i < count; i++)
        {
            rgb[i * 3 + 0] = rgba[i * 4 + 0];
            rgb[i * 3 + 1] = rgba[i * 4 + 1];
            rgb[i * 3 + 2] = rgba[i * 4 + 2];
        }

        return rgb;
    }
}
