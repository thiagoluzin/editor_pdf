using UglyToad.PdfPig;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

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
/// A ordem importa: os filtros sao aplicados na ordem em que aparecem em
/// <c>/Filter</c> na <i>escrita</i>, entao para ler aplicam-se de tras para
/// frente.
/// </para>
/// </remarks>
internal static class PdfStreamDecoder
{
    /// <summary>
    /// Tenta decodificar. Devolve <c>false</c> com o motivo em
    /// <paramref name="error"/> em vez de lancar: um stream ilegivel nao pode
    /// derrubar a analise do documento inteiro.
    /// </summary>
    public static bool TryDecode(
        PdfDocument document,
        StreamToken stream,
        out byte[] bytes,
        out string? error)
    {
        var dictionary = stream.StreamDictionary;

        if (!dictionary.TryGet(NameToken.Create("Filter"), out IToken? filterToken) || filterToken is null)
        {
            bytes = stream.Data.ToArray();
            error = null;
            return true;
        }

        try
        {
            var provider = document.Structure.FilterProvider;
            var filters = provider.GetFilters(dictionary);
            var data = stream.Data;

            for (var i = filters.Count - 1; i >= 0; i--)
            {
                if (!filters[i].IsSupported)
                {
                    bytes = [];
                    error = $"filtro {i} ({filters[i].GetType().Name}) nao suportado";
                    return false;
                }

                data = filters[i].Decode(data, dictionary, provider, i);
            }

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
