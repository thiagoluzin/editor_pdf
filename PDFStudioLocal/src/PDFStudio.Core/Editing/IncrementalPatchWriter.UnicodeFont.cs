using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    private static string FontKey(int owner, string path, bool composite) =>
        owner.ToString(CultureInfo.InvariantCulture) + "|" + path + (composite ? "|Identity-H" : "");

    private static string InsertionFontKey(int owner, TextInsertionPlan insertion) =>
        FontKey(owner, insertion.FontFilePath, insertion.UsesUnicodeFont) +
        (insertion.Lines.Any(l => l.Glyphs is not null) ? "|Shaped" : "");

    private static string ReplacementFontKey(int owner, TextEditPlan edit) =>
        FontKey(owner, edit.EmbeddedFont!.FontFilePath, edit.EmbeddedFont.UsesUnicodeFont) +
        (edit.ShapedLine is not null ? "|Shaped" : "");

    private static void PrepareUnicodeFont(FontResource resource, IEnumerable<string> lines, ObjectNumberAllocator allocate)
    {
        foreach (string line in lines) resource.AddUnicodeText(line);
        resource.DescendantNumber = allocate.Next();
        resource.CidMapNumber = allocate.Next();
        resource.ToUnicodeNumber = allocate.Next();
    }

    private static void AddUnicodeFontObjects(FontResource font, List<AppendedObject> objects)
    {
        var program = font.Program;
        var codes = font.UnicodeCodes.Select(scalar => (
            Code: program.PdfCid(scalar) ?? throw new InvalidDataException($"Sem CID para U+{scalar:X4}."),
            Glyph: program.GetGlyphId(scalar), Text: char.ConvertFromUtf32(scalar)))
            .Concat(font.ShapedCids.Select(pair => (Code: pair.Value, Glyph: (int)pair.Key.GlyphId, Text: pair.Key.Text)))
            .OrderBy(pair => pair.Code).ToArray();
        var mapping = new byte[(codes[^1].Code + 1) * 2];
        var widths = new StringBuilder();
        foreach (var (code, glyph, text) in codes)
        {
            if (glyph <= 0 || glyph >= program.GlyphCount) throw new InvalidDataException($"Glifo ausente na fonte para '{text}'.");
            BinaryPrimitives.WriteUInt16BigEndian(mapping.AsSpan(code * 2), checked((ushort)glyph));
            widths.Append(CultureInfo.InvariantCulture, $"{(int)code} [{SimpleFontEmbedder.PdfWidth(program, glyph)}] ");
        }
        AddFontMappingStream(font.CidMapNumber, mapping, objects);
        AddFontMappingStream(font.ToUnicodeNumber, UnicodeCmap(codes.Where(p => p.Text.Length > 0)
            .Select(p => KeyValuePair.Create(p.Code, p.Text))), objects);
        string name = "/" + font.Font.BaseFontName;
        objects.Add(new(font.DescendantNumber, BuildDictionaryObject(font.DescendantNumber,
            $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont {name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
            $"/FontDescriptor {font.DescriptorObjectNumber} 0 R /CIDToGIDMap {font.CidMapNumber} 0 R /W [{widths}] >>")));
        objects.Add(new(font.FontObjectNumber, BuildDictionaryObject(font.FontObjectNumber,
            $"<< /Type /Font /Subtype /Type0 /BaseFont {name} /Encoding /Identity-H " +
            $"/DescendantFonts [{font.DescendantNumber} 0 R] /ToUnicode {font.ToUnicodeNumber} 0 R " +
            (font.ShapedCids.Count > 0 ? "/PDFStudioContextual true " : "") + ">>")));
    }

    private static void AddRecoveredCharacterMap(FontInfo font, PatchSource source,
        IReadOnlyDictionary<int, (long offset, int gen)> map, FontPlanSet changes, ObjectNumberAllocator allocator, List<AppendedObject> appended)
    {
        if (font.Reference is null || font.RecoveredCidText is not { Count: > 0 } recovered) return;
        var reference = PdfDictionaryText.ReadReference(font.Reference, 0);
        if (!map.TryGetValue(reference.objNum, out var entry) || entry.gen != reference.gen ||
            PendingDictionary(source, map, changes, reference.objNum) is not { } dictionary)
            throw new InvalidDataException("A fonte incorporada mudou desde a abertura do documento.");
        if (PdfDictionaryText.FindTopLevelKey(dictionary, "ToUnicode") >= 0) return;
        int number = allocator.Next();
        AddFontMappingStream(number, UnicodeCmap(recovered.OrderBy(p => p.Key)
            .Select(p => KeyValuePair.Create(p.Key, char.ConvertFromUtf32(p.Value)))), appended);
        changes.DictionaryPatches[reference.objNum] = SetDictEntryValue(dictionary, "ToUnicode", PdfDictionaryText.Reference(number));
    }

    private static void AddFontMappingStream(int number, byte[] data, List<AppendedObject> objects)
    {
        var compressed = Deflate(data);
        bool filtered = compressed.Length < data.Length;
        var dict = filtered ? $"<< /Length {LengthPlaceholder} /Filter /FlateDecode >>" : $"<< /Length {LengthPlaceholder} >>";
        objects.Add(new(number, BuildStreamObject(number, dict, filtered ? compressed : data)));
    }

    private static byte[] UnicodeCmap(IEnumerable<KeyValuePair<ushort, string>> codes)
    {
        var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /PDFStudioUnicode def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        foreach (var group in codes.Chunk(100))
        {
            cmap.Append(group.Length).Append(" beginbfchar\n");
            foreach (var (cid, text) in group)
            {
                string utf16 = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text));
                cmap.Append(CultureInfo.InvariantCulture, $"<{cid:X4}> <{utf16}>\n");
            }
            cmap.Append("endbfchar\n");
        }
        return Encoding.ASCII.GetBytes(cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString());
    }

    private static void AppendPositionedGlyphs(StringBuilder output, double size, double rise, FontResource font,
        TextInsertionLine line, IReadOnlyList<PositionedGlyph> glyphs)
    {
        output.Append("/Span << /ActualText <FEFF").Append(Convert.ToHexString(
            Encoding.BigEndianUnicode.GetBytes(line.Text))).Append("> >> BDC\n");
        double? row = null;
        double cursor = 0;
        foreach (var glyph in glyphs)
        {
            if (row != glyph.Y)
            {
                if (row.HasValue) output.Append("] TJ\n");
                row = glyph.Y;
                output.Append(Num(rise + glyph.Y)).Append(" Ts\n[");
            }
            double shift = (cursor - glyph.X) * 1000 / size;
            if (Math.Abs(shift) > 0.00001) output.Append(Num(shift)).Append(' ');
            ushort cid = font.ShapedCids[(glyph.GlyphId, glyph.ClusterText)];
            output.Append(CultureInfo.InvariantCulture, $"<{cid:X4}> ");
            cursor = glyph.X + SimpleFontEmbedder.PdfWidth(font.Program, glyph.GlyphId) * size / 1000;
        }
        if (row.HasValue)
        {
            output.Append(Num((cursor - line.WidthPt - line.XOffsetPt) * 1000 / size)).Append("] TJ\n");
            if (row != 0) output.Append(Num(rise)).Append(" Ts\n");
        }
        output.Append("EMC\n");
    }

    private static void AppendUnicodeLine(StringBuilder output, TextInsertionLine line, double size)
    {
        if (line.WordSpacingPt == 0 || !line.Text.Contains(' '))
        {
            output.Append('<').Append(Convert.ToHexString(line.Encoded)).Append("> Tj\n");
            return;
        }
        // Tw only applies to a single-byte space. Use explicit advances for two-byte CIDs.
        output.Append('[');
        int start = 0, end = 0;
        foreach (var rune in line.Text.EnumerateRunes())
        {
            end += 2;
            if (rune.Value != ' ') continue;
            output.Append('<').Append(Convert.ToHexString(line.Encoded.AsSpan(start, end - start)))
                .Append("> ").Append(Num(-1000 * line.WordSpacingPt / size)).Append(' ');
            start = end;
        }
        output.Append('<').Append(Convert.ToHexString(line.Encoded.AsSpan(start))).Append(">] TJ\n");
    }
}
