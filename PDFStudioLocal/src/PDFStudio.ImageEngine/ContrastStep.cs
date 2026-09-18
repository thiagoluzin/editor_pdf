using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>
/// Etapa — normalizar contraste local (CLAHE). Opera em tons de cinza.
/// Melhora fotos com sombra / iluminação irregular.
/// </summary>
public static class ContrastStep
{
    /// <param name="clipLimit">
    /// Limite de recorte do CLAHE. Controla QUANTO o contraste local é
    /// amplificado: medido, 2,0 (típico de imagem médica) quase não corrige a
    /// sombra de uma foto — a equalização fica tímida justamente onde a página
    /// está escura. Para documento usamos 8,0: corrige a sombra sem amplificar
    /// o ruído do papel a ponto de sujar o OCR.
    /// </param>
    public static Mat NormalizeContrast(Mat src, double clipLimit = 8.0, int tile = 8, CancellationToken ct = default)
    {
        if (src is null)
            throw new ArgumentNullException(nameof(src));
        ImageStats.RequireNotEmpty(src, nameof(src));

        ct.ThrowIfCancellationRequested();
        using var gray = ImageStats.EnsureGray(src);
        using var clahe = Cv2.CreateCLAHE(clipLimit, new Size(tile, tile));
        var dst = new Mat();
        clahe.Apply(gray, dst);
        return dst;
    }
}
