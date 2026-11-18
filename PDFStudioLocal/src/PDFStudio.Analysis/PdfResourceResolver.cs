using System.Text.RegularExpressions;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

/// <summary>
/// Resolve os recursos efetivos de uma pagina: <c>/Resources</c> (com heranca de
/// <c>/Pages</c>), fontes e XObjects.
/// </summary>
/// <remarks>
/// <para>
/// A heranca nao e detalhe: em <c>hard-07</c> a pagina <b>nao tem</b>
/// <c>/Resources</c> nenhum e a fonte vive no dicionario <c>/Pages</c> pai.
/// Quem so olha o dicionario da pagina conclui "a fonte nao existe" e marca o
/// texto como nao editavel.
/// </para>
/// <para>
/// O <see cref="FontInfo"/> e montado a partir do <b>dicionario do PDF</b>
/// (<c>/Subtype</c>, <c>/BaseFont</c>, <c>/Encoding</c>, <c>/ToUnicode</c>,
/// <c>/FontDescriptor</c>), nunca do nome que o extrator de texto informa.
/// </para>
/// </remarks>
internal static class PdfResourceResolver
{
    private const int MaxParentDepth = 32;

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

    /// <summary>Recursos efetivos da pagina, seguindo a cadeia de <c>/Parent</c>.</summary>
    public static PageResources Resolve(
        PdfDocument document,
        DictionaryToken pageDictionary,
        List<AnalysisDiagnostic> diagnostics,
        int pageIndex)
    {
        var (resources, inherited, depth) = FindResources(document, pageDictionary);

        if (resources is null)
        {
            return PageResources.Empty;
        }

        return Build(document, resources, diagnostics, pageIndex, inherited, depth);
    }

    /// <summary>
    /// Monta os recursos a partir de um dicionario <c>/Resources</c> ja
    /// localizado (usado tambem pelos Form XObjects, que trazem o seu proprio).
    /// </summary>
    public static PageResources Build(
        PdfDocument document,
        DictionaryToken resourcesDictionary,
        List<AnalysisDiagnostic> diagnostics,
        int pageIndex,
        bool inherited = false,
        int depth = 0)
    {
        var fonts = new Dictionary<string, FontInfo>(StringComparer.Ordinal);
        var fontDictionary = PdfTokenNavigator.GetDictionary(document, resourcesDictionary, "Font");

        if (fontDictionary is not null)
        {
            foreach (var (name, value) in fontDictionary.Data)
            {
                try
                {
                    fonts[name] = BuildFontInfo(document, name, value);
                }
                catch (Exception ex)
                {
                    // Fonte estranha nao pode derrubar a pagina: registra e segue.
                    diagnostics.Add(new AnalysisDiagnostic(
                        DiagnosticSeverity.Warning,
                        AnalysisCodes.FontNotResolved,
                        $"Nao foi possivel ler a fonte /{name}; o texto que a usa ficara sem fonte.",
                        pageIndex,
                        ex.Message));
                }
            }
        }

        var xobjects = new Dictionary<string, XObjectInfo>(StringComparer.Ordinal);
        var xobjectDictionary = PdfTokenNavigator.GetDictionary(document, resourcesDictionary, "XObject");

        if (xobjectDictionary is not null)
        {
            foreach (var (name, value) in xobjectDictionary.Data)
            {
                var stream = PdfTokenNavigator.ResolveStream(document, value);
                var subtype = PdfTokenNavigator.GetName(stream?.StreamDictionary, "Subtype") ?? "(desconhecido)";
                var (objectNumber, generation) = PdfTokenNavigator.ObjectIdOf(value);
                xobjects[name] = new XObjectInfo(name, subtype, objectNumber, generation);
            }
        }

        return new PageResources
        {
            Fonts = fonts,
            XObjects = xobjects,
            InheritedFromParent = inherited,
            InheritanceDepth = depth,
        };
    }

    /// <summary>
    /// Sobe a cadeia de <c>/Parent</c> ate achar <c>/Resources</c>. Devolve
    /// tambem se veio de ancestral e quantos niveis foram percorridos.
    /// </summary>
    private static (DictionaryToken? Resources, bool Inherited, int Depth) FindResources(
        PdfDocument document,
        DictionaryToken pageDictionary)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = pageDictionary;
        var depth = 0;

        while (current is not null && depth <= MaxParentDepth)
        {
            var own = PdfTokenNavigator.Get(current, "Resources");
            if (own is not null)
            {
                var resolved = PdfTokenNavigator.ResolveDictionary(document, own);
                if (resolved is not null)
                {
                    return (resolved, depth > 0, depth);
                }
            }

            var parentToken = PdfTokenNavigator.Get(current, "Parent");
            var reference = PdfTokenNavigator.ReferenceOf(parentToken);
            if (reference is not null && !visited.Add(reference))
            {
                // Cadeia ciclica: para em vez de girar para sempre.
                break;
            }

            current = PdfTokenNavigator.ResolveDictionary(document, parentToken);
            depth++;
        }

        return (null, false, 0);
    }

    private static FontInfo BuildFontInfo(PdfDocument document, string resourceName, IToken value)
    {
        var reference = PdfTokenNavigator.ReferenceOf(value);
        var dictionary = PdfTokenNavigator.ResolveDictionary(document, value) ?? DictionaryToken.Empty;

        var subtype = PdfTokenNavigator.GetName(dictionary, "Subtype") ?? string.Empty;
        var baseFont = PdfTokenNavigator.GetName(dictionary, "BaseFont") ?? string.Empty;
        var encodingToken = PdfTokenNavigator.Get(dictionary, "Encoding");

        var (isSubset, subsetPrefix) = SplitSubsetPrefix(baseFont);
        var descriptor = FindFontDescriptor(document, dictionary, subtype);
        var embeddedKey = FindEmbeddedFileKey(descriptor);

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

        return new FontInfo
        {
            ResourceName = resourceName,
            BaseFont = baseFont,
            Subtype = subtype,
            Encoding = DescribeEncoding(encodingToken),
            HasToUnicode = hasToUnicode,
            UnicodeToCid = unicodeToCid,
            IsSubset = isSubset,
            SubsetPrefix = subsetPrefix,
            IsEmbedded = embeddedKey is not null,
            EmbeddedFileKey = embeddedKey,
            Weight = weight,
            IsStandard14 = embeddedKey is null && Standard14Names.Contains(StripSubset(baseFont)),
            IsItalic = italicAngle != 0 || (flags & 64) != 0,
            ItalicAngle = italicAngle,
            Reference = reference,
            FirstChar = firstChar,
            LastChar = lastChar,
            HasWidths = hasWidths,
        };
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
