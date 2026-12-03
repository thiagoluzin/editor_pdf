using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace PDFStudio.Core.Editing;

public static partial class TrueTypeSubsetter
{
    // A CID font may keep the Unicode correspondence outside the font file.
    // Provide it to Windows in a local copy that retains the PDF's original outlines.
    public static byte[] WithPreviewCharacterMap(byte[] source, IReadOnlyDictionary<int, ushort> pairs)
    {
        if (!TryParseDirectory(source, out uint version, out var tables) || version != 0x00010000 ||
            !tables.TryGetValue("head", out var head) || head.Length < 54 ||
            !tables.TryGetValue("maxp", out var maxp) || maxp.Length < 6 ||
            tables.Values.Sum(table => (long)table.Length) > source.Length) return source;
        int count = BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(maxp.Offset + 4));
        var mappings = pairs.Where(p => Rune.IsValid(p.Key) && p.Value > 0 && p.Value < count).OrderBy(p => p.Key).ToArray();
        if (mappings.Length == 0) return source;
        var original = TrueTypeFontProgram.Load(source);
        if (original is not null && mappings.All(p => original.GetGlyphId(p.Key) == p.Value)) return source;

        var groups = new List<(int Start, int End, int Glyph)>();
        foreach (var (code, glyph) in mappings)
        {
            if (groups.Count > 0 && groups[^1] is var last && code == last.End + 1 && glyph == last.Glyph + code - last.Start)
                groups[^1] = (last.Start, code, last.Glyph);
            else groups.Add((code, code, glyph));
        }
        int segments = groups.Count + 1;
        bool bmp = groups[^1].End < 0xffff && segments <= 8189;
        byte[] cmap = new byte[12 + (bmp ? 16 + 8 * segments : 16 + 12 * groups.Count)];
        void U16(int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(cmap.AsSpan(at), (ushort)value);
        void U32(int at, int value) => BinaryPrimitives.WriteUInt32BigEndian(cmap.AsSpan(at), (uint)value);
        U16(2, 1); U16(4, 3); U16(6, bmp ? 1 : 10); U32(8, 12);
        if (bmp)
        {
            U16(12, 4); U16(14, cmap.Length - 12); U16(18, 2 * segments);
            int power = BitOperations.Log2((uint)segments);
            U16(20, 2 << power); U16(22, power); U16(24, 2 * segments - (2 << power));
            groups.Add((0xffff, 0xffff, 0));
            int ends = 26, starts = ends + 2 * segments + 2, deltas = starts + 2 * segments;
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                U16(ends + 2 * i, group.End);
                U16(starts + 2 * i, group.Start);
                U16(deltas + 2 * i, group.Glyph - group.Start);
            }
        }
        else
        {
            U16(12, 12); U32(16, cmap.Length - 12); U32(24, groups.Count);
            for (int i = 0; i < groups.Count; i++)
            {
                int at = 28 + 12 * i;
                U32(at, groups[i].Start); U32(at + 4, groups[i].End); U32(at + 8, groups[i].Glyph);
            }
        }
        var rebuilt = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (tag, table) in tables)
            if (tag is not ("cmap" or "DSIG")) rebuilt.Add(tag, source.AsSpan(table.Offset, table.Length).ToArray());
        rebuilt["head"].AsSpan(8, 4).Clear();
        rebuilt.Add("cmap", cmap);
        return AssembleSfnt(version, rebuilt);
    }
}
