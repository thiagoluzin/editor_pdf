using System.Globalization;
using System.Text;
using PDFStudio.DocumentModel;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Annotations;

/// <summary>
/// Constrói anotações, marcações visuais e fluxos de aparência em PDF (ISO 32000-1 §12.5).
/// </summary>
public static class PdfAnnotationEngine
{
    public const double DefaultFreeTextSize = 11;
    public static PdfAnnotationItem CreateTextMarkup(PdfAnnotationKind kind,int page,IReadOnlyList<ModelQuad> words)
    {
        if(words.Count==0) throw new ArgumentException("Selecione um trecho da página.",nameof(words));
        var bounds=words.Aggregate(ModelBounds.Empty,(total,q)=>total.Union(q.Bounds));
        var item=kind switch
        {
            PdfAnnotationKind.Highlight=>CreateHighlight(page,bounds),
            PdfAnnotationKind.Underline=>CreateUnderline(page,bounds),
            PdfAnnotationKind.StrikeOut=>CreateStrikeOut(page,bounds),
            _=>throw new ArgumentOutOfRangeException(nameof(kind))
        };
        item.Bounds=bounds;
        item.MarkupQuads=words;
        return item;
    }
    public static PdfAnnotationItem CreateHighlight(int pageIndex, ModelBounds bounds, ModelColor? color = null, string note = "") => new()
    {
        PageIndex = pageIndex,
        Kind = PdfAnnotationKind.Highlight,
        Bounds = NormalizeBounds(bounds),
        Color = color ?? ModelColor.FromRgb(1.0, 0.92, 0.23),
        Opacity = 0.35,
        Text = note,
    };

    public static PdfAnnotationItem CreateUnderline(int pageIndex, ModelBounds bounds, ModelColor? color = null) => new()
    {
        PageIndex = pageIndex,
        Kind = PdfAnnotationKind.Underline,
        Bounds = NormalizeBounds(bounds),
        Color = color ?? ModelColor.FromRgb(0.11, 0.45, 0.85),
        Opacity = 0.9,
    };

    public static PdfAnnotationItem CreateStrikeOut(int pageIndex, ModelBounds bounds, ModelColor? color = null) => new()
    {
        PageIndex = pageIndex,
        Kind = PdfAnnotationKind.StrikeOut,
        Bounds = NormalizeBounds(bounds),
        Color = color ?? ModelColor.FromRgb(0.85, 0.14, 0.14),
        Opacity = 0.9,
    };

    public static PdfAnnotationItem CreateStickyNote(int pageIndex, double xPt, double yPt, string noteText, ModelColor? color = null) => new()
    {
        PageIndex = pageIndex,
        Kind = PdfAnnotationKind.StickyNote,
        Bounds = new ModelBounds(xPt, yPt, 24, 24),
        Color = color ?? ModelColor.FromRgb(1.0, 0.86, 0.28),
        Opacity = 0.95,
        Text = string.IsNullOrWhiteSpace(noteText) ? "Nota" : noteText.Trim(),
        FontSizePt = 9.0,
    };

    public static PdfAnnotationItem CreateStamp(int pageIndex, ModelBounds bounds, string label, ModelColor? color = null) => new()
    {
        PageIndex = pageIndex,
        Kind = PdfAnnotationKind.Stamp,
        Bounds = NormalizeBounds(bounds, minWidth: 110, minHeight: 34),
        Color = color ?? ModelColor.FromRgb(0.84, 0.12, 0.12),
        Opacity = 0.85,
        Text = string.IsNullOrWhiteSpace(label) ? "APROVADO" : label.Trim().ToUpperInvariant(),
        FontSizePt = 14.0,
    };

    public static PdfAnnotationItem CreateFreeText(int pageIndex, ModelBounds bounds, string text) => new()
    {
        PageIndex = pageIndex, Kind = PdfAnnotationKind.FreeText, Bounds = bounds, Text = text,
        FontSizePt = DefaultFreeTextSize, Color = ModelColor.Black, Background = ModelColor.FromRgb(1, 1, 1), Opacity = 1
    };

    public static PdfAnnotationItem CreateRectangle(int pageIndex, ModelBounds bounds, ModelColor? color = null) => new()
    {
        PageIndex = pageIndex,
        Kind = PdfAnnotationKind.Rectangle,
        InkWidth = 2,
        Bounds = NormalizeBounds(bounds),
        Color = color ?? ModelColor.FromRgb(0.84, 0.12, 0.12),
        Opacity = 0.9,
    };

    public static PdfAnnotationItem CreateInk(int pageIndex, IReadOnlyList<ModelPoint> points, ModelColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0)
        {
            throw new ArgumentException("O traço livre exige pelo menos um ponto.", nameof(points));
        }

        var item = new PdfAnnotationItem
        {
            PageIndex = pageIndex,
            Kind = PdfAnnotationKind.FreehandInk,
            Bounds = InkBounds([points], 2.2),
            Color = color ?? ModelColor.FromRgb(0.11, 0.45, 0.85),
            Opacity = 0.95,
        };
        item.Points.AddRange(points);
        return item;
    }

    internal static ModelBounds InkBounds(IReadOnlyList<IReadOnlyList<ModelPoint>> strokes, double width)
    {
        var b = ModelBounds.FromPoints(strokes.SelectMany(s => s).Select(p => (p.X, p.Y)));
        var radius = Math.Max(.5, width / 2);
        return ModelBounds.FromEdges(b.Left-radius, b.Bottom-radius, b.Right+radius, b.Top+radius);
    }

    internal static string InkList(PdfAnnotationItem item, ModelMatrix frame) => "[" + string.Join(" ",
        item.InkStrokes.Select(stroke => "[" + string.Join(" ", stroke.Select(p =>
        {
            var at = frame.Transform(p.X,p.Y);
            return N(at.X) + " " + N(at.Y);
        })) + "]")) + "]";

    public static bool IsInteractiveCommentAnnotation(PdfAnnotationKind kind) => kind is
        PdfAnnotationKind.Highlight or
        PdfAnnotationKind.Underline or
        PdfAnnotationKind.StrikeOut or
        PdfAnnotationKind.StickyNote or
        PdfAnnotationKind.Stamp or
        PdfAnnotationKind.Rectangle or
        PdfAnnotationKind.FreeText or
        PdfAnnotationKind.FreehandInk;

    /// <summary>
    /// Gera o dicionário PDF ISO 32000-1 <c>/Type /Annot</c> quando aplicável.
    /// </summary>
    public static string? BuildAnnotationDictionary(PdfAnnotationItem item, ModelMatrix? displayToPage = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!IsInteractiveCommentAnnotation(item.Kind))
        {
            return null;
        }

        var subtype = item.Kind switch
        {
            PdfAnnotationKind.Highlight => "/Highlight",
            PdfAnnotationKind.Underline => "/Underline",
            PdfAnnotationKind.StrikeOut => "/StrikeOut",
            PdfAnnotationKind.StickyNote => "/Text",
            PdfAnnotationKind.Stamp => "/Stamp",
            PdfAnnotationKind.Rectangle => "/Square",
            PdfAnnotationKind.FreeText => "/FreeText",
            PdfAnnotationKind.FreehandInk => "/Ink",
            _ => "/Highlight",
        };

        var frame = displayToPage ?? ModelMatrix.Identity;
        var b = frame.TransformBounds(item.Bounds);
        var sb = new StringBuilder();
        sb.Append("<< /Type /Annot /Subtype ").Append(subtype);
        sb.Append(" /Rect [").Append(N(b.Left)).Append(' ').Append(N(b.Bottom))
          .Append(' ').Append(N(b.Right)).Append(' ').Append(N(b.Top)).Append(']');
        var color = item.Kind == PdfAnnotationKind.FreeText ? item.Background : item.Color;
        if (color is { } c) sb.Append(" /C [").Append(N(c.R / 255.0)).Append(' ')
          .Append(N(c.G / 255.0)).Append(' ').Append(N(c.B / 255.0)).Append(']');
        sb.Append(" /CA ").Append(N(Math.Clamp(item.Opacity, 0, 1)));
        sb.Append(" /T ").Append(PdfDictionaryText.TextString(item.Author));
        if (item.Subject.Length > 0) sb.Append(" /Subj ").Append(PdfDictionaryText.TextString(item.Subject));
        sb.Append(" /NM ").Append(PdfDictionaryText.TextString(item.Id));

        if (!string.IsNullOrEmpty(item.Text))
        {
            sb.Append(" /Contents ").Append(PdfDictionaryText.TextString(item.Text));
        }

        if (item.Kind == PdfAnnotationKind.FreeText)
        {
            sb.Append(" /DA (/Helv ").Append(N(item.FontSizePt)).Append(" Tf ")
                .Append(N(item.Color.R / 255d)).Append(' ').Append(N(item.Color.G / 255d)).Append(' ')
                .Append(N(item.Color.B / 255d)).Append(" rg) /Q 0 /BS << /W 0 >>");
        }
        else if (item.Kind == PdfAnnotationKind.Stamp)
        {
            sb.Append(item.StampImageData is null ? " /Name /Draft" : " /Name /PSImage");
        }
        else if (item.Kind == PdfAnnotationKind.StickyNote)
        {
            sb.Append(" /Name /Comment");
        }
        else if (item.Kind is PdfAnnotationKind.Highlight or PdfAnnotationKind.Underline or PdfAnnotationKind.StrikeOut)
        {
            var box = item.Bounds;
            sb.Append(" /QuadPoints [");
            foreach (var q in item.MarkupQuads.Count==0 ? [ModelQuad.FromBoundsTopLeft(box)] : item.MarkupQuads)
            {
                Point(q.P0.X,q.P0.Y); Point(q.P1.X,q.P1.Y);
                Point(q.P3.X,q.P3.Y); Point(q.P2.X,q.P2.Y);
            }
            sb.Append(']');
        }
        else if (item.Kind == PdfAnnotationKind.Rectangle)
        {
            sb.Append(" /BS << /W ").Append(N(item.InkWidth)).Append(" >>");
            if (item.InteriorColor is { } fill)
                sb.Append(" /IC [").Append(N(fill.R / 255d)).Append(' ').Append(N(fill.G / 255d)).Append(' ').Append(N(fill.B / 255d)).Append(']');
        }
        else if (item.Kind == PdfAnnotationKind.FreehandInk)
        {
            sb.Append(" /InkList ").Append(InkList(item, frame)).Append(" /BS << /W ").Append(N(item.InkWidth)).Append(" >>");
        }

        sb.Append(" /F 4 >>");
        return sb.ToString();

        void Point(double x, double y)
        {
            var p = frame.Transform(x, y);
            sb.Append(N(p.X)).Append(' ').Append(N(p.Y)).Append(' ');
        }
    }

    /// <summary>
    /// Monta o content stream visual (Latin-1) para renderização imediata em qualquer leitor PDF.
    /// </summary>
    public static byte[] BuildOverlayContentStream(
        IReadOnlyList<PdfAnnotationItem> items,
        string fontResourceName,
        string highlightExtGStateName,
        string watermarkExtGStateName,
        string? displayFrameCm = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        var sb = new StringBuilder();
        sb.Append("q\n");
        if (!string.IsNullOrWhiteSpace(displayFrameCm))
        {
            sb.Append(displayFrameCm).Append('\n');
        }

        foreach (var item in items)
        {
            AppendAnnotationOperators(sb, item, fontResourceName, highlightExtGStateName, watermarkExtGStateName);
        }

        sb.Append("Q\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static void AppendAnnotationOperators(
        StringBuilder sb,
        PdfAnnotationItem item,
        string fontName,
        string highlightGs,
        string watermarkGs)
    {
        var b = item.Bounds;
        var r = N(item.Color.R / 255.0);
        var g = N(item.Color.G / 255.0);
        var bl = N(item.Color.B / 255.0);

        sb.Append("q\n");
        if (item.MarkupQuads.Count>0 && item.Kind is PdfAnnotationKind.Highlight or PdfAnnotationKind.Underline or PdfAnnotationKind.StrikeOut)
        {
            sb.Append('/').Append(highlightGs).Append(" gs\n");
            sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl)
                .Append(item.Kind==PdfAnnotationKind.Highlight ? " rg\n" : " RG 1.4 w\n");
            foreach (var q in item.MarkupQuads)
            {
                void Vertex(ModelPoint p,string op) => sb.Append(N(p.X)).Append(' ').Append(N(p.Y)).Append(op);
                if (item.Kind==PdfAnnotationKind.Highlight)
                {
                    Vertex(q.P0," m "); Vertex(q.P1," l "); Vertex(q.P2," l "); Vertex(q.P3," l h f\n");
                }
                else
                {
                    double fraction=item.Kind==PdfAnnotationKind.Underline ? 0.1 : 0.5;
                    ModelPoint Between(ModelPoint low,ModelPoint high) => new(low.X+(high.X-low.X)*fraction,low.Y+(high.Y-low.Y)*fraction);
                    Vertex(Between(q.P3,q.P0)," m "); Vertex(Between(q.P2,q.P1)," l S\n");
                }
            }
            sb.Append("Q\n");
            return;
        }
        switch (item.Kind)
        {
            case PdfAnnotationKind.Highlight:
                sb.Append('/').Append(highlightGs).Append(" gs\n");
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" rg\n");
                sb.Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
                  .Append(N(b.Width)).Append(' ').Append(N(b.Height)).Append(" re f\n");
                break;

            case PdfAnnotationKind.Underline:
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" RG\n");
                sb.Append("1.6 w\n");
                sb.Append(N(b.Left)).Append(' ').Append(N(b.Bottom + 1.5)).Append(" m ")
                  .Append(N(b.Right)).Append(' ').Append(N(b.Bottom + 1.5)).Append(" l S\n");
                break;

            case PdfAnnotationKind.StrikeOut:
                var midY = b.Bottom + (b.Height * 0.5);
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" RG\n");
                sb.Append("1.6 w\n");
                sb.Append(N(b.Left)).Append(' ').Append(N(midY)).Append(" m ")
                  .Append(N(b.Right)).Append(' ').Append(N(midY)).Append(" l S\n");
                break;

            case PdfAnnotationKind.Rectangle:
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" RG\n");
                sb.Append(N(item.InkWidth)).Append(" w\n");
                if (item.InteriorColor is { } fill)
                    sb.Append(N(fill.R / 255d)).Append(' ').Append(N(fill.G / 255d)).Append(' ').Append(N(fill.B / 255d)).Append(" rg\n");
                string paint = (item.InteriorColor.HasValue, item.InkWidth > 0) switch
                {
                    (true, true) => "B", (true, false) => "f", (false, true) => "S", _ => "n"
                };
                sb.Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
                  .Append(N(b.Width)).Append(' ').Append(N(b.Height)).Append(" re ").Append(paint).Append('\n');
                break;

            case PdfAnnotationKind.FreehandInk:
                if (item.SourceObject > 0)
                {
                    var color = item.InkColorComponents;
                    sb.AppendLine(color.Count is 1 or 3 or 4 ? string.Join(" ", color.Select(N)) +
                        (color.Count == 4 ? " K" : color.Count == 3 ? " RG" : " G") : "0 G");
                }
                else sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" RG\n");
                sb.Append(N(item.InkWidth)).Append(" w 1 J 1 j\n");
                if (item.InkDash.Any(n => n > 0)) sb.Append('[').Append(string.Join(" ", item.InkDash.Select(N))).Append("] 0 d\n");
                foreach (var stroke in item.InkStrokes.Where(s => s.Count > 0))
                {
                    sb.Append(N(stroke[0].X)).Append(' ').Append(N(stroke[0].Y)).Append(" m\n");
                    if (stroke.Count == 1) sb.Append(N(stroke[0].X)).Append(' ').Append(N(stroke[0].Y)).Append(" l\n");
                    foreach (var point in stroke.Skip(1))
                        sb.Append(N(point.X)).Append(' ').Append(N(point.Y)).Append(" l\n");
                    sb.Append("S\n");
                }
                break;

            case PdfAnnotationKind.StickyNote:
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" rg\n");
                sb.Append("0.65 0.50 0.05 RG 1.2 w\n");
                sb.Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
                  .Append(N(b.Width)).Append(' ').Append(N(b.Height)).Append(" re B\n");
                sb.Append("0.25 0.2 0.05 rg BT /").Append(fontName).Append(" 9 Tf 1 0 0 1 ")
                  .Append(N(b.Left + 7)).Append(' ').Append(N(b.Bottom + 7)).Append(" Tm (!) Tj ET\n");
                break;

            case PdfAnnotationKind.Stamp:
                sb.Append("1 1 1 rg ").Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" RG 2.4 w\n");
                sb.Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
                  .Append(N(b.Width)).Append(' ').Append(N(b.Height)).Append(" re B\n");
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" rg\n");
                var padding = Math.Min(10,b.Width/15);
                var stampFontPt = Math.Min(item.FontSizePt,b.Height*0.55);
                sb.Append("BT /").Append(fontName).Append(' ').Append(N(stampFontPt)).Append(" Tf\n");
                sb.Append("1 0 0 1 ").Append(N(b.Left + padding)).Append(' ')
                  .Append(N(b.Bottom + (b.Height - stampFontPt) * 0.5 + Math.Min(2,b.Height/20))).Append(" Tm\n");
                sb.Append('(').Append(EscapePdfString(item.Text)).Append(") Tj ET\n");
                break;

            case PdfAnnotationKind.Watermark:
                sb.Append('/').Append(watermarkGs).Append(" gs\n");
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" rg\n");
                var cx = b.Left + b.Width * 0.5;
                var cy = b.Bottom + b.Height * 0.5;
                var rad = item.RotationDegrees * Math.PI / 180.0;
                var cos = Math.Cos(rad);
                var sin = Math.Sin(rad);
                var wmSize = Math.Max(16.0, item.FontSizePt);
                var approxHalfWidth = Math.Max(20.0, item.Text.Length * wmSize * 0.27);
                sb.Append("BT /").Append(fontName).Append(' ').Append(N(wmSize)).Append(" Tf\n");
                sb.Append(N(cos)).Append(' ').Append(N(sin)).Append(' ')
                  .Append(N(-sin)).Append(' ').Append(N(cos)).Append(' ')
                  .Append(N(cx - approxHalfWidth * cos)).Append(' ')
                  .Append(N(cy - approxHalfWidth * sin)).Append(" Tm\n");
                sb.Append('(').Append(EscapePdfString(item.Text)).Append(") Tj ET\n");
                break;

            case PdfAnnotationKind.HeaderFooter:
            case PdfAnnotationKind.BatesNumber:
                if (item.Kind == PdfAnnotationKind.BatesNumber) sb.Append("/Artifact << /Type /Pagination /PDFStudioMark /Bates >> BDC\n");
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" rg\n");
                var pt = Math.Max(7.0, item.FontSizePt);
                sb.Append("BT /").Append(fontName).Append(' ').Append(N(pt)).Append(" Tf\n");
                sb.Append("1 0 0 1 ").Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(" Tm\n");
                sb.Append('(').Append(EscapePdfString(item.Text)).Append(") Tj ET\n");
                if (item.Kind == PdfAnnotationKind.BatesNumber) sb.Append("EMC\n");
                break;

            case PdfAnnotationKind.Redaction:
                sb.Append("0 0 0 rg\n");
                sb.Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
                  .Append(N(b.Width)).Append(' ').Append(N(b.Height)).Append(" re f\n");
                break;
        }
        sb.Append("Q\n");
    }

    private static ModelBounds NormalizeBounds(ModelBounds bounds, double minWidth = 12, double minHeight = 8) =>
        new(bounds.Left, bounds.Bottom, Math.Max(minWidth, bounds.Width), Math.Max(minHeight, bounds.Height));

    internal static string EscapePdfString(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            if (ch is '\\' or '(' or ')')
            {
                sb.Append('\\').Append(ch);
            }
            else if (ch is >= ' ' and <= '~')
            {
                sb.Append(ch);
            }
            else
            {
                // Converte caracteres WinAnsi comuns para octal seguro em Latin-1
                var b = Encoding.Latin1.GetBytes([ch])[0];
                sb.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
            }
        }
        return sb.ToString();
    }

    private static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
}
