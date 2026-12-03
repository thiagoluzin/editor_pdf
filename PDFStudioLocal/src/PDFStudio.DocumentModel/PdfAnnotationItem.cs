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
    FreeText = 11,
    OtherComment = 12,
}

/// <summary>
/// Anotação ou marcação visual associada a uma página durante a sessão de edição.
/// </summary>
public sealed class PdfAnnotationItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public int SourceObject { get; init; }
    public string SourceName { get; init; } = "";
    public int AnnotationIndex { get; init; }
    public ModelColor? InteriorColor { get; set; }
    public int SourceGeneration { get; init; }
    public int PopupObject { get; init; }
    public bool PopupInitiallyOpen { get; init; }
    public ModelBounds? OriginalPopupBounds { get; init; }
    public ModelBounds? PopupBounds { get; set; }
    public bool PopupMoved => OriginalPopupBounds != PopupBounds;
    public int ReplyToObject { get; init; }
    public string? SourceSubtype { get; set; }
    public string DisplayType => ReplyToObject > 0 ? "Resposta" : DescribeType(SourceSubtype ?? Kind.ToString());

    public static string DescribeType(string subtype) => subtype switch
    {
        "Text" or "StickyNote" => "Nota", "FreeText" => "Caixa de texto", "Highlight" => "Destaque",
        "Underline" => "Sublinhado", "StrikeOut" => "Tachado", "Squiggly" => "Sublinhado ondulado",
        "Square" or "Rectangle" => "Retângulo", "Circle" => "Elipse", "Line" => "Linha", "Polygon" => "Polígono",
        "PolyLine" => "Polilinha", "Ink" or "FreehandInk" => "Desenho", "Stamp" => "Carimbo",
        "Caret" => "Inserção de texto", "FileAttachment" => "Anexo", "Sound" => "Áudio", "Redaction" => "Tarja", "HeaderFooter" => "Cabeçalho e rodapé",
        "BatesNumber" => "Numeração Bates", "Watermark" => "Marca d’água", "OtherComment" => "Comentário", _ => subtype
    };
    public bool IsLocked { get; init; }
    public bool IsContentLocked { get; init; }
    public bool HiddenInViewer { get; init; }
    public string OriginalText { get; init; } = "";
    public string OriginalAuthor { get; init; } = "";
    public string OriginalSubject { get; init; } = "";
    public string Subject { get; set; } = "";
    public bool MetadataChanged => SourceObject > 0 && (Author != OriginalAuthor || Subject != OriginalSubject);
    public bool TextChanged => SourceObject > 0 && Text != OriginalText;
    public FontInfo? TextFont { get; init; }
    public byte[]? StampImageData { get; init; }
    public ModelColor? Background { get; init; }
    public int Alignment { get; init; }
    public int AppearanceRotation { get; init; }
    public bool Removed { get; set; }
    public int PageNumber => PageIndex + 1;
    public bool CanEditComment => !IsContentLocked && !Removed && Kind is not
        (PdfAnnotationKind.Watermark or PdfAnnotationKind.BatesNumber or PdfAnnotationKind.HeaderFooter or PdfAnnotationKind.Redaction);

    public required int PageIndex { get; init; }

    public required PdfAnnotationKind Kind { get; set; }

    public required ModelBounds Bounds { get; set; }
    // Ordered around each marked word from its upper-left corner in reading orientation.
    public IReadOnlyList<ModelQuad> MarkupQuads { get; set; } = [];

    public ModelColor Color { get; set; } = ModelColor.FromRgb(1.0, 0.92, 0.23);

    public double Opacity { get; set; } = 0.45;

    public string Text { get; set; } = string.Empty;

    // Used only to verify the staged revision. Never written into the published PDF.
    public IReadOnlyList<string> RedactedTerms { get; init; } = [];

    public string Author { get; set; } = "PDF Studio Local";

    public double FontSizePt { get; set; } = 18.0;

    public double RotationDegrees { get; set; }

    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public List<ModelPoint> Points { get; } = [];
    public IReadOnlyList<IReadOnlyList<ModelPoint>> SavedInk { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<ModelPoint>>? EditedInk { get; set; }
    public IReadOnlyList<IReadOnlyList<ModelPoint>> InkStrokes => EditedInk ?? (Points.Count > 0 ? [Points] : SavedInk);
    public double InkWidth { get; set; } = 2.2;
    public IReadOnlyList<double> InkDash { get; init; } = [];
    public IReadOnlyList<double> InkColorComponents { get; init; } = [];
}
