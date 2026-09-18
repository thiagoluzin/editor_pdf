namespace PDFStudio.Imaging;

/// <summary>
/// Rotação (em graus, sentido anti-horário) necessária para deixar o documento
/// na vertical. É o ângulo a ser passado para <see cref="OrientationStep.RotateToUpright"/>.
/// </summary>
public enum Orientation
{
    Rotate0 = 0,
    Rotate90 = 90,
    Rotate180 = 180,
    Rotate270 = 270,
}

/// <summary>
/// Resultado da detecção de orientação, com grau de confiança em [0,1].
/// </summary>
public readonly record struct OrientationResult(Orientation Orientation, double Confidence)
{
    public static readonly OrientationResult Upright = new(Orientation.Rotate0, 1.0);
}
