namespace PDFStudio.DocumentModel;

/// <summary>Tipo de anotação ou marcação suportada na Fase 4.</summary>
public enum PdfAnnotationKind
{
    Highlight = 0,
    Underline = 1,
    StrikeOut = 2,
    StickyNote = 3,
    Stamp = 4,
    Rectangle = 5,
    FreehandInk = 6,
    Watermark = 7,
    HeaderFooter = 8,
    BatesNumber = 9,
    Redaction = 10,
}

/// <summary>
/// Anotação ou marcação visual associada a uma página durante a sessão de edição.
/// </summary>
public sealed class PdfAnnotationItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public required int PageIndex { get; init; }

    public required PdfAnnotationKind Kind { get; init; }

    public required ModelBounds Bounds { get; set; }

    public ModelColor Color { get; set; } = ModelColor.FromRgb(1.0, 0.92, 0.23);

    public double Opacity { get; set; } = 0.45;

    public string Text { get; set; } = string.Empty;

    public string Author { get; set; } = "PDF Studio Local";

    public double FontSizePt { get; set; } = 18.0;

    public double RotationDegrees { get; set; }

    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public List<ModelPoint> Points { get; } = [];
}
