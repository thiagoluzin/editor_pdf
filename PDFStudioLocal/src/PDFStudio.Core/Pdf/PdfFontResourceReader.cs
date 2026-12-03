using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Buffers.Binary;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Pdf;

internal static class PdfFontResourceReader
{
    private static readonly ConditionalWeakTable<PdfDocument, ConcurrentDictionary<(string, long, int), FontInfo>> Fonts = new();
    /// <summary>Prefixo de subset: seis maiusculas seguidas de <c>+</c> (ex.: <c>ABCDEE+</c>).</summary>
    private static readonly Regex SubsetPrefixPattern = new(
        "^[A-Z]{6}\\+",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Fontes "Standard 14": nao vem embutidas em PDF nenhum e o leitor tem que
    /// conhecer as metricas. Serve para distinguir "nao embutida porque e
    /// Standard-14" (normal) de "nao embutida e deveria estar" (sintoma de PDF
    /// gerado errado).
    /// </summary>
    private static readonly HashSet<string> Standard14Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique",
        "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic",
        "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique",
        "Symbol", "ZapfDingbats",
    };

    private static (bool Readable, double Default, Dictionary<ushort, double>? Widths)
        ReadVerticalAdvances(PdfDocument document, DictionaryToken font)
    {
        var descendants = PdfTokenNavigator.GetArray(document, font, "DescendantFonts");
        if (descendants.Count != 1 || PdfTokenNavigator.ResolveDictionary(document, descendants[0]) is not { } cid)
            return default;
        var advance = -1000d;
        if (PdfTokenNavigator.Has(cid, "DW2"))
        {
            var dw = PdfTokenNavigator.GetArray(document, cid, "DW2");
            if (dw.Count != 2 || dw[1] is not NumericToken n || !double.IsFinite(n.Double)) return default;
            advance = n.Double;
        }
        if (!PdfTokenNavigator.Has(cid, "W2")) return (true, advance, null);
        if (PdfTokenNavigator.Resolve(document, PdfTokenNavigator.Get(cid, "W2")) is not ArrayToken metrics)
            return default;

        var widths = new Dictionary<ushort, double>();
        var values = metrics.Data;
        var previous = -1;
        for (var i = 0; i < values.Count;)
        {
            if (values[i++] is not NumericToken first || !IsCid(first.Double) ||
                first.Int <= previous || i >= values.Count) return default;
            var start = first.Int;
            if (PdfTokenNavigator.Resolve(document, values[i++]) is ArrayToken entries)
            {
                if (entries.Data.Count == 0 || entries.Data.Count % 3 != 0 ||
                    entries.Data.Count / 3 > 65536 - start) return default;
                for (var j = 0; j < entries.Data.Count; j += 3)
                {
                    if (!TryTriple(entries.Data, j, out var w)) return default;
                    widths[(ushort)start++] = w;
                }
                previous = start - 1;
            }
            else if (values[i - 1] is NumericToken last && IsCid(last.Double) && last.Int >= start &&
                     TryTriple(values, i, out var w))
            {
                for (var code = start; code <= last.Int; code++) widths[(ushort)code] = w;
                previous = last.Int;
                i += 3;
            }
            else return default;
        }
        return (true, advance, widths);

        static bool IsCid(double value) => value >= 0 && value <= 65535 && value == Math.Truncate(value);
        static bool TryTriple(IReadOnlyList<IToken> data, int index, out double width)
        {
            width = 0;
            if (index + 2 >= data.Count || data[index] is not NumericToken n ||
                data[index + 1] is not NumericToken || data[index + 2] is not NumericToken) return false;
            width = n.Double;
            return double.IsFinite(width);
        }
    }

    internal static FontInfo Read(PdfDocument document, string resourceName, IToken value)
    {
        if (value is not IndirectReferenceToken reference) return ReadDictionary(document, resourceName, value);
        var key = (resourceName, reference.Data.ObjectNumber, reference.Data.Generation);
        return Fonts.GetOrCreateValue(document).GetOrAdd(key, _ => ReadDictionary(document, resourceName, value));
    }

    private static FontInfo ReadDictionary(PdfDocument document, string resourceName, IToken value)
    {
        var reference = PdfTokenNavigator.ReferenceOf(value);
        var dictionary = PdfTokenNavigator.ResolveDictionary(document, value) ?? DictionaryToken.Empty;

        var subtype = PdfTokenNavigator.GetName(dictionary, "Subtype") ?? string.Empty;
        var baseFont = PdfTokenNavigator.GetName(dictionary, "BaseFont") ?? string.Empty;
        var encodingToken = PdfTokenNavigator.Resolve(document, PdfTokenNavigator.Get(dictionary, "Encoding"));

        var (isSubset, subsetPrefix) = SplitSubsetPrefix(baseFont);
        var descriptor = FindFontDescriptor(document, dictionary, subtype);
        var embeddedKey = FindEmbeddedFileKey(descriptor);
        var embeddedId = descriptor is not null && embeddedKey is not null
            ? PdfTokenNavigator.ObjectIdOf(PdfTokenNavigator.Get(descriptor, embeddedKey)) : default;

        var weight = (int)Math.Round(PdfTokenNavigator.GetNumber(descriptor, "FontWeight", 400));
        if (weight <= 0)
        {
            weight = 400;
        }

        if (baseFont.Contains("Bold", StringComparison.OrdinalIgnoreCase))
        {
            weight = Math.Max(weight, 700);
        }

        var italicAngle = PdfTokenNavigator.GetNumber(descriptor, "ItalicAngle", 0);
        var flags = (int)Math.Round(PdfTokenNavigator.GetNumber(descriptor, "Flags", 0));

        // S14: a faixa declarada e o sinal de "glifo ausente" na fonte simples.
        // Lida SEMPRE, mesmo sem /Widths: o corpus (hard-09) declara a faixa e
        // omite o array, e e justamente nele que a deteccao tem de funcionar.
        // Ausente => -1 (desconhecida), e nesse caso ninguem afirma que falta.
        var hasWidths = PdfTokenNavigator.Has(dictionary, "Widths");
        var firstChar = (int)Math.Round(PdfTokenNavigator.GetNumber(dictionary, "FirstChar", -1));
        var lastChar = (int)Math.Round(PdfTokenNavigator.GetNumber(dictionary, "LastChar", -1));
        var hasToUnicode = PdfTokenNavigator.Has(dictionary, "ToUnicode");
        var unicodeToCid = ResolveUnicodeToCid(document, dictionary, subtype, hasToUnicode);
        IReadOnlyDictionary<ushort, int>? recovered = null;
        if (!hasToUnicode && subtype == "Type0" && encodingToken is NameToken { Data: "Identity-H" or "Identity-V" } &&
            embeddedKey == "FontFile2" && descriptor is not null)
        {
            recovered = ReadEmbeddedCidMapping(document, dictionary, descriptor);
            if (recovered is not null) unicodeToCid = recovered.ToDictionary(p => p.Value, p => p.Key);
        }

        var vertical = encodingToken is NameToken { Data: "Identity-V" }
            ? ReadVerticalAdvances(document, dictionary) : default;

        var glyphNames = subtype == "Type0" ? null : SimpleGlyphNames(document, encodingToken, baseFont, embeddedKey is null);
        IReadOnlyDictionary<int, byte>? simpleCodes = null;
        if (subtype != "Type0" && hasToUnicode && PdfTokenNavigator.ResolveStream(document, PdfTokenNavigator.Get(dictionary, "ToUnicode")) is { } cmap &&
            PdfStreamDecoder.TryDecode(document, cmap, out var cmapData, out _))
            simpleCodes = ToUnicodeCMapParser.ParseReverseMap(cmapData).Where(p => p.Value <= 255).ToDictionary(p => p.Key, p => (byte)p.Value);
        else if (glyphNames is not null && DescribeEncoding(encodingToken) != "WinAnsiEncoding")
        {
            var glyphs = baseFont == "ZapfDingbats" ? UglyToad.PdfPig.Fonts.GlyphList.ZapfDingbats : UglyToad.PdfPig.Fonts.GlyphList.AdobeGlyphList;
            var codes = new Dictionary<int, byte>();
            foreach (var (code, name) in glyphNames)
            {
                var glyph = glyphs.NameToUnicode(name);
                if (glyph is { Length: 1 }) codes.TryAdd(glyph[0], checked((byte)code));
            }
            simpleCodes = codes;
        }
        var horizontal = ReadHorizontalWidths(document, dictionary, descriptor, subtype, baseFont, glyphNames);
        return new FontInfo
        {
            ResourceName = resourceName,
            BaseFont = baseFont,
            Subtype = subtype,
            Encoding = DescribeEncoding(encodingToken),
            HasToUnicode = hasToUnicode,
            UnicodeToCid = unicodeToCid,
            RecoveredCidText = recovered,
            SimpleCharacterCodes = simpleCodes,
            HorizontalWidths = horizontal.Widths,
            DefaultHorizontalWidth = horizontal.Default,
            DefaultVerticalAdvance = vertical.Default,
            VerticalAdvances = vertical.Widths,
            VerticalMetricsReadable = vertical.Readable,
            IsSubset = isSubset,
            SubsetPrefix = subsetPrefix,
            IsEmbedded = embeddedKey is not null,
            EmbeddedFileKey = embeddedKey,
            EmbeddedStreamNumber = embeddedId.ObjectNumber,
            EmbeddedStreamGeneration = embeddedId.Generation,
            Weight = weight,
            IsStandard14 = embeddedKey is null && Standard14Names.Contains(StripSubset(baseFont)),
            IsItalic = italicAngle != 0 || (flags & 64) != 0 ||
                baseFont.Contains("Italic", StringComparison.OrdinalIgnoreCase) || baseFont.Contains("Oblique", StringComparison.OrdinalIgnoreCase),
            ItalicAngle = italicAngle,
            Reference = reference,
            FirstChar = firstChar,
            LastChar = lastChar,
            HasWidths = hasWidths,
        };
    }

    private static IReadOnlyDictionary<ushort, int>? ReadEmbeddedCidMapping(PdfDocument document, DictionaryToken font, DictionaryToken descriptor)
    {
        var descendants = PdfTokenNavigator.GetArray(document, font, "DescendantFonts");
        if (descendants.Count != 1 || PdfTokenNavigator.ResolveDictionary(document, descendants[0]) is not { } child ||
            PdfTokenNavigator.GetName(child, "Subtype") != "CIDFontType2" ||
            PdfTokenNavigator.ResolveStream(document, PdfTokenNavigator.Get(descriptor, "FontFile2")) is not { } file ||
            !PdfStreamDecoder.TryDecode(document, file, out var bytes, out _) || TrueTypeFontProgram.Load(bytes) is not { } ttf)
            return null;
        var unicode = ttf.UniqueUnicodeByGlyph();
        if (unicode.Count == 0) return null;
        var mapping = PdfTokenNavigator.Resolve(document, PdfTokenNavigator.Get(child, "CIDToGIDMap"));
        if (mapping is null or NameToken { Data: "Identity" }) return unicode.ToDictionary(p => (ushort)p.Key, p => p.Value);
        if (mapping is not StreamToken stream || !PdfStreamDecoder.TryDecode(document, stream, out var gids, out _) ||
            gids.Length > 131072 || gids.Length % 2 != 0) return null;
        var pairs = new Dictionary<ushort, int>();
        for (int i = 0; i < gids.Length; i += 2)
        {
            var gid = BinaryPrimitives.ReadUInt16BigEndian(gids.AsSpan(i, 2));
            if (unicode.TryGetValue(gid, out var scalar)) pairs[(ushort)(i / 2)] = scalar;
        }
        var unique = pairs.GroupBy(p => p.Value).Where(g => g.Count() == 1).Select(g => g.First()).ToDictionary();
        return unique.Count == 0 ? null : unique;
    }

    private static IReadOnlyDictionary<int, string>? SimpleGlyphNames(PdfDocument document, IToken? token, string baseFont, bool external)
    {
        var dict = token as DictionaryToken;
        string? name = token is NameToken n ? n.Data : PdfTokenNavigator.GetName(dict, "BaseEncoding");
        UglyToad.PdfPig.Fonts.Encodings.Encoding? encoding = name switch
        {
            "WinAnsiEncoding" => UglyToad.PdfPig.Fonts.Encodings.WinAnsiEncoding.Instance,
            "MacRomanEncoding" => UglyToad.PdfPig.Fonts.Encodings.MacRomanEncoding.Instance,
            "StandardEncoding" => UglyToad.PdfPig.Fonts.Encodings.StandardEncoding.Instance,
            null when external && baseFont == "Symbol" => UglyToad.PdfPig.Fonts.Encodings.SymbolEncoding.Instance,
            null when external && baseFont == "ZapfDingbats" => UglyToad.PdfPig.Fonts.Encodings.ZapfDingbatsEncoding.Instance,
            null when external && Standard14Names.Contains(baseFont) => UglyToad.PdfPig.Fonts.Encodings.StandardEncoding.Instance,
            _ => null
        };
        if (dict is null) return encoding?.CodeToNameMap;
        var glyphs = encoding?.CodeToNameMap.ToDictionary(k => k.Key, k => k.Value) ?? [];
        int code = -1;
        foreach (var value in PdfTokenNavigator.GetArray(document, dict, "Differences"))
        {
            if (value is NumericToken number) code = number.Int;
            else if (value is NameToken glyph && code is >= 0 and <= 255) glyphs[code++] = glyph.Data;
            else return null;
        }
        return glyphs;
    }

    private static (IReadOnlyDictionary<int, double>? Widths, double? Default) ReadHorizontalWidths(
        PdfDocument document, DictionaryToken font, DictionaryToken? descriptor, string subtype, string baseFont, IReadOnlyDictionary<int, string>? glyphNames)
    {
        var widths = new Dictionary<int, double>();
        if (subtype == "Type0")
        {
            if (PdfTokenNavigator.GetName(font, "Encoding") != "Identity-H" ||
                PdfTokenNavigator.GetArray(document, font, "DescendantFonts").FirstOrDefault() is not { } child ||
                PdfTokenNavigator.ResolveDictionary(document, child) is not { } cid) return default;
            var values = PdfTokenNavigator.GetArray(document, cid, "W");
            var previous = -1;
            for (var i = 0; i < values.Count;)
            {
                if (values[i++] is not NumericToken start || start.Double != start.Int || start.Int <= previous ||
                    start.Int > 65535 || i >= values.Count) return default;
                var code = start.Int;
                var entry = PdfTokenNavigator.Resolve(document, values[i++]);
                if (entry is ArrayToken list)
                {
                    if (list.Data.Count == 0 || list.Data.Count > 65536 - code) return default;
                    foreach (var item in list.Data)
                    {
                        if (item is not NumericToken n || !double.IsFinite(n.Double)) return default;
                        widths[code++] = n.Double;
                    }
                }
                else if (entry is NumericToken last && last.Double == last.Int && last.Int >= code && last.Int <= 65535 &&
                    i < values.Count && values[i++] is NumericToken width && double.IsFinite(width.Double))
                {
                    while (code <= last.Int) widths[code++] = width.Double;
                }
                else return default;
                previous = code - 1;
            }
            return (widths, PdfTokenNavigator.GetNumber(cid, "DW", 1000));
        }
        if (subtype is not ("Type1" or "TrueType" or "MMType1")) return default;
        if (PdfTokenNavigator.Has(font, "Widths"))
        {
            var start = (int)PdfTokenNavigator.GetNumber(font, "FirstChar", -1);
            var values = PdfTokenNavigator.GetArray(document, font, "Widths");
            if (start < 0 || start > 255 || values.Count == 0 || values.Count > 256 - start) return default;
            foreach (var value in values)
            {
                if (PdfTokenNavigator.Resolve(document, value) is not NumericToken n || !double.IsFinite(n.Double)) return default;
                widths[start++] = n.Double;
            }
            return (widths, PdfTokenNavigator.GetNumber(descriptor, "MissingWidth", 0));
        }
        if (!Standard14Names.Contains(baseFont)) return default;
        var metrics = UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14.GetAdobeFontMetrics(baseFont);
        if (glyphNames is null || metrics is null) return default;
        foreach (var (code, name) in glyphNames)
            if (metrics.CharacterMetrics.TryGetValue(name, out var metric)) widths[code] = metric.Width.X;
        return (widths, null);
    }

    /// <summary>
    /// <c>/FontDescriptor</c> da fonte. Em <c>Type0</c> ele nao fica na fonte:
    /// fica no <c>/DescendantFonts</c> — e la que mora <c>/FontFile2</c>.
    /// </summary>
    private static DictionaryToken? FindFontDescriptor(
        PdfDocument document,
        DictionaryToken fontDictionary,
        string subtype)
    {
        var descriptor = PdfTokenNavigator.GetDictionary(document, fontDictionary, "FontDescriptor");
        if (descriptor is not null || !string.Equals(subtype, "Type0", StringComparison.Ordinal))
        {
            return descriptor;
        }

        var descendants = PdfTokenNavigator.GetArray(document, fontDictionary, "DescendantFonts");
        if (descendants.Count == 0)
        {
            return null;
        }

        var descendant = PdfTokenNavigator.ResolveDictionary(document, descendants[0]);
        return PdfTokenNavigator.GetDictionary(document, descendant, "FontDescriptor");
    }

    private static string? FindEmbeddedFileKey(DictionaryToken? descriptor)
    {
        if (descriptor is null)
        {
            return null;
        }

        foreach (var key in new[] { "FontFile", "FontFile2", "FontFile3" })
        {
            if (PdfTokenNavigator.Has(descriptor, key))
            {
                return key;
            }
        }

        return null;
    }

    /// <summary>
    /// Descreve <c>/Encoding</c> sem traduzir: nome literal, <c>Differences</c>
    /// quando o encoding e um dicionario com diferencas, ou <c>(sem /Encoding)</c>.
    /// </summary>
    private static string DescribeEncoding(IToken? token) => token switch
    {
        null => "(sem /Encoding)",
        NameToken name => name.Data,
        DictionaryToken dictionary when PdfTokenNavigator.Has(dictionary, "Differences") => "Differences",
        DictionaryToken dictionary => PdfTokenNavigator.GetName(dictionary, "BaseEncoding") ?? "Encoding(dicionario)",
        _ => token.ToString() ?? "(sem /Encoding)",
    };

    private static (bool IsSubset, string Prefix) SplitSubsetPrefix(string baseFont)
    {
        var match = SubsetPrefixPattern.Match(baseFont);
        return match.Success
            ? (true, match.Value.TrimEnd('+'))
            : (false, string.Empty);
    }

    private static IReadOnlyDictionary<int, ushort>? ResolveUnicodeToCid(
        PdfDocument document,
        DictionaryToken fontDictionary,
        string subtype,
        bool hasToUnicode)
    {
        if (!hasToUnicode || !string.Equals(subtype, "Type0", StringComparison.Ordinal))
        {
            return null;
        }

        var toUnicodeToken = PdfTokenNavigator.Get(fontDictionary, "ToUnicode");
        var stream = PdfTokenNavigator.ResolveStream(document, toUnicodeToken);
        if (stream is null || !PdfStreamDecoder.TryDecode(document, stream, out var bytes, out _))
        {
            return null;
        }

        return ToUnicodeCMapParser.ParseReverseMap(bytes);
    }

    private static string StripSubset(string baseFont) =>
        SubsetPrefixPattern.Replace(baseFont, string.Empty);
}
