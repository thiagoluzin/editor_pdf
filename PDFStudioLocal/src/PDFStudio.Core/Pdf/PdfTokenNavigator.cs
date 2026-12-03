using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Pdf;

/// <summary>
/// Leitura defensiva de tokens do PdfPig: resolve referencias indiretas e
/// devolve o valor ja convertido, ou o padrao, sem lancar.
/// </summary>
/// <remarks>
/// Existe para que o resto do analyzer nao fique cheio de <c>as DictionaryToken</c>
/// e <c>is NumericToken</c> soltos. Todas as funcoes aceitam entrada estranha e
/// devolvem <c>null</c>/padrao em vez de excecao — e a base da regra "nunca
/// derrubar por causa de um objeto esquisito".
/// </remarks>
internal static class PdfTokenNavigator
{
    /// <summary>Limite de saltos em cadeia de referencias indiretas (evita ciclo).</summary>
    public const int MaxIndirectHops = 16;

    /// <summary>Resolve <c>N 0 R</c> ate chegar em um token direto.</summary>
    public static IToken? Resolve(PdfDocument document, IToken? token)
    {
        var hops = 0;
        while (token is IndirectReferenceToken reference && hops++ < MaxIndirectHops)
        {
            token = document.Structure.GetObject(reference.Data)?.Data;
        }

        return token;
    }

    public static DictionaryToken? ResolveDictionary(PdfDocument document, IToken? token) =>
        Resolve(document, token) as DictionaryToken;

    public static StreamToken? ResolveStream(PdfDocument document, IToken? token) =>
        Resolve(document, token) as StreamToken;

    public static IToken? Get(DictionaryToken? dictionary, string key) =>
        dictionary is not null && dictionary.Data.TryGetValue(NameToken.Create(key), out var token) ? token : null;

    public static bool Has(DictionaryToken? dictionary, string key) => Get(dictionary, key) is not null;

    public static DictionaryToken? GetDictionary(PdfDocument document, DictionaryToken? dictionary, string key) =>
        ResolveDictionary(document, Get(dictionary, key));

    public static StreamToken? GetStream(PdfDocument document, DictionaryToken? dictionary, string key) =>
        ResolveStream(document, Get(dictionary, key));

    public static string? GetName(DictionaryToken? dictionary, string key) =>
        Get(dictionary, key) is NameToken name ? name.Data : null;

    public static double GetNumber(DictionaryToken? dictionary, string key, double fallback = 0) =>
        Get(dictionary, key) is NumericToken number ? number.Double : fallback;

    /// <summary>
    /// Valor de um array do dicionario, <b>resolvendo referencia indireta</b>.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha medida em PDF real.</b> O Chromium escreve
    /// <c>/DescendantFonts [ 29 0 R ]</c> (array direto); o Word escreve
    /// <c>/DescendantFonts 37 0 R</c> (referencia para um array). Sem resolver a
    /// referencia o array sai vazio e a fonte Type0 do Word e classificada como
    /// "nao embutida" — a S14 deixaria de reescrever texto no produtor de PDF
    /// mais comum do planeta. Nenhum PDF do corpus sintetico usava a forma
    /// indireta, e por isso isto so apareceu com documento real.
    /// </remarks>
    public static IReadOnlyList<IToken> GetArray(
        PdfDocument document,
        DictionaryToken? dictionary,
        string key) =>
        Resolve(document, Get(dictionary, key)) is ArrayToken array ? array.Data : [];

    internal static (ModelBounds Media, ModelBounds Crop) PageBoxes(PdfDocument document, DictionaryToken pageDictionary, ModelBounds fallbackMedia)
    {
        ModelBounds? declaredCrop = null, declaredMedia = null;
        var seen = new HashSet<DictionaryToken>(ReferenceEqualityComparer.Instance);
        for (var dictionary = pageDictionary; dictionary is not null && seen.Count < 128 && seen.Add(dictionary);
             dictionary = PdfTokenNavigator.GetDictionary(document, dictionary, "Parent"))
        {
            ModelBounds? ReadBox(string name)
            {
                if (PdfTokenNavigator.GetArray(document, dictionary, name) is not { Count: 4 } values) return null;
                double[] coords = new double[4];
                for (int i = 0; i < coords.Length; i++)
                {
                    if (PdfTokenNavigator.Resolve(document, values[i]) is not NumericToken number) return null;
                    coords[i] = number.Double;
                }
                var bounds = ModelBounds.FromEdges(coords[0], coords[1], coords[2], coords[3]);
                return bounds.IsEmpty ? null : bounds;
            }
            declaredCrop ??= ReadBox("CropBox");
            declaredMedia ??= ReadBox("MediaBox");
            if (declaredCrop.HasValue && declaredMedia.HasValue) break;
        }
        var actualMedia = declaredMedia ?? fallbackMedia;
        var crop = actualMedia.VisibleCrop(declaredCrop);
        return (actualMedia, crop);
    }

    internal static DictionaryToken? FindPage(PdfDocument pdf, int index, CancellationToken token) =>
        FindPage(pdf, index, token, out _);

    internal static DictionaryToken? FindPage(PdfDocument pdf, int index, CancellationToken token, out string? reference)
    {
        reference = null;
        var node = GetDictionary(pdf, pdf.Structure.Catalog.CatalogDictionary, "Pages");
        var visited = new HashSet<DictionaryToken>(ReferenceEqualityComparer.Instance);
        while (node != null && visited.Add(node))
        {
            token.ThrowIfCancellationRequested();
            if (GetName(node, "Type") == "Page") return index == 0 ? node : null;
            var children = GetArray(pdf, node, "Kids");
            node = null;
            foreach (var child in children)
            {
                var branch = ResolveDictionary(pdf, child);
                var count = GetName(branch, "Type") == "Page" ? 1 : GetNumber(branch, "Count");
                if (count <= index) { index -= (int)Math.Max(0, count); continue; }
                node = branch;
                reference = ReferenceOf(child);
                break;
            }
        }
        return null;
    }

    /// <summary>Texto de referencia indireta (<c>5 0 R</c>) ou <c>null</c>.</summary>
    public static string? ReferenceOf(IToken? token) =>
        token is IndirectReferenceToken reference ? ReferenceOf(reference.Data) : null;

    public static string ReferenceOf(IndirectReference reference) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{reference.ObjectNumber} {reference.Generation} R");

    /// <summary>Numero e geracao de um objeto indireto (0/0 quando o token e direto).</summary>
    public static (long ObjectNumber, int Generation) ObjectIdOf(IToken? token) =>
        token is IndirectReferenceToken reference
            ? (reference.Data.ObjectNumber, reference.Data.Generation)
            : (0, 0);

    /// <summary>Resolve o objeto indireto pelo numero/geracao.</summary>
    public static IToken? ResolveById(PdfDocument document, long objectNumber, int generation)
    {
        if (objectNumber <= 0)
        {
            return null;
        }

        return Resolve(document, new IndirectReferenceToken(new IndirectReference(objectNumber, generation)));
    }

    /// <summary>Numero em <c>position</c>, ou <paramref name="fallback"/>.</summary>
    public static double NumberAt(IReadOnlyList<IToken> operands, int position, double fallback = 0) =>
        position >= 0 && position < operands.Count && operands[position] is NumericToken number
            ? number.Double
            : fallback;

    /// <summary>Nome em <c>position</c> (sem a barra), ou <c>null</c>.</summary>
    public static string? NameAt(IReadOnlyList<IToken> operands, int position) =>
        position >= 0 && position < operands.Count && operands[position] is NameToken name
            ? name.Data
            : null;

    /// <summary>
    /// Bytes de um operando de texto: <c>(...)</c> ou <c>&lt;...&gt;</c>.
    /// </summary>
    /// <remarks>
    /// Os dois formatos aparecem de verdade: <c>hard-04</c> escreve o CID com
    /// <c>&lt;0001000200030004&gt;</c>, que o tokenizador entrega como
    /// <see cref="HexToken"/>, e nao como <see cref="StringToken"/>.
    /// </remarks>
    public static byte[] BytesOf(IToken? token) => token switch
    {
        StringToken text => text.GetBytes(),
        HexToken hex => hex.Bytes.ToArray(),
        _ => [],
    };
}
