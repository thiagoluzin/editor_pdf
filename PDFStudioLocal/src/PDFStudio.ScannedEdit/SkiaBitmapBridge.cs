using OpenCvSharp;
using SkiaSharp;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// Ponte entre o bitmap do Skia (o que o viewer renderiza e o que o texto novo é
/// desenhado) e o <see cref="Mat"/> do OpenCV (máscara e reconstrução do fundo).
/// </summary>
/// <remarks>
/// <para>
/// <b><c>Bgra8888</c> na memória é B, G, R, A.</b> O byte 0 é <b>azul</b>, não
/// vermelho. Esta armadilha já foi paga duas vezes neste projeto (S11b, S19) e
/// por isso a ordem está escrita aqui, no lugar onde os bytes são lidos.
/// </para>
/// <para>
/// <b>Linha a linha, não o buffer inteiro.</b> O Skia pode alinhar cada linha a
/// mais bytes que <c>largura × 4</c> (<c>RowBytes</c>). Copiar o bloco todo de
/// uma vez desalinharia as linhas a partir da primeira.
/// </para>
/// <para>
/// <b>Por que esta ponte existe aqui e não foi reaproveitada.</b> A S19 tem a
/// dela (<c>PDFStudio.OCR.SkiaInterop</c>) e ela é <c>internal</c> àquele
/// projeto — que, por sua vez, não pode ser referenciado daqui sem inverter a
/// dependência (o OCR não sabe o que é editar PDF). As duas fazem a mesma
/// conversão; unificá-las é dívida registrada em <c>SESSOES/PENDENCIAS.md</c>,
/// não um problema desta sessão.
/// </para>
/// </remarks>
public static class SkiaBitmapBridge
{
    /// <summary>
    /// Converte um bitmap do Skia em imagem <b>BGR</b> de 3 canais do OpenCV.
    /// </summary>
    /// <exception cref="ArgumentException">Bitmap vazio ou sem pixels legíveis.</exception>
    public static Mat ToMat(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            throw new ArgumentException(
                $"Bitmap vazio ({bitmap.Width}x{bitmap.Height}); nao ha o que reconstruir.",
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

            var ponteiro = origem.GetPixels();
            if (ponteiro == IntPtr.Zero)
            {
                throw new ArgumentException("Bitmap sem buffer de pixels.", nameof(bitmap));
            }

            var largura = origem.Width;
            var altura = origem.Height;
            var bytesPorLinha = largura * 4;
            var linha = new byte[bytesPorLinha];

            using var bgra = new Mat(altura, largura, MatType.CV_8UC4);
            for (var y = 0; y < altura; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(
                    IntPtr.Add(ponteiro, y * origem.RowBytes), linha, 0, bytesPorLinha);
                System.Runtime.InteropServices.Marshal.Copy(linha, 0, bgra.Ptr(y), bytesPorLinha);
            }

            var bgr = new Mat();
            Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
            return bgr;
        }
        finally
        {
            convertido?.Dispose();
        }
    }

    /// <summary>
    /// Extrai as amostras em <b>RGB</b> (3 bytes por pixel), na ordem que o
    /// <c>/DeviceRGB</c> do PDF exige.
    /// </summary>
    /// <remarks>
    /// <b>A ordem de saída é R, G, B — o inverso da memória.</b> O buffer do Skia
    /// é B, G, R, A; o PDF quer R, G, B. A troca acontece aqui, num lugar só, e
    /// não estoura quando está errada: o arquivo abre, a imagem aparece e as cores
    /// saem trocadas. É o mesmo cuidado que a S11b documentou para medição.
    /// </remarks>
    public static byte[] ToRgb(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            throw new ArgumentException(
                $"Bitmap vazio ({bitmap.Width}x{bitmap.Height}); nao ha amostras para extrair.",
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

            var ponteiro = origem.GetPixels();
            if (ponteiro == IntPtr.Zero)
            {
                throw new ArgumentException("Bitmap sem buffer de pixels.", nameof(bitmap));
            }

            var largura = origem.Width;
            var altura = origem.Height;
            var bytesPorLinha = largura * 4;
            var linha = new byte[bytesPorLinha];
            var rgb = new byte[largura * altura * 3];

            for (var y = 0; y < altura; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(
                    IntPtr.Add(ponteiro, y * origem.RowBytes), linha, 0, bytesPorLinha);

                var destino = y * largura * 3;
                for (var x = 0; x < largura; x++)
                {
                    var origemPx = x * 4;
                    var destinoPx = destino + (x * 3);
                    rgb[destinoPx] = linha[origemPx + 2];
                    rgb[destinoPx + 1] = linha[origemPx + 1];
                    rgb[destinoPx + 2] = linha[origemPx];
                }
            }

            return rgb;
        }
        finally
        {
            convertido?.Dispose();
        }
    }

    /// <summary>
    /// Converte uma imagem BGR de 3 canais do OpenCV num bitmap do Skia
    /// <b>opaco</b> (sem canal alfa).
    /// </summary>
    /// <remarks>
    /// Opaco de propósito: o <c>ImageStreamBuilder</c> do Core <b>recusa</b>
    /// imagem com alfa ("as areas transparentes sairiam pretas no PDF"). Um
    /// bitmap com alfa aqui viraria uma recusa três camadas acima, com uma
    /// mensagem sobre PDF que não explica nada a quem só reconstruiu um fundo.
    /// </remarks>
    public static SKBitmap ToBitmap(Mat bgr)
    {
        ArgumentNullException.ThrowIfNull(bgr);
        if (bgr.Empty())
        {
            throw new ArgumentException("A imagem de origem esta vazia (0x0).", nameof(bgr));
        }

        if (bgr.Channels() != 3)
        {
            throw new ArgumentException(
                $"Esperado BGR de 3 canais; a imagem tem {bgr.Channels()}.", nameof(bgr));
        }

        var largura = bgr.Cols;
        var altura = bgr.Rows;
        var bitmap = new SKBitmap(largura, altura, SKColorType.Bgra8888, SKAlphaType.Opaque);

        using var bgra = new Mat();
        Cv2.CvtColor(bgr, bgra, ColorConversionCodes.BGR2BGRA);

        var ponteiro = bitmap.GetPixels();
        var bytesPorLinha = largura * 4;
        var linha = new byte[bytesPorLinha];

        for (var y = 0; y < altura; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(bgra.Ptr(y), linha, 0, bytesPorLinha);
            System.Runtime.InteropServices.Marshal.Copy(
                linha, 0, IntPtr.Add(ponteiro, y * bitmap.RowBytes), bytesPorLinha);
        }

        bitmap.NotifyPixelsChanged();
        return bitmap;
    }
}
