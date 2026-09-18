using System.Runtime.InteropServices;
using OpenCvSharp;
using SkiaSharp;

namespace PDFStudio.OCR;

/// <summary>
/// Ponte entre o bitmap que o viewer renderiza (SkiaSharp) e o que o
/// reconhecedor consome (OpenCV).
/// </summary>
/// <remarks>
/// <para>
/// <b>Bgra8888 na memoria e B,G,R,A.</b> E a mesma ordem que o <c>CV_8UC4</c>
/// do OpenCV espera, entao a copia e direta — mas so enquanto a ordem for essa.
/// Ler o byte 0 achando que e vermelho troca vermelho por azul, e essa armadilha
/// ja foi paga neste projeto: por isso a conversao confere o
/// <see cref="SKBitmap.ColorType"/> em vez de presumir.
/// </para>
/// <para>
/// <b>Linha a linha, nao buffer inteiro.</b> O Skia pode alinhar cada linha a
/// mais bytes que a largura (<c>RowBytes</c>). Copiar o bloco todo de uma vez
/// desalinharia as linhas a partir da primeira, e a imagem sairia com as
/// colunas deslocadas — visivel, mas facil de atribuir a defeito do modelo.
/// </para>
/// </remarks>
public static class SkiaInterop
{
    /// <summary>
    /// Converte um bitmap do SkiaSharp em uma imagem BGR do OpenCV.
    /// </summary>
    /// <exception cref="ArgumentException">Bitmap vazio ou sem pixels legiveis.</exception>
    public static Mat ToBgr(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            throw new ArgumentException(
                $"Bitmap vazio ({bitmap.Width}x{bitmap.Height}); nao ha o que reconhecer.",
                nameof(bitmap));
        }

        SKBitmap? convertido = null;
        var origem = bitmap;
        try
        {
            if (bitmap.ColorType != SKColorType.Bgra8888)
            {
                convertido = new SKBitmap(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var canvas = new SKCanvas(convertido);
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(bitmap, 0f, 0f, SKSamplingOptions.Default);
                origem = convertido;
            }

            using var pixmap = origem.PeekPixels();
            if (pixmap is null)
            {
                throw new ArgumentException("Nao foi possivel ler os pixels do bitmap.", nameof(bitmap));
            }

            var ponteiro = pixmap.GetPixels();
            if (ponteiro == IntPtr.Zero)
            {
                throw new ArgumentException("Bitmap sem buffer de pixels.", nameof(bitmap));
            }

            var largura = pixmap.Width;
            var altura = pixmap.Height;
            var bytesPorLinha = largura * 4;
            var linha = new byte[bytesPorLinha];

            using var rgba = new Mat(altura, largura, MatType.CV_8UC4);
            for (var y = 0; y < altura; y++)
            {
                Marshal.Copy(IntPtr.Add(ponteiro, y * pixmap.RowBytes), linha, 0, bytesPorLinha);
                Marshal.Copy(linha, 0, rgba.Ptr(y), bytesPorLinha);
            }

            var bgr = new Mat();
            Cv2.CvtColor(rgba, bgr, ColorConversionCodes.BGRA2BGR);
            return bgr;
        }
        finally
        {
            convertido?.Dispose();
        }
    }
}
