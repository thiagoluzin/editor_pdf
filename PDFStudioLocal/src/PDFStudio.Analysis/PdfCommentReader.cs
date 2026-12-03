using PDFStudio.Security;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Operations.TextState;
using UglyToad.PdfPig.Parser;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

public static class PdfCommentReader
{
    internal static IReadOnlyList<PdfAnnotationItem> Read(PdfDocument document, DictionaryToken page, int index, ModelBounds crop, int rotation)
    {
        var items = new List<PdfAnnotationItem>();
        if (!ModelMatrix.DisplayToPage(crop, rotation).TryInvert(out var display)) return items;
        int annotationIndex = 0;
        foreach (var reference in PdfTokenNavigator.GetArray(document, page, "Annots"))
        {
            annotationIndex++;
            var dict = PdfTokenNavigator.ResolveDictionary(document, reference);
            if (dict is null) continue;
            var subtype = PdfTokenNavigator.GetName(dict, "Subtype");
            PdfAnnotationKind? kind = subtype switch
            {
                "Text" => PdfAnnotationKind.StickyNote, "FreeText" => PdfAnnotationKind.FreeText,
                "Highlight" => PdfAnnotationKind.Highlight, "Underline" => PdfAnnotationKind.Underline,
                "StrikeOut" => PdfAnnotationKind.StrikeOut, "Stamp" => PdfAnnotationKind.Stamp,
                "Square" => PdfAnnotationKind.Rectangle, "Ink" => PdfAnnotationKind.FreehandInk,
                "Circle" or "Line" or "Polygon" or "PolyLine" or "Squiggly" or "Caret" => PdfAnnotationKind.OtherComment,
                _ => null
            };
            if (kind is null) continue;
            var rect = PdfTokenNavigator.GetArray(document, dict, "Rect").OfType<NumericToken>().Select(n => n.Double).ToArray();
            if (rect.Length != 4 || rect.Any(v => !double.IsFinite(v))) continue;
            var (obj, gen) = PdfTokenNavigator.ObjectIdOf(reference);
            double Number(DictionaryToken? values, string key, double fallback) =>
                PdfTokenNavigator.Resolve(document, PdfTokenNavigator.Get(values, key)) is NumericToken n ? n.Double : fallback;
            var flags = (int)Number(dict, "F", 0);
            string Text(string key)
            {
                var token = PdfTokenNavigator.Resolve(document, PdfTokenNavigator.Get(dict, key));
                var bytes = PdfTokenNavigator.BytesOf(token);
                return bytes.Length == 0 ? "" : PdfOutlineReader.ReadTextStringAt("<" + Convert.ToHexString(bytes) + ">", 0) ?? "";
            }
            var text = Text("Contents");
            var author = Text("T");
            var subject = Text("Subj");
            var (alias, size, color) = AcroFormEngine.ParseDefaultAppearance(Text("DA"));
            if (kind == PdfAnnotationKind.Stamp && size <= 0)
                size = StampTextSize(document,dict,index);
            FontInfo? font = null;
            if (kind == PdfAnnotationKind.FreeText && alias is not null)
            {
                var ap = PdfTokenNavigator.GetDictionary(document, dict, "AP");
                var normal = PdfTokenNavigator.GetStream(document, ap, "N");
                var res = PdfTokenNavigator.GetDictionary(document, normal?.StreamDictionary, "Resources");
                var fonts = PdfTokenNavigator.GetDictionary(document, res, "Font");
                if (PdfTokenNavigator.Get(fonts, alias) is { } token) font = PdfFontResourceReader.Read(document, alias, token);
            }
            var bg = PdfTokenNavigator.GetArray(document, dict, "C").OfType<NumericToken>().Select(n => n.Double).ToArray();
            static ModelColor? ReadColor(double[] components) => components switch { [var g] => ModelColor.FromGray(g), [var r,var g,var b] => ModelColor.FromRgb(r,g,b),
                [var c,var m,var y,var k] => ModelColor.FromCmyk(c,m,y,k), _ => null };
            var annotationColor = ReadColor(bg);
            var border = PdfTokenNavigator.GetArray(document, dict, "Border");
            var style = PdfTokenNavigator.GetDictionary(document, dict, "BS");
            var width = Number(style, "W", border.Count > 2 && PdfTokenNavigator.Resolve(document, border[2]) is NumericToken w ? w.Double : 1);
            var dash = style is not null ? PdfTokenNavigator.GetName(style, "S") == "D" ?
                PdfTokenNavigator.GetArray(document, style, "D") : [] :
                border.Count > 3 && PdfTokenNavigator.Resolve(document, border[3]) is ArrayToken dashes ? dashes.Data : [];
            var popup = PdfTokenNavigator.GetDictionary(document, dict, "Popup");
            var popupRect = PdfTokenNavigator.GetArray(document, popup, "Rect").OfType<NumericToken>().Select(n => n.Double).ToArray();
            ModelBounds? popupBounds = popupRect.Length == 4 && popupRect.All(double.IsFinite) ? display.TransformBounds(
                ModelBounds.FromEdges(popupRect[0], popupRect[1], popupRect[2], popupRect[3])) : null;
            items.Add(new PdfAnnotationItem
            {
                PageIndex = index, Kind = kind.Value, Id = $"comentario/{index}/{obj}/{gen}/{items.Count}",
                SourceName = Text("NM"), AnnotationIndex = annotationIndex,
                InteriorColor = ReadColor(PdfTokenNavigator.GetArray(document, dict, "IC").OfType<NumericToken>().Select(n => n.Double).ToArray()),
                SourceObject = checked((int)obj), SourceGeneration = gen, SourceSubtype = subtype,
                PopupObject = checked((int)PdfTokenNavigator.ObjectIdOf(PdfTokenNavigator.Get(dict, "Popup")).ObjectNumber),
                OriginalPopupBounds = popupBounds, PopupBounds = popupBounds,
                PopupInitiallyOpen = PdfTokenNavigator.Resolve(document, PdfTokenNavigator.Get(popup, "Open") ?? PdfTokenNavigator.Get(dict, "Open")) is BooleanToken { Data: true },
                ReplyToObject = checked((int)PdfTokenNavigator.ObjectIdOf(PdfTokenNavigator.Get(dict, "IRT")).ObjectNumber),
                IsLocked = obj == 0 || (flags & (64 | 128)) != 0, IsContentLocked = obj == 0 || (flags & (64 | 512)) != 0,
                HiddenInViewer = (flags & (2 | 32)) != 0,
                Author = author, OriginalAuthor = author, Subject = subject, OriginalSubject = subject, Text = text, OriginalText = text,
                FontSizePt = size, Color = kind == PdfAnnotationKind.FreeText ? color : annotationColor ?? color,
                TextFont = font, Alignment = (int)PdfTokenNavigator.GetNumber(dict, "Q"),
                AppearanceRotation = (int)PdfTokenNavigator.GetNumber(dict, "Rotate"),
                SavedInk = kind == PdfAnnotationKind.FreehandInk ? ReadInk(document, dict, display) : [],
                InkWidth = Math.Max(0, width), InkColorComponents = bg,
                InkDash = dash.OfType<NumericToken>().Select(d => d.Double).Where(d => d >= 0).ToArray(),
                Opacity = Math.Clamp(Number(dict, "CA", 1), 0, 1),
                Background = annotationColor,
                Bounds = display.TransformBounds(ModelBounds.FromEdges(Math.Min(rect[0], rect[2]), Math.Min(rect[1], rect[3]),
                    Math.Max(rect[0], rect[2]), Math.Max(rect[1], rect[3])))
            });
        }
        return items;
    }

    // Resolve against the materialized page. Insertions, removed comments and duplicated pages
    // can all change the /Annots index, and different comments can share the same /NM.
    public static PdfAnnotationItem LocateForStyle(string file, int pageNumber, PageModel source, PdfAnnotationItem selected, bool duplicatedPage)
    {
        using var document = PdfDocument.Open(file, PdfReadOptions.Create());
        var page = document.GetPage(pageNumber);
        var crop = source.CropBox.IsEmpty ? source.MediaBox : source.CropBox;
        var actual = Read(document, page.Dictionary, pageNumber - 1, crop, source.Rotation);
        static string Name(PdfAnnotationItem item) => item.AnnotationIndex == 0 ? item.Id : item.SourceName;
        // Duplicating a page assigns fresh annotation names. Its page-space geometry is retained.
        bool SameLocation(ModelBounds b) => Math.Abs(b.Left - selected.Bounds.Left) < .01 && Math.Abs(b.Bottom - selected.Bounds.Bottom) < .01 &&
            Math.Abs(b.Width - selected.Bounds.Width) < .01 && Math.Abs(b.Height - selected.Bounds.Height) < .01;
        bool Matches(PdfAnnotationItem item) => (duplicatedPage ? SameLocation(item.Bounds) : Name(item) == Name(selected)) && item.Kind == selected.Kind &&
            item.Text == selected.Text && item.Author == selected.Author && item.ReplyToObject == 0 &&
            (selected.SourceSubtype == null || selected.SourceSubtype == item.SourceSubtype);
        var expected = source.ExistingComments.Where(a => !a.Removed).Concat(source.Annotations).Where(Matches).ToList();
        int position = expected.IndexOf(selected);
        var candidates = actual.Where(Matches).ToList();
        if (position < 0 || expected.Count != candidates.Count)
            throw new InvalidDataException("A seleção mudou na revisão atual. Selecione o comentário novamente.");
        var target = candidates[position];
        if (target.IsLocked || target.IsContentLocked) throw new InvalidOperationException("O comentário está bloqueado.");
        return target;
    }

    private static double StampTextSize(PdfDocument pdf, DictionaryToken dictionary, int page)
    {
        var appearance = PdfTokenNavigator.GetDictionary(pdf,dictionary,"AP");
        var normal = PdfTokenNavigator.GetStream(pdf,appearance,"N");
        if (normal == null || !PdfStreamDecoder.TryDecode(pdf,normal,out var bytes,out _)) return 0;
        try
        {
            using var input = new MemoryInputBytes(bytes);
            var parser = new PageContentParser(ReflectionGraphicsStateOperationFactory.Instance,new StackDepthGuard(256),true);
            var sizes = parser.Parse(page + 1,input,new ParsingOptions().Logger).OfType<SetFontAndSize>()
                .Select(op => op.Size).Where(s => double.IsFinite(s) && s > 0).Distinct().Take(2).ToArray();
            return sizes.Length == 1 ? sizes[0] : 0;
        }
        catch (Exception ex) when (ex is PdfDocumentFormatException or IOException or ArgumentException or
            InvalidOperationException or NotSupportedException or FormatException or OverflowException)
        {
            return 0;
        }
    }

    private static IReadOnlyList<IReadOnlyList<ModelPoint>> ReadInk(PdfDocument doc, DictionaryToken dict, ModelMatrix display)
    {
        var strokes = new List<IReadOnlyList<ModelPoint>>();
        foreach (var entry in PdfTokenNavigator.GetArray(doc, dict, "InkList"))
        {
            if (PdfTokenNavigator.Resolve(doc, entry) is not ArrayToken stroke || stroke.Length < 2 || stroke.Length % 2 != 0) return [];
            var points = new ModelPoint[stroke.Length / 2];
            for (int i = 0; i < points.Length; i++)
            {
                if (PdfTokenNavigator.Resolve(doc, stroke.Data[i * 2]) is not NumericToken x ||
                    PdfTokenNavigator.Resolve(doc, stroke.Data[i * 2 + 1]) is not NumericToken y || !double.IsFinite(x.Double + y.Double)) return [];
                var p = display.Transform(x.Double, y.Double);
                points[i] = new(p.X, p.Y);
            }
            strokes.Add(points);
        }
        return strokes;
    }
}
