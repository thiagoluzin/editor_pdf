using System.Text.Json.Nodes;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

public sealed record CommentAppearance(ModelColor? Color = null, double? Opacity = null,
    double? Width = null, string? Fill = null, double? FontSize = null)
{
    public static bool Editable(PdfAnnotationItem? item) => item is { IsLocked: false, IsContentLocked: false,
        ReplyToObject: 0, Removed: false, CanEditComment: true };
    public static bool HasWidth(PdfAnnotationItem item) => item.Kind is PdfAnnotationKind.Rectangle or PdfAnnotationKind.FreehandInk ||
        item.SourceSubtype is "Circle" or "Line" or "Polygon" or "PolyLine";
    public static bool HasFill(PdfAnnotationItem item) => item.Kind == PdfAnnotationKind.Rectangle || item.SourceSubtype is "Circle" or "Polygon";

    public async Task WriteAsync(string source, string output, PdfAnnotationItem target, PageModel page, CancellationToken token)
    {
        if (!Editable(target)) throw new InvalidOperationException("Este comentário não permite alterar a aparência.");
        var args = new JsonObject { ["doc"] = 1, ["page"] = page.PageIndex + 1, ["index"] = target.AnnotationIndex };
        if (Color is { } color)
        {
            if (color.A != 255 || target.Kind == PdfAnnotationKind.Stamp) throw new ArgumentException("Cor incompatível com o comentário.");
            args["color"] = color.ToString();
        }
        if (Opacity is { } opacity)
        {
            if (opacity is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(Opacity));
            args["opacity"] = opacity;
        }
        if (Width is { } width)
        {
            if (!HasWidth(target) || !double.IsFinite(width) || width < 0) throw new ArgumentOutOfRangeException(nameof(Width));
            args["width"] = width;
        }
        if (Fill != null)
        {
            bool rgb = Fill.Length == 7 && Fill[0] == '#' && Fill.Skip(1).All(char.IsAsciiHexDigit);
            if (!HasFill(target) || Fill != "none" && !rgb) throw new ArgumentException("Preenchimento inválido.");
            args["fill"] = Fill;
        }
        if (FontSize is { } size)
        {
            if (target.Kind != PdfAnnotationKind.FreeText || size is not (>= 1 and <= 400)) throw new ArgumentOutOfRangeException(nameof(FontSize));
            args["font_size"] = size;
        }
        if (args.Count == 3) throw new ArgumentException("Escolha uma propriedade para alterar.");
        if (target.Kind == PdfAnnotationKind.Stamp && Opacity is { } stampOpacity)
        {
            await Task.Run(() => new CommentPlacement(source, page, token)
                .WriteStampOpacity(target.AnnotationIndex - 1, stampOpacity, output, token), token).ConfigureAwait(false);
            return;
        }
        await PdfCraftCommands.OnDocumentAsync(source, [new JsonObject { ["tool"] = "comment_edit", ["args"] = args }], output, token).ConfigureAwait(false);
    }
}
