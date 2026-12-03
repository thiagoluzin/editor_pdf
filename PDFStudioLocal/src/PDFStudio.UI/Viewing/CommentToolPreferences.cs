using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public sealed class CommentToolPreferences(Dictionary<PdfAnnotationKind,CommentToolStyle> styles,
    Func<PdfAnnotationKind,CommentToolStyle?,bool>? persist = null)
{
    private static bool Usable(PdfAnnotationKind kind, CommentToolStyle style) => style.IsValid &&
        (kind is not (PdfAnnotationKind.FreeText or PdfAnnotationKind.Stamp) || style.SizePt is null ||
         System.Windows.Documents.TextElement.FontSizeProperty.IsValidValue(style.SizePt.Value));
    public CommentToolStyle Get(PdfAnnotationKind kind) => styles.TryGetValue(kind,out var style) && Usable(kind,style)
        ? style : CommentToolStyle.Original(kind);
    public void Apply(PdfAnnotationItem item)
    {
        if (styles.TryGetValue(item.Kind,out var style) && Usable(item.Kind,style)) style.Apply(item);
    }
    public bool Set(PdfAnnotationKind kind, CommentToolStyle? style, bool remember)
    {
        if ((style is not null && !Usable(kind,style)) || (remember && persist?.Invoke(kind,style) == false)) return false;
        if (style == null) styles.Remove(kind);
        else styles[kind] = style;
        return true;
    }
}
