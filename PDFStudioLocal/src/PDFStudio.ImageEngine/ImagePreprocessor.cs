using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Relatório do pipeline: o que foi detectado/corrigido, para a UI e para testes.
/// </summary>
public readonly record struct PreprocessReport(
    OrientationResult Orientation,
    double SkewAngle,
    bool PerspectiveCorrected,
    int Width,
    int Height);

/// <summary>
/// Orquestrador do pré-processamento (S18). Aplica as etapas ligadas em
/// <see cref="PreprocessOptions"/>, transferindo a posse do <see cref="Mat"/>
/// intermediate a cada passo para não vazar memória (50+ páginas sem estouro).
/// </summary>
public static class ImagePreprocessor
{
    /// <summary>
    /// Aplica o pipeline e devolve a imagem final. O chamador é dono do
    /// <see cref="Mat"/> resultante e deve dispor.
    /// </summary>
    public static Mat Process(Mat src, PreprocessOptions options, CancellationToken ct = default)
    {
        PreprocessReport report = default;
        return Run(src, options, ref report, ct);
    }

    /// <summary>
    /// Igual a <see cref="Process"/>, mas também devolve o relatório.
    /// </summary>
    public static (Mat Image, PreprocessReport Report) ProcessWithReport(
        Mat src, PreprocessOptions options, CancellationToken ct = default)
    {
        PreprocessReport report = default;
        Mat image = Run(src, options, ref report, ct);
        return (image, report);
    }

    private static Mat Run(Mat src, PreprocessOptions options, ref PreprocessReport report, CancellationToken ct)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        if (options is null)
            throw new ArgumentNullException(nameof(options));
        ImageStats.RequireNotEmpty(src, nameof(src));

        // Clona: o chamador continua dono do Mat dele (ver teste de posse).
        Mat current = src.Clone();
        try
        {
            if (options.DetectAndCorrectOrientation)
            {
                var o = OrientationStep.DetectOrientation(current, ct);
                report = report with { Orientation = o };
                if (o.Orientation != Orientation.Rotate0)
                {
                    var corrected = OrientationStep.RotateToUpright(current, o.Orientation);
                    current.Dispose();
                    current = corrected;
                }
            }

            if (options.Grayscale)
            {
                var g = GrayscaleStep.ToGrayscale(current);
                current.Dispose();
                current = g;
            }

            if (options.CorrectPerspective)
            {
                var p = PerspectiveStep.Correct(current, ct);
                report = report with { PerspectiveCorrected = p.Corrected };
                current.Dispose();
                current = p.Image;
            }

            if (options.NormalizeContrast)
            {
                var c = ContrastStep.NormalizeContrast(current, ct: ct);
                current.Dispose();
                current = c;
            }

            if (options.Deskew)
            {
                double angle = SkewStep.EstimateSkew(current, options.MaxSkewAngle, ct);
                report = report with { SkewAngle = angle };
                if (Math.Abs(angle) > 1e-6)
                {
                    var d = SkewStep.Deskew(current, angle, ct);
                    current.Dispose();
                    current = d;
                }
            }

            if (options.Denoise)
            {
                var n = DenoiseStep.Denoise(current, ct: ct);
                current.Dispose();
                current = n;
            }

            if (options.Binarize != BinarizeMethod.None)
            {
                var b = BinarizeStep.Binarize(current, options.Binarize, ct);
                current.Dispose();
                current = b;
            }

            report = report with { Width = current.Width, Height = current.Height };
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }
}
