using System.Globalization;
using System.Text;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

/// <summary>
/// Constrói anotações, marcações visuais e fluxos de aparência em PDF (ISO 32000-1 §12.5).
/// </summary>
public static class PdfAnnotationEngine
{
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

    public static PdfAnnotationItem CreateRectangle(int pageIndex, ModelBounds bounds, ModelColor? color = null) => new()
    {
        PageIndex = pageIndex,
        Kind = PdfAnnotationKind.Rectangle,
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

        var minX = points.Min(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxX = points.Max(p => p.X);
        var maxY = points.Max(p => p.Y);

        var item = new PdfAnnotationItem
        {
            PageIndex = pageIndex,
            Kind = PdfAnnotationKind.FreehandInk,
            Bounds = new ModelBounds(minX, minY, Math.Max(4, maxX - minX), Math.Max(4, maxY - minY)),
            Color = color ?? ModelColor.FromRgb(0.11, 0.45, 0.85),
            Opacity = 0.95,
        };
        item.Points.AddRange(points);
        return item;
    }

    public static bool IsInteractiveCommentAnnotation(PdfAnnotationKind kind) => kind is
        PdfAnnotationKind.Highlight or
        PdfAnnotationKind.Underline or
        PdfAnnotationKind.StrikeOut or
        PdfAnnotationKind.StickyNote or
        PdfAnnotationKind.Stamp or
        PdfAnnotationKind.Rectangle or
        PdfAnnotationKind.FreehandInk;

    /// <summary>
    /// Gera o dicionário PDF ISO 32000-1 <c>/Type /Annot</c> quando aplicável.
    /// </summary>
    public static string? BuildAnnotationDictionary(PdfAnnotationItem item)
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
            PdfAnnotationKind.FreehandInk => "/Ink",
            _ => "/Highlight",
        };

        var b = item.Bounds;
        var sb = new StringBuilder();
        sb.Append("<< /Type /Annot /Subtype ").Append(subtype);
        sb.Append(" /Rect [").Append(N(b.Left)).Append(' ').Append(N(b.Bottom))
          .Append(' ').Append(N(b.Right)).Append(' ').Append(N(b.Top)).Append(']');
        sb.Append(" /C [").Append(N(item.Color.R / 255.0)).Append(' ')
          .Append(N(item.Color.G / 255.0)).Append(' ')
          .Append(N(item.Color.B / 255.0)).Append(']');
        sb.Append(" /CA ").Append(N(Math.Clamp(item.Opacity, 0.05, 1.0)));
        sb.Append(" /T (").Append(EscapePdfString(item.Author)).Append(')');

        if (!string.IsNullOrEmpty(item.Text))
        {
            sb.Append(" /Contents (").Append(EscapePdfString(item.Text)).Append(')');
        }

        if (item.Kind == PdfAnnotationKind.Stamp)
        {
            sb.Append(" /Name /Draft");
        }
        else if (item.Kind == PdfAnnotationKind.StickyNote)
        {
            sb.Append(" /Name /Comment");
        }
        else if (item.Kind is PdfAnnotationKind.Highlight or PdfAnnotationKind.Underline or PdfAnnotationKind.StrikeOut)
        {
            sb.Append(" /QuadPoints [")
              .Append(N(b.Left)).Append(' ').Append(N(b.Top)).Append(' ')
              .Append(N(b.Right)).Append(' ').Append(N(b.Top)).Append(' ')
              .Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
              .Append(N(b.Right)).Append(' ').Append(N(b.Bottom)).Append(']');
        }
        else if (item.Kind == PdfAnnotationKind.FreehandInk && item.Points.Count > 0)
        {
            sb.Append(" /InkList [[");
            foreach (var pt in item.Points)
            {
                sb.Append(N(pt.X)).Append(' ').Append(N(pt.Y)).Append(' ');
            }
            sb.Append("]]");
        }

        sb.Append(" /F 4 >>");
        return sb.ToString();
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
                sb.Append("2 w\n");
                sb.Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(' ')
                  .Append(N(b.Width)).Append(' ').Append(N(b.Height)).Append(" re S\n");
                break;

            case PdfAnnotationKind.FreehandInk:
                if (item.Points.Count >= 2)
                {
                    sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" RG\n");
                    sb.Append("2.2 w 1 J 1 j\n");
                    sb.Append(N(item.Points[0].X)).Append(' ').Append(N(item.Points[0].Y)).Append(" m\n");
                    for (var i = 1; i < item.Points.Count; i++)
                    {
                        sb.Append(N(item.Points[i].X)).Append(' ').Append(N(item.Points[i].Y)).Append(" l\n");
                    }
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
                var stampFontPt = Math.Max(10.0, Math.Min(item.FontSizePt, b.Height * 0.55));
                sb.Append("BT /").Append(fontName).Append(' ').Append(N(stampFontPt)).Append(" Tf\n");
                sb.Append("1 0 0 1 ").Append(N(b.Left + 10)).Append(' ')
                  .Append(N(b.Bottom + (b.Height - stampFontPt) * 0.5 + 2)).Append(" Tm\n");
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
                sb.Append(r).Append(' ').Append(g).Append(' ').Append(bl).Append(" rg\n");
                var pt = Math.Max(7.0, item.FontSizePt);
                sb.Append("BT /").Append(fontName).Append(' ').Append(N(pt)).Append(" Tf\n");
                sb.Append("1 0 0 1 ").Append(N(b.Left)).Append(' ').Append(N(b.Bottom)).Append(" Tm\n");
                sb.Append('(').Append(EscapePdfString(item.Text)).Append(") Tj ET\n");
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
