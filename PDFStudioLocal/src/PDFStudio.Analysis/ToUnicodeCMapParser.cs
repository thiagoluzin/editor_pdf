using System.Globalization;
using System.Text;

namespace PDFStudio.Analysis;

/// <summary>
/// Extrai o mapa reverso <c>Unicode -&gt; CID</c> de um stream CMap <c>/ToUnicode</c>
/// (ISO 32000-1 §9.10.3).
/// </summary>
/// <remarks>
/// <para>
/// Em fontes subsetadas <c>Type0</c> com <c>/Identity-H</c>, os codigos de
/// caractere gravados nos operadores <c>Tj</c>/<c>TJ</c> sao CIDs sequenciais do
/// subset (<c>0x0001</c>, <c>0x0002</c>...) e <b>nao</b> codepoints Unicode. Sem
/// inverter o <c>/ToUnicode</c>, gravar UTF-16BE direto nos bytes do operador
/// produz glifos trocados ou <c>.notdef</c>.
/// </para>
/// <para>
/// Ligaturas multi-caractere (ex.: <c>&lt;000C&gt; &lt;00660069&gt;</c> para "fi")
/// sao ignoradas na inversao de escalares individuais para nunca substituir uma
/// letra isolada por uma ligatura inteira. Pares substitutos UTF-16BE de um
/// unico escalar suplementar (<c>U+10000..</c>) sao decodificados via
/// <see cref="Rune"/>.
/// </para>
/// </remarks>
internal static class ToUnicodeCMapParser
{
    /// <summary>
    /// Interpreta os blocos <c>beginbfchar</c> e <c>beginbfrange</c> do CMap
    /// decodificado e devolve o primeiro CID associado a cada escalar Unicode.
    /// </summary>
    public static IReadOnlyDictionary<int, ushort> ParseReverseMap(ReadOnlySpan<byte> cmapBytes)
    {
        var map = new Dictionary<int, ushort>();
        var tokens = Tokenize(cmapBytes);
        var i = 0;

        while (i < tokens.Count)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.Keyword && token.Text == "beginbfchar")
            {
                i++;
                while (i < tokens.Count && !(tokens[i].Kind == TokenKind.Keyword && tokens[i].Text == "endbfchar"))
                {
                    if (i + 1 < tokens.Count
                        && tokens[i].Kind == TokenKind.Hex
                        && tokens[i + 1].Kind == TokenKind.Hex)
                    {
                        if (TryParseCid(tokens[i].Bytes, out var cid)
                            && TryDecodeSingleRune(tokens[i + 1].Bytes, out var codepoint))
                        {
                            map.TryAdd(codepoint, cid);
                        }

                        i += 2;
                        continue;
                    }

                    i++;
                }

                i++;
                continue;
            }

            if (token.Kind == TokenKind.Keyword && token.Text == "beginbfrange")
            {
                i++;
                while (i < tokens.Count && !(tokens[i].Kind == TokenKind.Keyword && tokens[i].Text == "endbfrange"))
                {
                    if (i + 2 < tokens.Count
                        && tokens[i].Kind == TokenKind.Hex
                        && tokens[i + 1].Kind == TokenKind.Hex)
                    {
                        var hasLo = TryParseCid(tokens[i].Bytes, out var lo);
                        var hasHi = TryParseCid(tokens[i + 1].Bytes, out var hi);
                        var target = tokens[i + 2];

                        if (target.Kind == TokenKind.Hex)
                        {
                            if (hasLo && hasHi && hi >= lo
                                && TryDecodeSingleRune(target.Bytes, out var startCodepoint))
                            {
                                var count = hi - lo;
                                for (var offset = 0; offset <= count; offset++)
                                {
                                    map.TryAdd(startCodepoint + offset, (ushort)(lo + offset));
                                }
                            }

                            i += 3;
                            continue;
                        }

                        if (target.Kind == TokenKind.ArrayStart)
                        {
                            i += 3;
                            var offset = 0;
                            while (i < tokens.Count && tokens[i].Kind != TokenKind.ArrayEnd)
                            {
                                if (tokens[i].Kind == TokenKind.Hex
                                    && hasLo && hasHi && lo + offset <= hi
                                    && TryDecodeSingleRune(tokens[i].Bytes, out var itemCodepoint))
                                {
                                    map.TryAdd(itemCodepoint, (ushort)(lo + offset));
                                }

                                if (tokens[i].Kind == TokenKind.Hex)
                                {
                                    offset++;
                                }

                                i++;
                            }

                            if (i < tokens.Count && tokens[i].Kind == TokenKind.ArrayEnd)
                            {
                                i++;
                            }

                            continue;
                        }
                    }

                    i++;
                }

                i++;
                continue;
            }

            i++;
        }

        return map;
    }

    private enum TokenKind
    {
        Keyword,
        Hex,
        ArrayStart,
        ArrayEnd,
    }

    private readonly record struct CMapToken(TokenKind Kind, string? Text, byte[] Bytes);

    private static List<CMapToken> Tokenize(ReadOnlySpan<byte> data)
    {
        var list = new List<CMapToken>();
        var i = 0;

        while (i < data.Length)
        {
            var b = data[i];

            if (IsWhitespace(b))
            {
                i++;
                continue;
            }

            if (b == (byte)'%')
            {
                while (i < data.Length && data[i] != (byte)'\n' && data[i] != (byte)'\r')
                {
                    i++;
                }

                continue;
            }

            if (b == (byte)'[')
            {
                list.Add(new CMapToken(TokenKind.ArrayStart, null, []));
                i++;
                continue;
            }

            if (b == (byte)']')
            {
                list.Add(new CMapToken(TokenKind.ArrayEnd, null, []));
                i++;
                continue;
            }

            if (b == (byte)'<')
            {
                if (i + 1 < data.Length && data[i + 1] == (byte)'<')
                {
                    i += 2;
                    continue;
                }

                i++;
                var hexChars = new List<byte>(8);
                while (i < data.Length && data[i] != (byte)'>')
                {
                    if (!IsWhitespace(data[i]))
                    {
                        hexChars.Add(data[i]);
                    }

                    i++;
                }

                if (i < data.Length && data[i] == (byte)'>')
                {
                    i++;
                }

                if (TryDecodeHexBytes(hexChars, out var decoded))
                {
                    list.Add(new CMapToken(TokenKind.Hex, null, decoded));
                }

                continue;
            }

            if (b == (byte)'>' && i + 1 < data.Length && data[i + 1] == (byte)'>')
            {
                i += 2;
                continue;
            }

            if (b == (byte)'(')
            {
                var depth = 1;
                i++;
                while (i < data.Length && depth > 0)
                {
                    if (data[i] == (byte)'\\')
                    {
                        i += 2;
                        continue;
                    }

                    if (data[i] == (byte)'(') depth++;
                    else if (data[i] == (byte)')') depth--;
                    i++;
                }

                continue;
            }

            var start = i;
            while (i < data.Length
                   && !IsWhitespace(data[i])
                   && data[i] is not ((byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'%' or (byte)'(' or (byte)')'))
            {
                i++;
            }

            if (i > start)
            {
                var word = Encoding.ASCII.GetString(data.Slice(start, i - start));
                list.Add(new CMapToken(TokenKind.Keyword, word, []));
            }
            else
            {
                i++;
            }
        }

        return list;
    }

    private static bool IsWhitespace(byte b) =>
        b is 0x00 or 0x09 or 0x0A or 0x0C or 0x0D or 0x20;

    private static bool TryDecodeHexBytes(List<byte> hexDigits, out byte[] result)
    {
        if (hexDigits.Count == 0)
        {
            result = [];
            return false;
        }

        // ISO 32000-1 §7.3.4.3: numero impar de digitos hex completa com 0 a direita.
        if ((hexDigits.Count & 1) == 1)
        {
            hexDigits.Add((byte)'0');
        }

        result = new byte[hexDigits.Count / 2];
        for (var i = 0; i < result.Length; i++)
        {
            var hi = HexValue(hexDigits[i * 2]);
            var lo = HexValue(hexDigits[(i * 2) + 1]);
            if (hi < 0 || lo < 0)
            {
                result = [];
                return false;
            }

            result[i] = (byte)((hi << 4) | lo);
        }

        return true;
    }

    private static int HexValue(byte c) => c switch
    {
        >= (byte)'0' and <= (byte)'9' => c - '0',
        >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
        >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
        _ => -1,
    };

    private static bool TryParseCid(byte[] bytes, out ushort cid)
    {
        switch (bytes.Length)
        {
            case 1:
                cid = bytes[0];
                return true;
            case 2:
                cid = (ushort)((bytes[0] << 8) | bytes[1]);
                return true;
            default:
                cid = 0;
                return false;
        }
    }

    private static bool TryDecodeSingleRune(byte[] utf16Be, out int codepoint)
    {
        codepoint = 0;
        if (utf16Be.Length == 0 || (utf16Be.Length & 1) == 1)
        {
            return false;
        }

        var text = Encoding.BigEndianUnicode.GetString(utf16Be);
        if (text.Length == 0)
        {
            return false;
        }

        if (!Rune.TryGetRuneAt(text, 0, out var rune)
            || rune.Utf16SequenceLength != text.Length
            || rune.Value == 0xFFFD)
        {
            return false;
        }

        codepoint = rune.Value;
        return true;
    }
}
