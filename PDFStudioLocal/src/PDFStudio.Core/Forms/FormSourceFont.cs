using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

internal sealed class FormSourceFont
{
    private readonly bool _cid;
    private readonly Dictionary<int, (ushort Code, double Width)> _glyphs = [];
    public string Reference { get; }

    private FormSourceFont(bool cid, string reference)
    {
        _cid = cid;
        Reference = reference;
    }

    public static FormSourceFont? ForText(FontInfo? font, string text)
    {
        if (font is not { Reference: { } reference, HorizontalWidths: { } widths } ||
            font.IsCid && (font.Encoding != "Identity-H" || font.UnicodeToCid is null)) return null;
        var (number, generation) = PdfDictionaryText.ReadReference(reference, 0);
        if (number <= 0 || generation < 0) return null;
        var result = new FormSourceFont(font.IsCid, PdfDictionaryText.ReferenceWithGeneration(number, generation));
        foreach (var rune in text.EnumerateRunes())
        {
            if (result._glyphs.ContainsKey(rune.Value)) continue;
            ushort code;
            if (font.IsCid)
            {
                if (!font.UnicodeToCid!.TryGetValue(rune.Value, out code)) return null;
            }
            else
            {
                byte b;
                if (font.SimpleCharacterCodes is { } mapping)
                {
                    if (!mapping.TryGetValue(rune.Value, out b)) return null;
                }
                else if (font.Encoding != "WinAnsiEncoding" || !rune.IsBmp || !WinAnsiEncoding.TryToByte((char)rune.Value, out b))
                    return null;
                if (font.IsGlyphAbsentFor(b)) return null;
                code = b;
            }
            var width = widths.TryGetValue(code, out var w) ? w : font.DefaultHorizontalWidth;
            if (width is null || !double.IsFinite(width.Value)) return null;
            result._glyphs.Add(rune.Value, (code, width.Value));
        }
        return result;
    }

    internal static FormSourceFont ForEmbedded(TrueTypeFontProgram program, int number, string text)
    {
        var result = new FormSourceFont(true, PdfDictionaryText.Reference(number));
        foreach (var scalar in text.EnumerateRunes().Select(r => r.Value).Distinct())
        {
            int glyph = program.GetGlyphId(scalar);
            if (glyph <= 0 || program.PdfCid(scalar) is not ushort code)
                throw new InvalidDataException($"A fonte do campo não contém U+{scalar:X4}.");
            result._glyphs.Add(scalar, (code, SimpleFontEmbedder.PdfWidth(program, glyph)));
        }
        return result;
    }

    public string Token(string value)
    {
        using var bytes = new MemoryStream();
        foreach (var rune in value.EnumerateRunes())
        {
            var code = _glyphs[rune.Value].Code;
            if (_cid) bytes.WriteByte((byte)(code >> 8));
            bytes.WriteByte((byte)code);
        }
        var encoded = bytes.ToArray();
        return _cid ? "<" + Convert.ToHexString(encoded) + ">" :
            "(" + Annotations.PdfAnnotationEngine.EscapePdfString(Encoding.Latin1.GetString(encoded)) + ")";
    }

    public double Measure(string value, double size)
    {
        double sum = 0;
        foreach (var rune in value.EnumerateRunes()) sum += _glyphs[rune.Value].Width;
        return size * sum / 1000;
    }
}
