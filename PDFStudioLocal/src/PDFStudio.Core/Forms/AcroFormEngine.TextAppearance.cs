using System.Globalization;
using System.Text;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using SkiaSharp;

namespace PDFStudio.Core.Forms;

public static partial class AcroFormEngine
{
    private static (string Font, FontInfo? Source, double Size, ModelColor Color) ReadTextStyle(string? da, string? fonts, PdfTextObjectReader reader)
    {
        var (alias, size, color) = ParseDefaultAppearance(da);
        if (alias is not null && fonts is not null && reader.DictionaryEntry(fonts, alias) is { } resource)
        {
            var number = ReadReference(fonts, alias);
            return (ReadName(resource, "BaseFont") ?? "Helvetica", number > 0 ? reader.ReadFontResource(alias, number) : null, size, color);
        }
        return ("Helvetica", null, size, color);
    }

    internal static (string? Alias, double Size, ModelColor Color) ParseDefaultAppearance(string? da)
    {
        string? alias = null;
        double size = 0;
        var color = ModelColor.Black;
        var operands = (da ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < operands.Length; i++)
        {
            if (operands[i] == "Tf" && i >= 2 && double.TryParse(operands[i - 1], CultureInfo.InvariantCulture, out var pt) && double.IsFinite(pt))
            {
                size = Math.Max(0, pt);
                alias = operands[i - 2].TrimStart('/');
            }
            var count = operands[i] switch { "g" => 1, "rg" => 3, "k" => 4, _ => 0 };
            if (count > 0 && i >= count)
                color = ReadAppearanceColor(string.Join(' ', operands, i - count, count)) ?? color;
        }
        return (alias, size, color);
    }

    private static ModelColor? ReadAppearanceColor(string? token)
    {
        if (token is null) return null;
        var parts = token.Trim('[', ']').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var values = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!double.TryParse(parts[i], CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i])) return null;
        return values switch
        {
            [var g] => ModelColor.FromGray(g),
            [var r, var g, var b] => ModelColor.FromRgb(r, g, b),
            [var c, var m, var y, var k] => ModelColor.FromCmyk(c, m, y, k),
            _ => null
        };
    }

    private static string Rgb(ModelColor c) => $"{N(c.R / 255d)} {N(c.G / 255d)} {N(c.B / 255d)}";

    private static string StandardFont(string font) => font switch
    {
        "Courier" or "Courier-Bold" or "Courier-Oblique" or "Courier-BoldOblique" or
        "Helvetica" or "Helvetica-Bold" or "Helvetica-Oblique" or "Helvetica-BoldOblique" or
        "Times-Roman" or "Times-Bold" or "Times-Italic" or "Times-BoldItalic" => font,
        _ => "Helvetica"
    };

    private static void DrawVariableText(StringBuilder content, PdfFormField field, string label, double width, double height,
        bool unicode, string? embeddedFamily, FormSourceFont? original)
    {
        var fontName = StandardFont(field.TextFont);
        var family = fontName.StartsWith("Times", StringComparison.Ordinal) ? "Times New Roman" :
            fontName.StartsWith("Courier", StringComparison.Ordinal) ? "Courier New" : "Arial";
        var italic = fontName.Contains("Italic", StringComparison.Ordinal) || fontName.Contains("Oblique", StringComparison.Ordinal);
        var bold = fontName.Contains("Bold", StringComparison.Ordinal);
        using var typeface = SKTypeface.FromFamilyName(embeddedFamily ?? family, bold ? (italic ? SKFontStyle.BoldItalic : SKFontStyle.Bold) :
            (italic ? SKFontStyle.Italic : SKFontStyle.Normal));
        using var measure = new SKFont(typeface, 1000);
        var pad = Math.Min(Math.Min(width, height) / 4, 2 + (field.BorderColor is null ? 0 : field.BorderWidth));
        var availableWidth = Math.Max(1, width - 2 * pad);
        var availableHeight = Math.Max(1, height - 2 * pad);
        var em = field.TextSize > 0 ? field.TextSize : Math.Min(availableHeight, 13);
        var comb = field.IsComb && field.MaxLength > 0 && !field.IsMultiline;
        var paragraphs = label.Replace('\t', ' ').ReplaceLineEndings("\n").Split('\n');
        var single = string.Join(" ", paragraphs);
        double Measure(string text, double size) => original?.Measure(text, size) ?? measure.MeasureText(text) * size / 1000;
        if (!field.IsMultiline && !comb && field.TextSize == 0)
        {
            var measured = Measure(single, em);
            if (measured > availableWidth) em *= availableWidth / measured;
        }
        var lines = field.IsMultiline ? Wrap(em) : [single];
        if (field.IsMultiline && field.TextSize == 0)
        {
            while (em > 2 && (1 + (lines.Count - 1) * 1.18) * em > availableHeight)
            {
                em = Math.Max(2, em * 0.85);
                lines = Wrap(em);
            }
        }
        content.Append($"{N(pad)} {N(pad)} {N(availableWidth)} {N(availableHeight)} re W n {Rgb(field.TextColor)} rg BT /Helv {N(em)} Tf\n");
        var baseline = field.IsMultiline ? height - pad - em * 0.86 : (height - em) * 0.5 + em * 0.19;
        if (comb)
        {
            var elements = StringInfo.GetTextElementEnumerator(single);
            var count = Math.Min(new StringInfo(single).LengthInTextElements, field.MaxLength);
            var cell = width / field.MaxLength;
            var start = field.TextAlignment switch { 2 => field.MaxLength - count, 1 => (field.MaxLength - count) / 2, _ => 0 };
            for (var i = 0; i < count && elements.MoveNext(); i++)
            {
                var glyph = elements.GetTextElement();
                Draw(glyph, (start + i + 0.5) * cell - Measure(glyph, em) / 2, baseline);
            }
        }
        else
        {
            foreach (var line in lines)
            {
                var extra = Math.Max(0, availableWidth - Measure(line, em));
                Draw(line, pad + (field.TextAlignment == 2 ? extra : field.TextAlignment == 1 ? extra / 2 : 0), baseline);
                baseline -= em * 1.18;
                if (baseline + em < pad) break;
            }
        }
        content.Append("ET\n");

        void Draw(string value, double x, double y) =>
            content.Append($"1 0 0 1 {N(x)} {N(y)} Tm {AppearanceToken(value, unicode, original)} Tj\n");

        List<string> Wrap(double size)
        {
            var result = new List<string>();
            foreach (var paragraph in paragraphs)
            {
                var pending = new StringBuilder();
                double occupied = 0;
                var elements = StringInfo.GetTextElementEnumerator(paragraph);
                var lastSpace = -1;
                while (elements.MoveNext())
                {
                    var ch = elements.GetTextElement();
                    var advance = Measure(ch, size);
                    if (occupied + advance > availableWidth && pending.Length > 0)
                    {
                        var cut = lastSpace > 0 ? lastSpace : pending.Length;
                        result.Add(pending.ToString(0, cut).TrimEnd());
                        pending.Remove(0, cut);
                        occupied = Measure(pending.ToString(), size);
                        lastSpace = -1;
                    }
                    pending.Append(ch);
                    occupied += advance;
                    if (char.IsWhiteSpace(ch, 0)) lastSpace = pending.Length;
                }
                result.Add(pending.ToString());
            }
            return result;
        }
    }
}
