using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.Core.Pdf;
using SkiaSharp;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Converte o <see cref="SKBitmap"/> do render em <see cref="BitmapSource"/> de WPF.
/// </summary>
/// <remarks>
/// <para>
/// O <c>SKBitmap</c> e memoria nativa: ele tem que ser descartado logo depois da
/// copia. O <c>BitmapSource</c> devolvido e <b>congelado</b> (<c>Freeze</c>), o que
/// e obrigatorio para que ele saia da thread de render e seja usado pela UI.
/// </para>
/// <para>
/// BGRA (Skia) casa com <see cref="PixelFormats.Bgra32"/> (WPF): os dois sao
/// nao-premultiplicados, entao a copia e direta, sem conversao de pixel.
/// </para>
/// </remarks>
public static unsafe class SkiaBitmapConverter
{
    /// <summary>
    /// Copia o bitmap do Skia para um WriteableBitmap congelado.
    /// </summary>
    /// <param name="bitmap">Bitmap de origem (nao e descartado aqui).</param>
    /// <param name="dpiX">DPI horizontal do monitor (96 * escala do Windows).</param>
    /// <param name="dpiY">DPI vertical do monitor.</param>
    public static BitmapSource ToBitmapSource(SKBitmap bitmap, double dpiX = 96.0, double dpiY = 96.0)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        var pixels = bitmap.GetPixels();
        if (pixels == IntPtr.Zero)
        {
            throw new PdfUnsupportedException(
                "O bitmap do render nao tem buffer alocado: nada foi desenhado.");
        }

        var width = bitmap.Width;
        var height = bitmap.Height;

        var target = new WriteableBitmap(width, height, dpiX, dpiY, PixelFormats.Bgra32, palette: null);
        target.Lock();
        try
        {
            var source = (byte*)pixels;
            var destination = (byte*)target.BackBuffer;

            var sourceStride = bitmap.RowBytes;
            var destinationStride = target.BackBufferStride;
            var bytesPerRow = Math.Min(sourceStride, destinationStride);

            // Linha a linha: as duas origens podem ter alinhamento diferente.
            for (var y = 0; y < height; y++)
            {
                Buffer.MemoryCopy(
                    source + ((long)y * sourceStride),
                    destination + ((long)y * destinationStride),
                    bytesPerRow,
                    bytesPerRow);
            }

            target.AddDirtyRect(new System.Windows.Int32Rect(0, 0, width, height));
        }
        finally
        {
            target.Unlock();
        }

        // Congelar e o que permite usar a imagem na thread de UI tendo sido
        // criada na thread de render.
        target.Freeze();
        return target;
    }
}
