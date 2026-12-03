using System.Buffers.Binary;
using System.Text;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Leitor minimo de um arquivo sfnt com contornos TrueType (<c>glyf</c>) —
/// apenas as tabelas que a embutida de fonte da S14 precisa.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que ler a fonte em vez de confiar no Skia.</b> O Skia mede bem, mas
/// nao entrega o que o PDF exige: <c>/Widths</c> por codigo de caractere,
/// <c>/FontBBox</c>, <c>/Flags</c> e o proprio arquivo a embutir. O
/// <c>/Widths</c> errado e o defeito mais caro desta sessao — o texto fica
/// "aceitavel" no editor e quebrado em qualquer outro leitor, porque cada
/// glifo passa a avancar o valor errado.
/// </para>
/// <para>
/// <b>O que fica de fora, de proposito.</b> Colecoes (<c>ttcf</c>) e fontes com
/// contornos CFF (<c>OTTO</c>) devolvem <c>null</c>: embutir CFF como
/// <c>/FontFile2</c> produz um PDF invalido, e converter contorno esta fora do
/// escopo. Ver a armadilha nº 6 da S14.
/// </para>
/// <para>
/// <b>Tudo em unidades da fonte.</b> A conversao para o corpo 1000 do PDF
/// (<c>× 1000 / unitsPerEm</c>) acontece no consumidor, e nao aqui — assim o
/// leitor continua sendo um leitor.
/// </para>
/// </remarks>
public sealed partial class TrueTypeFontProgram
{
    private const uint SfntTrueType = 0x00010000;
    private const uint SfntTrue = 0x74727565;   // 'true' (Apple)
    private const uint SfntOtto = 0x4F54544F;   // 'OTTO' (CFF)
    private const uint SfntCollection = 0x74746366; // 'ttcf'

    private readonly byte[] _bytes;
    private readonly Dictionary<string, (int Offset, int Length)> _tables;

    private readonly int _cmapOffset;
    private readonly int _cmapFormat;

    private readonly int _numberOfHMetrics;
    private readonly int _numGlyphs;

    private TrueTypeFontProgram(byte[] bytes, Dictionary<string, (int Offset, int Length)> tables, int cmapOffset, int cmapFormat)
    {
        _bytes = bytes;
        _tables = tables;
        _cmapOffset = cmapOffset;
        _cmapFormat = cmapFormat;

        var hhea = Table("hhea");
        _numberOfHMetrics = hhea is null ? 0 : ReadUInt16(hhea.Value.Offset + 34);

        var maxp = Table("maxp");
        _numGlyphs = maxp is null ? 0 : ReadUInt16(maxp.Value.Offset + 4);
    }

    /// <summary>Unidades por em declaradas em <c>head</c> (tipicamente 1000 ou 2048).</summary>
    public int UnitsPerEm { get; private init; } = 1000;

    /// <summary>Ascendente de <c>hhea</c>, em unidades da fonte.</summary>
    public int Ascender { get; private init; }

    /// <summary>Descendente de <c>hhea</c> (negativo), em unidades da fonte.</summary>
    public int Descender { get; private init; }

    /// <summary>Altura de maiuscula, em unidades da fonte. Zero quando nao declarada.</summary>
    public int CapHeight { get; private init; }

    /// <summary>Altura-x, em unidades da fonte. Zero quando nao declarada.</summary>
    public int XHeight { get; private init; }

    /// <summary>Caixa da fonte (<c>head</c>), em unidades da fonte.</summary>
    public int XMin { get; private init; }

    /// <inheritdoc cref="XMin"/>
    public int YMin { get; private init; }

    /// <inheritdoc cref="XMin"/>
    public int XMax { get; private init; }

    /// <inheritdoc cref="YMin"/>
    public int YMax { get; private init; }

    /// <summary>Peso de <c>OS/2 usWeightClass</c> (400 quando ausente).</summary>
    public int WeightClass { get; private init; } = 400;

    /// <summary>Italico declarado em <c>post italicAngle</c> ou <c>head macStyle</c>.</summary>
    public bool IsItalic { get; private init; }

    public double ItalicAngle { get; private init; }
    public string? PostScriptName { get; private init; }

    /// <summary>Negrito declarado em <c>head macStyle</c> ou pelo peso.</summary>
    public bool IsBold { get; private init; }

    /// <summary>Numero de glifos declarado em <c>maxp</c>.</summary>
    public int GlyphCount => _numGlyphs;

    /// <summary>
    /// Carrega um sfnt com contornos TrueType.
    /// </summary>
    /// <returns><c>null</c> para <c>OTTO</c> (CFF), <c>ttcf</c> (colecao) ou arquivo ilegivel.</returns>
    public static TrueTypeFontProgram? Load(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 12)
        {
            return null;
        }

        var version = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0, 4));
        if (version is SfntOtto or SfntCollection || (version != SfntTrueType && version != SfntTrue))
        {
            return null;
        }

        var numTables = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4, 2));
        var tables = new Dictionary<string, (int Offset, int Length)>(numTables, StringComparer.Ordinal);

        for (var i = 0; i < numTables; i++)
        {
            var record = 12 + (i * 16);
            if (record + 16 > bytes.Length)
            {
                return null;
            }

            var tag = Encoding.ASCII.GetString(bytes, record, 4);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(record + 8, 4));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(record + 12, 4));

            if (offset < 0 || length < 0 || offset > bytes.Length - length)
            {
                continue;
            }

            tables[tag] = (offset, length);
        }

        var cmap = SelectCmap(bytes, tables);
        if (cmap is null)
        {
            return null;
        }

        if (!tables.TryGetValue("head", out var head) || head.Length < 54)
        {
            return null;
        }

        var unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(head.Offset + 18, 2));
        if (unitsPerEm == 0)
        {
            return null;
        }

        var macStyle = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(head.Offset + 44, 2));

        var ascender = 0;
        var descender = 0;
        if (tables.TryGetValue("hhea", out var hhea) && hhea.Length >= 36)
        {
            ascender = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(hhea.Offset + 4, 2));
            descender = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(hhea.Offset + 6, 2));
        }

        var weight = 400;
        var capHeight = 0;
        var xHeight = 0;
        if (tables.TryGetValue("OS/2", out var os2) && os2.Length >= 78)
        {
            weight = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(os2.Offset + 4, 2));
            var os2Version = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(os2.Offset, 2));

            var typoAscender = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(os2.Offset + 68, 2));
            var typoDescender = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(os2.Offset + 70, 2));
            if (ascender == 0)
            {
                ascender = typoAscender;
            }

            if (descender == 0)
            {
                descender = typoDescender;
            }

            // sxHeight e sCapHeight so existem a partir da versao 2 da tabela.
            if (os2Version >= 2 && os2.Length >= 90)
            {
                xHeight = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(os2.Offset + 86, 2));
                capHeight = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(os2.Offset + 88, 2));
            }
        }

        var italicAngle = 0.0;
        if (tables.TryGetValue("post", out var post) && post.Length >= 8)
        {
            italicAngle = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(post.Offset + 4, 4)) / 65536.0;
        }

        return new TrueTypeFontProgram(bytes, tables, cmap.Value.Offset, cmap.Value.Format)
        {
            UnitsPerEm = unitsPerEm,
            Ascender = ascender,
            Descender = descender,
            CapHeight = capHeight > 0 ? capHeight : (int)Math.Round(ascender * 0.72),
            XHeight = xHeight,
            XMin = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(head.Offset + 36, 2)),
            YMin = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(head.Offset + 38, 2)),
            XMax = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(head.Offset + 40, 2)),
            YMax = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(head.Offset + 42, 2)),
            WeightClass = weight == 0 ? 400 : weight,
            ItalicAngle = italicAngle,
            PostScriptName = tables.TryGetValue("name", out var names)
                ? ReadPostScriptName(bytes.AsSpan(names.Offset, names.Length)) : null,
            IsItalic = (macStyle & 0x02) != 0 || italicAngle != 0,
            IsBold = (macStyle & 0x01) != 0 || weight >= 600,
        };
    }

    private static string? ReadPostScriptName(ReadOnlySpan<byte> names)
    {
        if (names.Length < 6) return null;
        int count = BinaryPrimitives.ReadUInt16BigEndian(names[2..]);
        int strings = BinaryPrimitives.ReadUInt16BigEndian(names[4..]);
        if (6 + count * 12 > names.Length || strings > names.Length) return null;
        for (int i = 0; i < count; i++)
        {
            var record = names.Slice(6 + i * 12, 12);
            if (BinaryPrimitives.ReadUInt16BigEndian(record[6..]) != 6) continue;
            int platform = BinaryPrimitives.ReadUInt16BigEndian(record);
            int length = BinaryPrimitives.ReadUInt16BigEndian(record[8..]);
            int start = strings + BinaryPrimitives.ReadUInt16BigEndian(record[10..]);
            if (length == 0 || length > 126 || start > names.Length - length) continue;
            var data = names.Slice(start, length);
            string? name = platform switch
            {
                0 or 3 when length % 2 == 0 => Encoding.BigEndianUnicode.GetString(data),
                1 => Encoding.Latin1.GetString(data),
                _ => null,
            };
            if (name is { Length: <= 63 } && name.All(c => c is >= '!' and <= '~' && !"[](){}<>/%#".Contains(c))) return name;
        }
        return null;
    }

    /// <summary>
    /// Glyph id do caractere, ou <c>0</c> quando a fonte nao o cobre.
    /// </summary>
    /// <remarks>
    /// GID 0 e <c>.notdef</c> — o quadrado vazio. Devolver 0 e o sinal de
    /// "esta fonte nao serve para este caractere" (armadilha nº 10).
    /// </remarks>
    public int GetGlyphId(int ch)
    {
        if (_cmapFormat == 12)
        {
            return LookupFormat12(ch);
        }

        return ch is >= 0 and <= char.MaxValue ? LookupFormat4((char)ch) : 0;
    }

    /// <summary>
    /// Avanco horizontal do glifo, em unidades da fonte.
    /// </summary>
    public int GetAdvanceWidth(int glyphId)
    {
        var hmtx = Table("hmtx");
        if (hmtx is null || _numberOfHMetrics <= 0 || glyphId < 0)
        {
            return 0;
        }

        // Acima de numberOfHMetrics todos os glifos repetem o ultimo avanco
        // declarado — e assim que a tabela e definida, nao um caso de erro.
        var index = glyphId < _numberOfHMetrics ? glyphId : _numberOfHMetrics - 1;
        var at = hmtx.Value.Offset + (index * 4);
        if (at + 2 > hmtx.Value.Offset + hmtx.Value.Length || at + 2 > _bytes.Length)
        {
            return 0;
        }

        return BinaryPrimitives.ReadUInt16BigEndian(_bytes.AsSpan(at, 2));
    }

    /// <summary>Verdadeiro quando todos os caracteres tem glifo (GID != 0).</summary>
    public bool CoversAll(string text)
    {
        foreach (var ch in text.Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(ch))
            {
                continue;
            }

            if (GetGlyphId(ch.Value) == 0)
            {
                return false;
            }
        }

        return true;
    }

    // --------------------------------------------------------------- cmap --

    private static (int Offset, int Format)? SelectCmap(
        byte[] bytes, Dictionary<string, (int Offset, int Length)> tables, bool unicodeOnly = false)
    {
        if (!tables.TryGetValue("cmap", out var cmap) || cmap.Length < 4)
        {
            return null;
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cmap.Offset + 2, 2));
        (int Offset, int Format)? best = null;
        var bestRank = -1;

        for (var i = 0; i < count; i++)
        {
            var record = cmap.Offset + 4 + (i * 8);
            if (record + 8 > cmap.Offset + cmap.Length || record + 8 > bytes.Length)
            {
                break;
            }

            var platform = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(record, 2));
            var encoding = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(record + 2, 2));
            if (unicodeOnly && !(platform == 0 || (platform == 3 && encoding is 1 or 10))) continue;
            var relative = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(record + 4, 4));
            if (relative > cmap.Length - 4) continue;
            var offset = cmap.Offset + (int)relative;

            if (offset + 4 > bytes.Length)
            {
                continue;
            }

            var format = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2));

            // Formato 12 (Unicode completo) vale mais que o 4 (BMP); a
            // plataforma 3 (Windows) vale mais que a 0, que tambem e Unicode.
            var rank = format switch
            {
                12 when platform == 3 && encoding == 10 => 5,
                12 => 4,
                4 when platform == 3 && encoding == 1 => 3,
                4 => 2,
                _ => -1,
            };

            if (rank > bestRank)
            {
                bestRank = rank;
                best = (offset, format);
            }
        }

        return best;
    }

    // A glyph shared by several Unicode scalars cannot identify the original text.
    internal IReadOnlyDictionary<int, int> UniqueUnicodeByGlyph()
    {
        var result = new Dictionary<int, int>();
        if (SelectCmap(_bytes, _tables, unicodeOnly: true) is not { } selected) return result;
        var cmap = _tables["cmap"];
        var table = _bytes.AsSpan(selected.Offset, cmap.Offset + cmap.Length - selected.Offset);
        if (selected.Format == 12)
        {
            if (table.Length < 16) return result;
            var length = BinaryPrimitives.ReadUInt32BigEndian(table[4..]);
            var groups = BinaryPrimitives.ReadUInt32BigEndian(table[12..]);
            if (length > table.Length || length < 16 || groups > (length - 16) / 12) return result;
            long previous = -1;
            for (int i = 0; i < groups; i++)
            {
                var group = table[(16 + i * 12)..];
                var start = BinaryPrimitives.ReadUInt32BigEndian(group);
                var end = BinaryPrimitives.ReadUInt32BigEndian(group[4..]);
                var firstGlyph = BinaryPrimitives.ReadUInt32BigEndian(group[8..]);
                if (start <= previous || end < start || end > 0x10ffff || (long)firstGlyph + end - start >= GlyphCount)
                    return new Dictionary<int, int>();
                previous = end;
                for (var c = start; c <= end; c++) Add((int)c, (int)(firstGlyph + c - start));
            }
        }
        else
        {
            if (table.Length < 16) return result;
            var length = BinaryPrimitives.ReadUInt16BigEndian(table[2..]);
            var twice = BinaryPrimitives.ReadUInt16BigEndian(table[6..]);
            if (length > table.Length || twice % 2 != 0 || 16 + 4 * twice > length) return result;
            table = table[..length];
            int previous = -1;
            for (int i = 0; i < twice; i += 2)
            {
                int end = BinaryPrimitives.ReadUInt16BigEndian(table[(14 + i)..]);
                int start = BinaryPrimitives.ReadUInt16BigEndian(table[(16 + twice + i)..]);
                if (start <= previous || end < start) return new Dictionary<int, int>();
                previous = end;
                var delta = BinaryPrimitives.ReadInt16BigEndian(table[(16 + 2 * twice + i)..]);
                int at = 16 + 3 * twice + i;
                var offset = BinaryPrimitives.ReadUInt16BigEndian(table[at..]);
                for (int c = start; c <= end; c++)
                {
                    var glyph = c;
                    if (offset != 0)
                    {
                        int address = at + offset + (c - start) * 2;
                        if (address + 2 > table.Length) return new Dictionary<int, int>();
                        glyph = BinaryPrimitives.ReadUInt16BigEndian(table[address..]);
                        if (glyph == 0) continue;
                    }
                    Add(c, (glyph + delta) & 0xffff);
                }
            }
        }
        return result.Where(pair => Rune.IsValid(pair.Value) && Rune.GetUnicodeCategory(new Rune(pair.Value))
                is not (System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.OtherNotAssigned))
            .ToDictionary();

        void Add(int scalar, int glyph)
        {
            if (glyph <= 0 || glyph >= GlyphCount) return;
            if (!result.TryAdd(glyph, scalar)) result[glyph] = -1;
        }
    }

    private int LookupFormat4(char ch)
    {
        var code = ch;
        var baseOffset = _cmapOffset;

        var segCountX2 = BinaryPrimitives.ReadUInt16BigEndian(_bytes.AsSpan(baseOffset + 6, 2));
        if (segCountX2 == 0 || segCountX2 % 2 != 0)
        {
            return 0;
        }

        var segCount = segCountX2 / 2;
        var endCodeBase = baseOffset + 14;
        var startCodeBase = endCodeBase + segCountX2 + 2;      // + reservedPad
        var idDeltaBase = startCodeBase + segCountX2;
        var idRangeOffsetBase = idDeltaBase + segCountX2;

        for (var i = 0; i < segCount; i++)
        {
            var at = endCodeBase + (i * 2);
            if (at + 2 > _bytes.Length)
            {
                return 0;
            }

            if (BinaryPrimitives.ReadUInt16BigEndian(_bytes.AsSpan(at, 2)) < code)
            {
                continue;
            }

            var start = BinaryPrimitives.ReadUInt16BigEndian(_bytes.AsSpan(startCodeBase + (i * 2), 2));
            if (start > code)
            {
                return 0;
            }

            var delta = BinaryPrimitives.ReadInt16BigEndian(_bytes.AsSpan(idDeltaBase + (i * 2), 2));
            var rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(_bytes.AsSpan(idRangeOffsetBase + (i * 2), 2));

            if (rangeOffset == 0)
            {
                return (code + delta) & 0xFFFF;
            }

            // A posicao do glifo e relativa ao proprio campo idRangeOffset —
            // e a formula do Anexo C da ISO 32000-1 (o campo guarda um offset
            // em bytes a partir de si mesmo, nao do inicio da tabela).
            var glyphAt = idRangeOffsetBase + (i * 2) + rangeOffset + ((code - start) * 2);
            if (glyphAt + 2 > _bytes.Length)
            {
                return 0;
            }

            var glyph = BinaryPrimitives.ReadUInt16BigEndian(_bytes.AsSpan(glyphAt, 2));
            return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
        }

        return 0;
    }

    private int LookupFormat12(int ch)
    {
        var baseOffset = _cmapOffset;
        var groups = (int)BinaryPrimitives.ReadUInt32BigEndian(_bytes.AsSpan(baseOffset + 12, 4));
        var groupBase = baseOffset + 16;

        var low = 0;
        var high = groups - 1;

        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            var at = groupBase + (mid * 12);
            if (at + 12 > _bytes.Length)
            {
                return 0;
            }

            var start = (int)BinaryPrimitives.ReadUInt32BigEndian(_bytes.AsSpan(at, 4));
            var end = (int)BinaryPrimitives.ReadUInt32BigEndian(_bytes.AsSpan(at + 4, 4));

            if (ch < start)
            {
                high = mid - 1;
            }
            else if (ch > end)
            {
                low = mid + 1;
            }
            else
            {
                var startGlyph = (int)BinaryPrimitives.ReadUInt32BigEndian(_bytes.AsSpan(at + 8, 4));
                return startGlyph + (ch - start);
            }
        }

        return 0;
    }

    // ------------------------------------------------------------- helpers --

    private (int Offset, int Length)? Table(string tag) =>
        _tables.TryGetValue(tag, out var value) ? value : null;

    private ushort ReadUInt16(int offset) =>
        offset + 2 <= _bytes.Length
            ? BinaryPrimitives.ReadUInt16BigEndian(_bytes.AsSpan(offset, 2))
            : (ushort)0;
}
