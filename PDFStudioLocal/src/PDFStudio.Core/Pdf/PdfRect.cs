namespace PDFStudio.Core.Pdf;

/// <summary>
/// Retangulo em coordenadas de dispositivo (origem no canto superior-esquerdo,
/// eixo Y para baixo) ou em pontos PDF, conforme o contexto declarado.
/// </summary>
/// <remarks>
/// Vive em Core para que a geometria de pagina seja testavel sem WPF.
/// A conversao pontos PDF &lt;-&gt; pixels fica em <c>PageGeometry</c> (S06).
/// </remarks>
public readonly record struct PdfRect(double X, double Y, double Width, double Height)
{
    public static PdfRect Empty => new(0, 0, 0, 0);

    public double Left => X;

    public double Top => Y;

    public double Right => X + Width;

    public double Bottom => Y + Height;

    /// <summary>Monta o retangulo a partir das bordas (normalizando ordem invertida).</summary>
    public static PdfRect FromEdges(double x0, double y0, double x1, double y1) =>
        new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));

    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Intersecao; vazia quando nao ha sobreposicao.</summary>
    public PdfRect Intersect(PdfRect other)
    {
        var left = Math.Max(Left, other.Left);
        var top = Math.Max(Top, other.Top);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);

        return right <= left || bottom <= top
            ? Empty
            : FromEdges(left, top, right, bottom);
    }

    public bool IntersectsWith(PdfRect other) =>
        Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;

    public PdfRect Offset(double dx, double dy) => new(X + dx, Y + dy, Width, Height);

    public PdfRect Scale(double factor) => new(X * factor, Y * factor, Width * factor, Height * factor);

    public bool Contains(double x, double y) =>
        x >= Left && x <= Right && y >= Top && y <= Bottom;

    public override string ToString() => $"({X:0.##}, {Y:0.##}) {Width:0.##}x{Height:0.##}";
}
