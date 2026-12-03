using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using PDFStudio.Security;

namespace PDFStudio.Core.Pdf;

/// <summary>
/// Decodifica os filtros de um stream (<c>FlateDecode</c>, <c>LZWDecode</c>,
/// <c>ASCIIHexDecode</c>, ...) usando o provedor de filtros do proprio PdfPig.
/// </summary>
/// <remarks>
/// <para>
/// <b>Medido na S07:</b> <c>StreamToken.Data</c> guarda os bytes <b>crus</b>,
/// ainda comprimidos. Em <c>sample-02</c> reescrito pelo qpdf com
/// <c>--compress-streams=y</c>: <c>Data</c> comeca em <c>78 9C</c> (zlib) e tem
/// 221 bytes; depois de decodificar, 371 bytes de texto claro. Por isso o
/// tokenizador precisa receber o resultado desta classe, e nao
/// <c>StreamToken.Data</c>.
/// </para>
/// <para>
/// A leitura aplica os filtros na ordem declarada em <c>/Filter</c>.
/// </para>
/// </remarks>
internal static class PdfStreamDecoder
{
    // The limit applies to each decoded page, font or form stream, independently of the document size.
    internal const int DefaultLimit = PdfReadOptions.DefaultStreamLimit;

    /// <summary>
    /// Tenta decodificar. Devolve <c>false</c> com o motivo em
    /// <paramref name="error"/> em vez de lancar: um stream ilegivel nao pode
    /// derrubar a analise do documento inteiro.
    /// </summary>
    public static bool TryDecode(
        PdfDocument document,
        StreamToken stream,
        out byte[] bytes,
        out string? error,
        int maximumBytes = DefaultLimit)
    {
        try
        {
            maximumBytes = PdfReadOptions.DocumentLimit(document, maximumBytes);
            var dictionary = stream.StreamDictionary;
            // These are stream objects. /F can identify an external file here;
            // only an inline image uses it as the short form of /Filter.
            if (PdfTokenNavigator.Get(dictionary, "F") != null) dictionary = dictionary.Without("F");
            foreach (var key in new[] { "Filter", "DecodeParms", "DP" })
            {
                var token = PdfTokenNavigator.Get(dictionary, key);
                if (token == null) continue;
                var resolved = PdfTokenNavigator.Resolve(document, token);
                if (resolved is ArrayToken array && array.Data.Any(t => t is IndirectReferenceToken))
                    resolved = new ArrayToken(array.Data.Select(t => PdfTokenNavigator.Resolve(document, t) ?? t).ToArray());
                if (resolved != null && !ReferenceEquals(resolved, token)) dictionary = dictionary.With(key, resolved);
            }
            var provider = PdfReadOptions.Filters(maximumBytes);
            var filters = provider.GetFilters(dictionary);
            var data = stream.Data;

            for (var i = 0; i < filters.Count; i++)
            {
                if (!filters[i].IsSupported)
                {
                    bytes = [];
                    error = $"filtro {i} ({filters[i].GetType().Name}) nao suportado";
                    return false;
                }

                data = filters[i].Decode(data, dictionary, provider, i);
            }
            LimitedPdfDecoder.CheckSize(data.Length, maximumBytes);
            bytes = data.ToArray();
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            bytes = [];
            error = ex.Message;
            return false;
        }
    }

    internal static byte[] Inflate(ReadOnlyMemory<byte> encoded, int maximumBytes = DefaultLimit) =>
        LimitedPdfDecoder.Inflate(encoded, maximumBytes).ToArray();

    /// <summary>Nomes declarados em <c>/Filter</c>, na ordem do PDF.</summary>
    public static IReadOnlyList<string> FilterNames(DictionaryToken? dictionary)
    {
        var token = PdfTokenNavigator.Get(dictionary, "Filter");

        return token switch
        {
            NameToken name => [name.Data],
            ArrayToken array => [.. array.Data.OfType<NameToken>().Select(n => n.Data)],
            _ => [],
        };
    }
}
