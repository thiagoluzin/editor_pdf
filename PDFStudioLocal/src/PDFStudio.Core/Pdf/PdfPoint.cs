namespace PDFStudio.Core.Pdf;

/// <summary>
/// Ponto em pontos PDF ou pixels de dispositivo (conforme o contexto declarado).
/// </summary>
public readonly record struct PdfPoint(double X, double Y)
{
    public static PdfPoint Empty => new(0, 0);

    public PdfPoint Offset(double dx, double dy) => new(X + dx, Y + dy);

    public PdfPoint Scale(double factor) => new(X * factor, Y * factor);

    public override string ToString() => $"({X:0.##}, {Y:0.##})";
}