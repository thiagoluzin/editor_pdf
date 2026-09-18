using OpenCvSharp;
using PDFStudio.Imaging;

namespace PDFStudio.Tests.Unit.Imaging;

/// <summary>
/// Fábrica de imagens sintéticas com ground-truth conhecido. Não "inventa dado
/// de teste": nós mesmos geramos a inclinação/orientação/ruído/sombra e medimos
/// se o motor as recupera.
/// </summary>
internal static class TestImageFactory
{
    public static Mat MakeDocument(int w = 800, int h = 1000, int lines = 22)
    {
        var img = new Mat(new Size(w, h), MatType.CV_8UC3, Scalar.All(255));
        int lineH = h / (lines + 1);
        for (int i = 1; i <= lines; i++)
        {
            int y = i * lineH;
            Cv2.PutText(
                img,
                "A quick brown fox jumps over the lazy dog 0123456789",
                new Point(20, y),
                HersheyFonts.HersheySimplex,
                0.8,
                Scalar.All(0),
                2);
        }

        return img;
    }

    /// <summary>Documento na vertical, girado por <paramref name="angleDeg"/> (CCW).</summary>
    public static Mat MakeSkewed(Mat doc, double angleDeg) =>
        ImageStats.RotateImage(doc, angleDeg, Scalar.All(255));

    /// <summary>Documento girado para a orientação <paramref name="o"/> (precisa de -o).</summary>
    public static Mat MakeOriented(Mat doc, Orientation o) =>
        ImageStats.RotateImage(doc, -(int)o, Scalar.All(255));

    public static Mat ToGray(Mat src) => ImageStats.EnsureGray(src);

    /// <summary>Aplica um degradê de sombra (esquerda clara, direita escura).</summary>
    public static Mat MakeShadowed(Mat doc)
    {
        using var gray = ImageStats.EnsureGray(doc);
        using var row = new Mat(1, gray.Width, MatType.CV_32FC1);
        for (int x = 0; x < gray.Width; x++)
        {
            float f = 0.4f + 0.6f * (1.0f - (float)x / Math.Max(1, gray.Width - 1));
            row.Set(0, x, f);
        }

        using var grad = new Mat();
        Cv2.Repeat(row, gray.Height, 1, grad);
        using var fGray = new Mat();
        gray.ConvertTo(fGray, MatType.CV_32FC1);
        using var product = new Mat();
        Cv2.Multiply(fGray, grad, product);
        // IMPORTANTE: converter para um Mat NOVO (não in-place) e devolver sem
        // `using` — quem chama passa a ser o dono.
        var shadowed = new Mat();
        product.ConvertTo(shadowed, MatType.CV_8UC1);
        return shadowed;
    }

    /// <summary>
    /// Imagem bimodal. De propósito usa MEIOS-TONS (60 e 200), não 0/255: se
    /// fossem 0/255, "esquecer de limiarizar" (devolver o cinza) continuaria
    /// passando por binário e o teste não pegaria a mutação.
    /// </summary>
    public static Mat MakeBimodal(int w = 400, int h = 400)
    {
        var img = new Mat(new Size(w, h), MatType.CV_8UC1, Scalar.All(60));
        Cv2.Rectangle(img, new Rect(50, 50, w - 100, h - 100), Scalar.All(200), -1);
        return img;
    }

    /// <summary>
    /// Ruído gaussiano de média zero. Passa por CV_16S porque em CV_8U o ruído
    /// negativo satura em 0 e, numa página branca, o ruído "positivo" satura em
    /// 255 — o resultado seria quase invisível e o teste de denoise não mediria
    /// nada. Satura só na volta para 8 bits.
    /// </summary>
    public static Mat MakeNoisy(Mat clean, double std)
    {
        using var c16 = new Mat();
        clean.ConvertTo(c16, MatType.CV_16SC1);
        using var noise = new Mat(clean.Size(), MatType.CV_16SC1);
        Cv2.Randn(noise, 0.0, std);
        using var n16 = new Mat();
        Cv2.Add(c16, noise, n16);
        var noisy = new Mat();
        n16.ConvertTo(noisy, MatType.CV_8UC1);
        return noisy;
    }
}
