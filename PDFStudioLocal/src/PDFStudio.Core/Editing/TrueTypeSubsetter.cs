using System.Buffers.Binary;
using System.Text;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Constrói um subset compacto de uma fonte TrueType (<c>glyf</c>/<c>loca</c>)
/// preservando apenas os contornos dos glifos utilizados e respectivos componentes
/// de glifos compostos, respeitando <c>fsType</c> (<see cref="FontEmbeddingPolicy.NoSubsetting"/>).
/// </summary>
public static partial class TrueTypeSubsetter
{
    private const ushort FlagArg1And2AreWords = 0x0001;
    private const ushort FlagWeHaveAScale = 0x0008;
    private const ushort FlagMoreComponents = 0x0020;
    private const ushort FlagWeHaveXAndYScale = 0x0040;
    private const ushort FlagWeHaveTwoByTwo = 0x0080;

    public static byte[] Subset(byte[] fontBytes, IEnumerable<char> usedCharacters)
    {
        ArgumentNullException.ThrowIfNull(fontBytes);
        ArgumentNullException.ThrowIfNull(usedCharacters);

        var fsType = FontEmbeddingPolicy.ReadFsType(fontBytes);
        if (fsType.HasValue && (fsType.Value & FontEmbeddingPolicy.NoSubsetting) != 0)
        {
            return fontBytes;
        }

        var program = TrueTypeFontProgram.Load(fontBytes);
        if (program is null || program.GlyphCount <= 0)
        {
            return fontBytes;
        }

        if (!TryParseDirectory(fontBytes, out var sfntVersion, out var tables))
        {
            return fontBytes;
        }

        if (!tables.TryGetValue("head", out var headInfo) || headInfo.Length < 54
            || !tables.TryGetValue("maxp", out var maxpInfo) || maxpInfo.Length < 6
            || !tables.TryGetValue("loca", out var locaInfo)
            || !tables.TryGetValue("glyf", out var glyfInfo))
        {
            return fontBytes;
        }

        var numGlyphs = program.GlyphCount;
        var origLocaFormat = BinaryPrimitives.ReadInt16BigEndian(fontBytes.AsSpan(headInfo.Offset + 50, 2));
        if (origLocaFormat is not (0 or 1))
        {
            return fontBytes;
        }

        var requiredLocaLen = origLocaFormat == 0 ? (numGlyphs + 1) * 2 : (numGlyphs + 1) * 4;
        if (locaInfo.Length < requiredLocaLen)
        {
            return fontBytes;
        }

        var origOffsets = ReadLocaOffsets(fontBytes, locaInfo.Offset, numGlyphs, origLocaFormat);
        var usedGids = CollectUsedGlyphIds(program, usedCharacters, fontBytes, glyfInfo, origOffsets, numGlyphs);

        // Reconstrói glyf copiando apenas os glifos usados (mantendo alinhamento em 4 bytes).
        var newGlyf = new List<byte>(Math.Max(256, glyfInfo.Length / 8));
        var newOffsets = new uint[numGlyphs + 1];

        for (var g = 0; g < numGlyphs; g++)
        {
            newOffsets[g] = (uint)newGlyf.Count;
            if (!usedGids.Contains(g))
            {
                continue;
            }

            var start = origOffsets[g];
            var end = origOffsets[g + 1];
            if (end <= start || start + glyfInfo.Offset < 0 || end + glyfInfo.Offset > fontBytes.Length)
            {
                continue;
            }

            var len = end - start;
            newGlyf.AddRange(fontBytes.AsSpan(glyfInfo.Offset + start, len));
            while ((newGlyf.Count & 3) != 0)
            {
                newGlyf.Add(0);
            }
        }

        newOffsets[numGlyphs] = (uint)newGlyf.Count;

        var useShortLoca = (newOffsets[numGlyphs] / 2) <= ushort.MaxValue;
        var newLocaFormat = (short)(useShortLoca ? 0 : 1);
        var newLoca = BuildLocaBytes(newOffsets, useShortLoca);

        var newHead = fontBytes.AsSpan(headInfo.Offset, headInfo.Length).ToArray();
        BinaryPrimitives.WriteInt16BigEndian(newHead.AsSpan(50, 2), newLocaFormat);
        // Zera checksumAdjustment antes do recálculo final do arquivo.
        newHead.AsSpan(8, 4).Clear();

        var outputTables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var kv in tables)
        {
            // DSIG invalida quando outras tabelas mudam; omiti-la evita assinatura quebrada.
            if (kv.Key is "DSIG" or "EBDT" or "EBLC" or "EBSC")
            {
                continue;
            }

            outputTables[kv.Key] = kv.Key switch
            {
                "head" => newHead,
                "loca" => newLoca,
                "glyf" => [.. newGlyf],
                _ => fontBytes.AsSpan(kv.Value.Offset, kv.Value.Length).ToArray()
            };
        }

        return AssembleSfnt(sfntVersion, outputTables);
    }

    private static bool TryParseDirectory(
        byte[] bytes,
        out uint sfntVersion,
        out Dictionary<string, (int Offset, int Length)> tables)
    {
        sfntVersion = 0;
        tables = new Dictionary<string, (int Offset, int Length)>(StringComparer.Ordinal);
        if (bytes.Length < 12)
        {
            return false;
        }

        sfntVersion = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0, 4));
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4, 2));
        if (numTables == 0 || 12 + (numTables * 16) > bytes.Length)
        {
            return false;
        }

        for (var i = 0; i < numTables; i++)
        {
            var rec = 12 + (i * 16);
            var tag = Encoding.ASCII.GetString(bytes, rec, 4);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(rec + 8, 4));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(rec + 12, 4));
            if (offset >= 0 && length >= 0 && offset <= bytes.Length - length)
            {
                tables[tag] = (offset, length);
            }
        }

        return true;
    }

    private static int[] ReadLocaOffsets(byte[] bytes, int locaOffset, int numGlyphs, short locaFormat)
    {
        var offsets = new int[numGlyphs + 1];
        for (var i = 0; i <= numGlyphs; i++)
        {
            offsets[i] = locaFormat == 0
                ? BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(locaOffset + (i * 2), 2)) * 2
                : (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(locaOffset + (i * 4), 4));
        }

        return offsets;
    }

    private static HashSet<int> CollectUsedGlyphIds(
        TrueTypeFontProgram program,
        IEnumerable<char> usedCharacters,
        byte[] bytes,
        (int Offset, int Length) glyfInfo,
        int[] offsets,
        int numGlyphs)
    {
        var visited = new HashSet<int>();
        var queue = new Queue<int>();

        void EnqueueGid(int gid)
        {
            if (gid >= 0 && gid < numGlyphs && visited.Add(gid))
            {
                queue.Enqueue(gid);
            }
        }

        EnqueueGid(0); // .notdef sempre preservado.
        EnqueueGid(program.GetGlyphId(' '));

        foreach (var ch in usedCharacters)
        {
            EnqueueGid(program.GetGlyphId(ch));
        }

        // Glifos compostos referenciam outros GIDs dentro da tabela glyf.
        while (queue.Count > 0)
        {
            var gid = queue.Dequeue();
            var start = offsets[gid];
            var end = offsets[gid + 1];
            if (end - start < 10)
            {
                continue;
            }

            var absStart = glyfInfo.Offset + start;
            var absEnd = glyfInfo.Offset + end;
            if (absStart < 0 || absEnd > bytes.Length)
            {
                continue;
            }

            var numberOfContours = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(absStart, 2));
            if (numberOfContours >= 0)
            {
                continue;
            }

            var cursor = absStart + 10;
            while (cursor + 4 <= absEnd)
            {
                var flags = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cursor, 2));
                var componentGid = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cursor + 2, 2));
                EnqueueGid(componentGid);

                cursor += 4;
                cursor += (flags & FlagArg1And2AreWords) != 0 ? 4 : 2;
                if ((flags & FlagWeHaveAScale) != 0)
                {
                    cursor += 2;
                }
                else if ((flags & FlagWeHaveXAndYScale) != 0)
                {
                    cursor += 4;
                }
                else if ((flags & FlagWeHaveTwoByTwo) != 0)
                {
                    cursor += 8;
                }

                if ((flags & FlagMoreComponents) == 0)
                {
                    break;
                }
            }
        }

        return visited;
    }

    private static byte[] BuildLocaBytes(uint[] offsets, bool shortFormat)
    {
        var bytes = new byte[offsets.Length * (shortFormat ? 2 : 4)];
        for (var i = 0; i < offsets.Length; i++)
        {
            if (shortFormat)
            {
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2, 2), (ushort)(offsets[i] / 2));
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4, 4), offsets[i]);
            }
        }

        return bytes;
    }

    private static byte[] AssembleSfnt(uint sfntVersion, SortedDictionary<string, byte[]> tables)
    {
        var numTables = (ushort)tables.Count;
        var entrySelector = (ushort)Math.Floor(Math.Log2(Math.Max(1, (int)numTables)));
        var maxPow2 = 1 << entrySelector;
        var searchRange = (ushort)(maxPow2 * 16);
        var rangeShift = (ushort)((numTables * 16) - searchRange);

        var dirEnd = 12 + (numTables * 16);
        var totalLength = dirEnd;
        foreach (var data in tables.Values)
        {
            totalLength += (data.Length + 3) & ~3;
        }

        var output = new byte[totalLength];
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(0, 4), sfntVersion);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(4, 2), numTables);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(6, 2), searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(8, 2), entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(10, 2), rangeShift);

        var recPos = 12;
        var dataPos = dirEnd;
        var headFileOffset = -1;

        foreach (var kv in tables)
        {
            var tagBytes = Encoding.ASCII.GetBytes(kv.Key.PadRight(4)[..4]);
            tagBytes.CopyTo(output, recPos);

            var data = kv.Value;
            var checkSum = ComputeTableChecksum(data);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(recPos + 4, 4), checkSum);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(recPos + 8, 4), (uint)dataPos);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(recPos + 12, 4), (uint)data.Length);

            if (kv.Key == "head")
            {
                headFileOffset = dataPos;
            }

            data.CopyTo(output, dataPos);
            dataPos += (data.Length + 3) & ~3;
            recPos += 16;
        }

        if (headFileOffset >= 0 && headFileOffset + 12 <= output.Length)
        {
            var wholeSum = ComputeTableChecksum(output);
            var adjustment = unchecked(0xB1B0AFBAu - wholeSum);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(headFileOffset + 8, 4), adjustment);
        }

        return output;
    }

    private static uint ComputeTableChecksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        var wholeWords = (data.Length / 4) * 4;
        for (var i = 0; i < wholeWords; i += 4)
        {
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data.Slice(i, 4)));
        }

        var rem = data.Length - wholeWords;
        if (rem > 0)
        {
            Span<byte> tail = stackalloc byte[4];
            tail.Clear();
            data.Slice(wholeWords, rem).CopyTo(tail);
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(tail));
        }

        return sum;
    }
}
