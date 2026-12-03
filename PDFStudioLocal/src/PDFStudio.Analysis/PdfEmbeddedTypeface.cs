using PDFStudio.Security;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Core.Editing;
using System.Buffers.Binary;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

public static class PdfEmbeddedTypeface
{
    public static byte[]? Read(string path, FontInfo font, bool forTyping = false)
    {
        if (font.EmbeddedStreamNumber <= 0 || font.EmbeddedFileKey is not ("FontFile2" or "FontFile3")) return null;
        using var input = File.OpenRead(path);
        using var document = PdfDocument.Open(input, PdfReadOptions.Create());
        if (PdfTokenNavigator.ResolveById(document, font.EmbeddedStreamNumber, font.EmbeddedStreamGeneration) is not StreamToken stream ||
            !PdfStreamDecoder.TryDecode(document, stream, out var bytes, out _) || bytes.Length < 12) return null;
        // Windows can open standalone TrueType and OpenType containers. PDF Type1C
        // streams have a different format and cannot be used as a WPF font directly.
        if (bytes.AsSpan(0, 4).SequenceEqual("OTTO"u8)) return bytes;
        if (BinaryPrimitives.ReadUInt32BigEndian(bytes) != 0x00010000) return null;
        if (forTyping && font.Encoding is "Identity-H" or "Identity-V" && font.UnicodeToCid is { Count: > 0 } codes &&
            font.Reference?.Split(' ') is [var number, var generation, "R"] && long.TryParse(number, out var n) &&
            int.TryParse(generation, out var g) && PdfTokenNavigator.ResolveById(document, n, g) is DictionaryToken dict &&
            PdfTokenNavigator.GetArray(document, dict, "DescendantFonts") is [var childRef] &&
            PdfTokenNavigator.ResolveDictionary(document, childRef) is { } child && PdfTokenNavigator.GetName(child, "Subtype") == "CIDFontType2")
        {
            if (PdfTokenNavigator.Get(dict, "PDFStudioContextual") is BooleanToken { Data: true }) return bytes;
            var map = PdfTokenNavigator.Resolve(document, PdfTokenNavigator.Get(child, "CIDToGIDMap"));
            if (map is null or NameToken { Data: "Identity" }) return TrueTypeSubsetter.WithPreviewCharacterMap(bytes, codes);
            if (map is StreamToken gids && PdfStreamDecoder.TryDecode(document, gids, out var lookup, out _) &&
                lookup.Length <= 131072 && lookup.Length % 2 == 0)
            {
                var glyphs = codes.Where(entry => entry.Value < lookup.Length / 2).ToDictionary(entry => entry.Key,
                    entry => BinaryPrimitives.ReadUInt16BigEndian(lookup.AsSpan(entry.Value * 2)));
                return TrueTypeSubsetter.WithPreviewCharacterMap(bytes, glyphs);
            }
        }
        return bytes;
    }
}
