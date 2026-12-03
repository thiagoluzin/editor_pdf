using OpenCvSharp;

namespace PDFStudio.OCR;

/// <summary>
/// Recorte de uma linha de texto a partir do quadrilatero detectado.
/// </summary>
public static class OcrCrop
{
    /// <summary>
    /// Devolve a linha "deitada": a regiao do quadrilatero transformada num
    /// retangulo horizontal.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que perspectiva e nao AABB.</b> Uma linha inclinada tem caixa
    /// envolvente muito maior que a linha: recortar o AABB poria as letras da
    /// linha vizinha dentro do recorte, e o reconhecedor as leria junto. A
    /// homografia leva os quatro cantos detectados para um retangulo e resolve
    /// isso — inclusive quando a pagina tem inclinacao residua.
    /// </para>
    /// <para>
    /// <b>Borda replicada, nao preta.</b> O recorte costuma transbordar um ou
    /// dois pixels alem da imagem; com borda preta apareceria uma faixa escura
    /// na lateral que o reconhecedor pode ler como caractere. Replicar a borda
    /// (como na referencia) evita isso.
    /// </para>
    /// <para>
    /// <b>O giro de 90 graus no final.</b> Texto vertical (coluna estreita e
    /// alta) e rotacionado para horizontal antes do reconhecimento, porque o
    /// reconhecedor so foi treinado na horizontal.
    /// </para>
    /// </remarks>
    public static Mat CropLine(Mat image, OcrQuad quad) => CropLine(image, quad, out _);

    internal static Mat CropLine(Mat image, OcrQuad quad, out OcrQuad readingOrder)
    {
        readingOrder = quad;
        ArgumentNullException.ThrowIfNull(image);
        if (image.Empty())
        {
            throw new ArgumentException("A imagem de entrada esta vazia (0x0).", nameof(image));
        }

        var pontos = new[]
        {
            new Point2f((float)quad.TopLeft.X, (float)quad.TopLeft.Y),
            new Point2f((float)quad.TopRight.X, (float)quad.TopRight.Y),
            new Point2f((float)quad.BottomRight.X, (float)quad.BottomRight.Y),
            new Point2f((float)quad.BottomLeft.X, (float)quad.BottomLeft.Y),
        };

        var largura = (int)Math.Max(Distancia(pontos[0], pontos[1]), Distancia(pontos[2], pontos[3]));
        var altura = (int)Math.Max(Distancia(pontos[0], pontos[3]), Distancia(pontos[1], pontos[2]));
        if (largura < 1 || altura < 1)
        {
            throw new ArgumentException(
                $"Quadrilatero degenerado ({largura}x{altura}); nao ha o que recortar.",
                nameof(quad));
        }

        var destino = new Point2f[]
        {
            new(0, 0),
            new(largura, 0),
            new(largura, altura),
            new(0, altura),
        };

        using var transformacao = Cv2.GetPerspectiveTransform(pontos, destino);
        var recorte = new Mat();
        Cv2.WarpPerspective(
            image,
            recorte,
            transformacao,
            new Size(largura, altura),
            InterpolationFlags.Cubic,
            BorderTypes.Replicate);

        if (recorte.Rows / (double)recorte.Cols >= 1.5)
        {
            using var temporario = recorte;
            recorte = new Mat();
            Cv2.Rotate(temporario, recorte, RotateFlags.Rotate90Counterclockwise);
            readingOrder = new(quad.TopRight, quad.BottomRight, quad.BottomLeft, quad.TopLeft);
        }

        return recorte;
    }

    private static double Distancia(Point2f a, Point2f b) =>
        Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
}
