using System.Buffers.Binary;
using System.Text;

namespace PDFStudio.Core.Editing;

public sealed partial class TrueTypeFontProgram
{
    private Dictionary<int, ushort>? _supplementaryCids;

    // Independent edits using the same face must agree on every CID before the writer
    // merges their font resources. Keep the original BMP codes and use free slots for
    // supplementary characters in cmap order, even if two characters share a glyph.
    internal ushort? PdfCid(int scalar)
    {
        if (!Rune.IsValid(scalar)) return null;
        if (scalar <= ushort.MaxValue) return (ushort)scalar;
        if (_cmapFormat != 12) return null;
        var map = _supplementaryCids ??= ReadSupplementaryCids();
        return map.TryGetValue(scalar, out var cid) ? cid : null;
    }

    private Dictionary<int, ushort> ReadSupplementaryCids()
    {
        var table = _tables["cmap"];
        var cmap = _bytes.AsSpan(_cmapOffset, table.Offset + table.Length - _cmapOffset);
        if (cmap.Length < 16) return [];
        uint length = BinaryPrimitives.ReadUInt32BigEndian(cmap[4..]);
        uint groups = BinaryPrimitives.ReadUInt32BigEndian(cmap[12..]);
        if (length < 16 || length > cmap.Length || groups > (length - 16) / 12) return [];
        var used = new bool[65536];
        used[0] = true;
        var codes = new Dictionary<int, ushort>();
        int available = 1;
        long previous = -1;
        for (int i = 0; i < groups; i++)
        {
            var group = cmap[(16 + 12 * i)..];
            uint first = BinaryPrimitives.ReadUInt32BigEndian(group);
            uint last = BinaryPrimitives.ReadUInt32BigEndian(group[4..]);
            uint glyph = BinaryPrimitives.ReadUInt32BigEndian(group[8..]);
            if (first <= previous || last < first || last > 0x10ffff || (long)glyph + last - first >= GlyphCount) return [];
            previous = last;
            for (int scalar = (int)first + (glyph == 0 ? 1 : 0); scalar <= last; scalar++)
            {
                if (scalar <= ushort.MaxValue) { if (Rune.IsValid(scalar)) used[scalar] = true; continue; }
                while (available < used.Length && used[available]) available++;
                if (available == used.Length) return codes;
                codes.Add(scalar, (ushort)available++);
            }
        }
        return codes;
    }
}
