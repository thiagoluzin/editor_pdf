namespace PDFStudio.Core.Pdf;

/// <summary>
/// Tamanho de pagina em pontos PDF (1 pt = 1/72 de polegada).
/// </summary>
public readonly record struct PdfSize(double Width, double Height)
{
    public static PdfSize Empty => new(0, 0);

    /// <summary>A4 retrato (595,276 x 841,89 pt).</summary>
    public static PdfSize A4 => new(595.276, 841.89);

    public override string ToString() => $"{Width:0.##} x {Height:0.##} pt";
}
