using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Etapa — detectar orientação (0/90/180/270) e girar para a vertical.
/// </summary>
/// <remarks>
/// <para>
/// A detecção tem DOIS estágios, e não um, por um motivo medido:
/// </para>
/// <para>
/// <b>1. Eixo.</b> Para cada giro candidato, a diferença entre a variância da
/// projeção horizontal e da vertical. Texto legível tem linhas horizontais
/// (projeção por linha muito maior) — isso decide se a correção é do par
/// {0,180} ou do par {90,270}.
/// </para>
/// <para>
/// <b>2. Polaridade.</b> O estágio 1 <b>não</b> separa 0 de 180 (nem 90 de
/// 270): uma página de cabeça para baixo continua com as linhas horizontais, e
/// a variância é idêntica. O que separa é a assimetria do perfil de cada faixa
/// de texto: no ocidente a tinta se concentra acima da linha de base (altura-x
/// e ascendentes), com apenas descendentes finos abaixo — a assimetria (3º
/// momento) do perfil inverte de sinal quando a página vira 180°. É o que
/// decide o +180.
/// </para>
/// </remarks>
public static class OrientationStep
{
    public static OrientationResult DetectOrientation(Mat src, CancellationToken ct = default)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        using var gray = ImageStats.EnsureGray(src);
        using var bin = ImageStats.ThresholdForeground(gray);

        // --- Estágio 1: eixo -------------------------------------------------
        double s0 = AxisScore(bin, 0, ct);
        double s90 = AxisScore(bin, 90, ct);
        double s180 = AxisScore(bin, 180, ct);
        double s270 = AxisScore(bin, 270, ct);

        double axisHorizontal = Math.Max(s0, s180);
        double axisVertical = Math.Max(s90, s270);
        int baseRotation = axisHorizontal >= axisVertical ? 0 : 90;

        // --- Estágio 2: polaridade ------------------------------------------
        using var axisCorrected = ImageStats.RotateImage(bin, baseRotation, Scalar.All(0));
        double polarity = PolarityScore(axisCorrected);
        int correction = polarity >= 0 ? baseRotation : (baseRotation + 180) % 360;

        double denom = Math.Max(Math.Max(Math.Abs(axisHorizontal), Math.Abs(axisVertical)), 1e-6);
        double confidence = Math.Abs(axisHorizontal - axisVertical) / denom;

        return new OrientationResult((Orientation)correction, confidence);
    }

    /// <summary>
    /// Gira <paramref name="src"/> para a vertical usando o valor de
    /// <see cref="Orientation"/> (ângulo anti-horário).
    /// </summary>
    public static Mat RotateToUpright(Mat src, Orientation orientation)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        return ImageStats.RotateImage(src, (int)orientation, Scalar.All(255));
    }

    private static double AxisScore(Mat bin, int rotation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var rot = ImageStats.RotateImage(bin, rotation, Scalar.All(0));
        double h = ImageStats.HorizontalProjectionVariance(rot);
        double v = ImageStats.VerticalProjectionVariance(rot);
        return h - v;
    }

    /// <summary>
    /// Assimetria (3º momento padronizado) do perfil de tinta por linha,
    /// calculada faixa de texto por faixa e ponderada pela tinta de cada faixa.
    /// Positivo = tinta concentrada acima da linha de base (página em pé);
    /// negativo = página de cabeça para baixo.
    /// </summary>
    private static double PolarityScore(Mat horizontalBin)
    {
        using var proj = new Mat();
        Cv2.Reduce(horizontalBin, proj, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32F);
        proj.GetArray(out float[] rows);
        if (rows.Length == 0)
            return 0.0;

        float max = 0;
        foreach (var r in rows)
        {
            if (r > max)
                max = r;
        }

        if (max <= 0)
            return 0.0;

        float threshold = max * 0.2f;
        double weighted = 0.0;
        double totalInk = 0.0;

        int i = 0;
        while (i < rows.Length)
        {
            if (rows[i] <= threshold)
            {
                i++;
                continue;
            }

            int start = i;
            while (i < rows.Length && rows[i] > threshold)
                i++;
            int end = i;

            double ink = 0.0;
            for (int y = start; y < end; y++)
                ink += rows[y];
            if (ink <= 0)
                continue;

            double centroid = 0.0;
            for (int y = start; y < end; y++)
                centroid += rows[y] * y;
            centroid /= ink;

            double m2 = 0.0;
            double m3 = 0.0;
            for (int y = start; y < end; y++)
            {
                double d = y - centroid;
                m2 += rows[y] * d * d;
                m3 += rows[y] * d * d * d;
            }

            m2 /= ink;
            m3 /= ink;
            double sigma = Math.Sqrt(m2);
            if (sigma < 1e-6)
                continue;

            double skew = m3 / (sigma * sigma * sigma);
            weighted += skew * ink;
            totalInk += ink;
        }

        return totalInk > 0 ? weighted / totalInk : 0.0;
    }
}
