using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Helpers internos compartilhados pelas etapas (conversão para cinza,
/// rotação por ângulo arbitrário e métricas de projeção de texto).
/// Tudo devolve um <see cref="Mat"/> novo — quem chama é dono e deve dispor.
/// </summary>
internal static class ImageStats
{
    /// <summary>
    /// Recusa imagem vazia (0x0) com erro claro. Sem isto, um Mat vazio chega
    /// ao OpenCV e estoura dentro da DLL nativa com uma mensagem de assertion
    /// (-215) que não diz nada a quem chama — e, pior, o tipo da exceção
    /// (OpenCvSharpException) não é o que o chamador esperaria de validação.
    /// </summary>
    public static void RequireNotEmpty(Mat src, string paramName)
    {
        if (src is null)
            throw new ArgumentNullException(paramName);
        if (src.Empty())
            throw new ArgumentException("A imagem de origem está vazia (0x0).", paramName);
    }

    /// <summary>
    /// Garante imagem de 1 canal (tons de cinza). Se já for cinza, devolve clone;
    /// se for BGR/BGRA, converte. O chamador deve dispor o resultado.
    /// </summary>
    public static Mat EnsureGray(Mat src)
    {
        if (src.Channels() == 1)
            return src.Clone();

        var dst = new Mat();
        if (src.Channels() == 4)
            Cv2.CvtColor(src, dst, ColorConversionCodes.BGRA2GRAY);
        else
            Cv2.CvtColor(src, dst, ColorConversionCodes.BGR2GRAY);
        return dst;
    }

    /// <summary>
    /// Rotaciona <paramref name="src"/> por <paramref name="angleDegrees"/>
    /// (anti-horário) em torno do centro, preenchendo as bordas com
    /// <paramref name="border"/>. Devolve um Mat novo.
    /// </summary>
    public static Mat RotateImage(Mat src, double angleDegrees, Scalar border)
    {
        var center = new Point2f(src.Width / 2f, src.Height / 2f);
        using var rot = Cv2.GetRotationMatrix2D(center, angleDegrees, 1.0);
        var dst = new Mat();
        Cv2.WarpAffine(
            src, dst, rot, new Size(src.Width, src.Height),
            InterpolationFlags.Linear, BorderTypes.Constant, border);
        return dst;
    }

    /// <summary>
    /// Binariza via Otsu (fundo preto, texto branco) para as métricas de projeção.
    /// Devolve Mat novo de 1 canal.
    /// </summary>
    public static Mat ThresholdForeground(Mat gray)
    {
        var bin = new Mat();
        Cv2.Threshold(gray, bin, 0, 255, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu);
        return bin;
    }

    /// <summary>
    /// Variância da projeção horizontal (soma de foreground por LINHA).
    /// Reduz as colunas -> resultado Hx1, um valor por linha. Alta quando as
    /// linhas de texto estão horizontais (linhas separadas por vales).
    /// </summary>
    public static double HorizontalProjectionVariance(Mat binary)
    {
        using var rowSums = new Mat();
        Cv2.Reduce(binary, rowSums, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32F);
        return Variance(rowSums);
    }

    /// <summary>
    /// Variância da projeção vertical (soma de foreground por COLUNA).
    /// Reduz as linhas -> resultado 1xW, um valor por coluna.
    /// </summary>
    public static double VerticalProjectionVariance(Mat binary)
    {
        using var colSums = new Mat();
        Cv2.Reduce(binary, colSums, ReduceDimension.Row, ReduceTypes.Sum, MatType.CV_32F);
        return Variance(colSums);
    }

    private static double Variance(Mat reduced)
    {
        reduced.GetArray(out float[] values);
        if (values.Length == 0)
            return 0.0;

        double mean = 0.0;
        foreach (var v in values)
            mean += v;
        mean /= values.Length;

        double variance = 0.0;
        foreach (var v in values)
        {
            var d = v - mean;
            variance += d * d;
        }
        return variance / values.Length;
    }
}
