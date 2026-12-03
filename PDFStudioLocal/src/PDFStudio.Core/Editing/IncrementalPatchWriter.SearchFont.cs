using System.Globalization;
using System.Text;

namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    private static Dictionary<Rune, ushort>? AddSearchFont(int fontNumber, IEnumerable<SearchableTextLine> lines,
        ObjectNumberAllocator allocator, List<AppendedObject> objects)
    {
        var unique = lines.SelectMany(line => line.Text.EnumerateRunes()).Distinct().ToArray();
        if (unique.All(r => r.Value <= 255 && r.Value is not (>= 128 and <= 159)))
        {
            objects.Add(new(fontNumber, BuildDictionaryObject(fontNumber, SearchableFontDictionary)));
            return null;
        }
        if (unique.Length > ushort.MaxValue) throw new InvalidDataException("O conjunto de caracteres excede o limite de uma fonte PDF.");
        var codes = unique.Select((r, i) => (r, code: (ushort)(i + 1))).ToDictionary(pair => pair.r, pair => pair.code);
        // Each CID has its own Unicode value but uses the same empty outline and a 500-unit advance.
        var cidMap = new byte[(codes.Count + 1) * 2];
        var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /PDFStudioSearch def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        foreach (var group in codes.Chunk(100))
        {
            cmap.Append(CultureInfo.InvariantCulture, $"{group.Length} beginbfchar\n");
            foreach (var (rune, cid) in group)
            {
                cidMap[2 * cid + 1] = 1;
                var utf16 = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(rune.ToString()));
                cmap.Append(CultureInfo.InvariantCulture, $"<{cid:X4}> <{utf16}>\n");
            }
            cmap.Append("endbfchar\n");
        }
        cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        using var embedded = typeof(IncrementalPatchWriter).Assembly.GetManifestResourceStream("PDFStudio.Core.InvisibleText.ttf")!;
        using var bytes = new MemoryStream();
        embedded.CopyTo(bytes);
        int file = Stream(bytes.ToArray(), $"/Length1 {bytes.Length}");
        int mapping = Stream(cidMap);
        int unicode = Stream(Encoding.ASCII.GetBytes(cmap.ToString()));
        int descriptor = allocator.Next(), descendant = allocator.Next();
        objects.Add(new(descriptor, BuildDictionaryObject(descriptor,
            $"<< /Type /FontDescriptor /FontName /PDFStudioInvisible /Flags 5 /FontBBox [0 -200 500 800] /Ascent 800 /Descent -200 /CapHeight 800 /ItalicAngle 0 /StemV 80 /FontFile2 {file} 0 R >>")));
        objects.Add(new(descendant, BuildDictionaryObject(descendant,
            $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /PDFStudioInvisible /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 500 /CIDToGIDMap {mapping} 0 R /FontDescriptor {descriptor} 0 R >>")));
        objects.Add(new(fontNumber, BuildDictionaryObject(fontNumber,
            $"<< /Type /Font /Subtype /Type0 /BaseFont /PDFStudioInvisible /Encoding /Identity-H /DescendantFonts [{descendant} 0 R] /ToUnicode {unicode} 0 R >>")));
        return codes;

        int Stream(byte[] data, string additional = "")
        {
            int id = allocator.Next();
            objects.Add(new(id, BuildStreamObject(id, $"<< /Length {LengthPlaceholder} /Filter /FlateDecode {additional} >>", Deflate(data))));
            return id;
        }
    }
}
