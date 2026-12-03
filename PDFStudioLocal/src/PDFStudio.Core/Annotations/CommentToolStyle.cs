using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

public sealed record CommentToolStyle(ModelColor Color, double Opacity, double? SizePt, ModelColor? InteriorColor = null)
{
    public static bool Supports(PdfAnnotationItem? item) => item is { StampImageData: null, ReplyToObject: 0 } &&
        (item.Kind != PdfAnnotationKind.Stamp || item.SourceObject == 0 || item.FontSizePt > 0) &&
        item.Kind is PdfAnnotationKind.Highlight or PdfAnnotationKind.Underline or PdfAnnotationKind.StrikeOut or
            PdfAnnotationKind.FreeText or PdfAnnotationKind.FreehandInk or PdfAnnotationKind.Stamp or
            PdfAnnotationKind.Rectangle or PdfAnnotationKind.StickyNote;

    public static CommentToolStyle From(PdfAnnotationItem item) => new(item.Color, item.Opacity, item.Kind switch
    {
        PdfAnnotationKind.FreehandInk or PdfAnnotationKind.Rectangle => item.InkWidth,
        PdfAnnotationKind.FreeText or PdfAnnotationKind.Stamp when item.FontSizePt > 0 => item.FontSizePt,
        _ => null
    }, item.InteriorColor);

    public static CommentToolStyle Original(PdfAnnotationKind kind)
    {
        var box = new ModelBounds(0,0,150,40);
        var item = kind switch
        {
            PdfAnnotationKind.Highlight => PdfAnnotationEngine.CreateHighlight(0,box),
            PdfAnnotationKind.Underline => PdfAnnotationEngine.CreateUnderline(0,box),
            PdfAnnotationKind.StrikeOut => PdfAnnotationEngine.CreateStrikeOut(0,box),
            PdfAnnotationKind.FreeText => PdfAnnotationEngine.CreateFreeText(0,box,""),
            PdfAnnotationKind.FreehandInk => PdfAnnotationEngine.CreateInk(0,[new(0,0)]),
            PdfAnnotationKind.Stamp => PdfAnnotationEngine.CreateStamp(0,box,""),
            PdfAnnotationKind.Rectangle => PdfAnnotationEngine.CreateRectangle(0,box),
            PdfAnnotationKind.StickyNote => PdfAnnotationEngine.CreateStickyNote(0,0,0,""),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return From(item);
    }

    public bool IsValid => Color.A == 255 && InteriorColor is (null or { A: 255 }) && Opacity is >= 0 and <= 1 &&
        (SizePt is null || SizePt is >= 0 && double.IsFinite(SizePt.Value));

    public void Apply(PdfAnnotationItem item)
    {
        if (!Supports(item)) return;
        item.Color = Color;
        item.Opacity = Opacity;
        if (item.Kind == PdfAnnotationKind.Rectangle) item.InteriorColor = InteriorColor;
        if (SizePt is not { } size) return;
        if (item.Kind == PdfAnnotationKind.FreehandInk)
        {
            item.InkWidth = size;
            item.Bounds = PdfAnnotationEngine.InkBounds(item.InkStrokes,size);
        }
        else if (item.Kind == PdfAnnotationKind.Rectangle) item.InkWidth = size;
        else if (size > 0 && item.Kind is PdfAnnotationKind.FreeText or PdfAnnotationKind.Stamp)
            item.FontSizePt = size;
    }
}
