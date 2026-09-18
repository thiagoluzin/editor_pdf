using System.Globalization;
using System.Text;

namespace PDFStudio.Tests.Unit.Split;

/// <summary>
/// PDFs de teste da S17.
/// </summary>
/// <remarks>
/// <b>Nenhum PDF do corpus tem marcador</b> (verificado: os 3 reais e os 21
/// sintéticos não têm <c>/Outlines</c>), e o split por bookmark é justamente o
/// modo que mais depende da forma do arquivo. Então o arquivo é montado aqui,
/// com as seis variantes de destino que existem no mundo real:
/// <list type="bullet">
/// <item>destino direto (<c>/Dest [3 0 R /Fit]</c>);</item>
/// <item>ação indireta (<c>/A /S /GoTo /D /sec2</c>) com nome em <c>/Dests</c>;</item>
/// <item>nome em <b>árvore de nomes</b> (<c>/Names /Dests</c> com <c>/Kids</c>);</item>
/// <item>filho (nível 2), para provar que "nível 1" é recorte explícito;</item>
/// <item>marcador sem destino;</item>
/// <item>título em UTF-16BE e título com parênteses escapados.</item>
/// </list>
/// </remarks>
internal static class S17Fixtures
{
    /// <summary>Total de páginas do <see cref="BookmarkedPdf"/>.</summary>
    public const int BookmarkedPageCount = 6;

    /// <summary>
    /// PDF de 6 páginas com a árvore de marcadores descrita no cabeçalho.
    /// </summary>
    public static byte[] BookmarkedPdf() => Build(new Dictionary<int, string>
    {
        // 1 — catálogo
        [1] = "<</Type/Catalog/Pages 2 0 R/Outlines 16 0 R/Dests 17 0 R/Names 18 0 R>>",

        // 2 — árvore de páginas
        [2] = "<</Type/Pages/Kids[3 0 R 4 0 R 5 0 R 6 0 R 7 0 R 8 0 R]/Count 6>>",

        // 15 — fonte
        [15] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>",

        // 16 — raiz dos marcadores
        [16] = "<</Type/Outlines/First 21 0 R/Last 26 0 R/Count 6>>",

        // 17 — destinos nomeados (PDF 1.1): nome → array
        [17] = "<</sec2 [5 0 R /Fit]>>",

        // 18/19/20 — árvore de nomes (PDF 1.2+): nó com /Kids e folha com /Names
        [18] = "<</Dests 19 0 R>>",
        [19] = "<</Kids[20 0 R]>>",
        [20] = "<</Names[/sec3 [7 0 R /Fit]]>>",

        // 21..26 — marcadores de nível 1, na ordem em que o leitor os vê
        [21] = "<</Title (Capítulo 1)/Parent 16 0 R/Next 22 0 R/Dest [3 0 R /Fit]>>",
        [22] = "<</Title (Capítulo 2)/Parent 16 0 R/Prev 21 0 R/Next 23 0 R" +
               "/First 27 0 R/Last 27 0 R/Count 1/A<</S/GoTo/D /sec2>>>>",
        [23] = "<</Title <FEFF00430061007000ED00740075006C006F00200033>/Parent 16 0 R" +
               "/Prev 22 0 R/Next 24 0 R/Dest /sec3>>",
        [24] = "<</Title (Capítulo sem destino)/Parent 16 0 R/Prev 23 0 R/Next 25 0 R>>",
        [25] = "<</Title (Relatório: 2024/12 *final*?)/Parent 16 0 R/Prev 24 0 R" +
               "/Next 26 0 R/Dest [8 0 R /Fit]>>",
        [26] = "<</Title (Capítulo 1 \\(continuação\\))/Parent 16 0 R/Prev 25 0 R" +
               "/Dest [4 0 R /Fit]>>",

        // 27 — filho do marcador 22 (nível 2)
        [27] = "<</Title (Seção 2.1)/Parent 22 0 R/Dest [6 0 R /Fit]>>",
    });

    /// <summary>
    /// Monta o arquivo: objetos 3..8 são páginas e 9..14 seus content streams,
    /// quando não vierem no dicionário.
    /// </summary>
    public static byte[] Build(IReadOnlyDictionary<int, string> objects)
    {
        var all = new SortedDictionary<int, string>();
        foreach (var (number, body) in objects)
        {
            all[number] = body;
        }

        for (var page = 0; page < BookmarkedPageCount; page++)
        {
            var objectNumber = 3 + page;
            var contentNumber = 9 + page;

            if (!all.ContainsKey(objectNumber))
            {
                all[objectNumber] =
                    "<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]" +
                    "/Resources<</Font<</F1 15 0 R>>>>" +
                    $"/Contents {contentNumber} 0 R>>";
            }

            all[contentNumber] = Page(contentNumber, page + 1);
        }

        var builder = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        var numbers = all.Keys.ToList();

        foreach (var number in numbers)
        {
            offsets.Add(builder.Length);
            builder.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{all[number]}\nendobj\n");
        }

        var xrefOffset = builder.Length;
        builder.Append(CultureInfo.InvariantCulture, $"xref\n0 {numbers.Count + 1}\n");
        builder.Append("0000000000 65535 f \n");

        foreach (var offset in offsets)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        var size = numbers.Max() + 1;
        builder.Append(CultureInfo.InvariantCulture,
            $"trailer\n<</Size {size}/Root 1 0 R>>\nstartxref\n{xrefOffset}\n%%EOF\n");

        return Encoding.Latin1.GetBytes(builder.ToString());
    }

    private static string Page(int contentObjectNumber, int pageNumber)
    {
        var content = string.Join('\n',
            "0.85 0.88 0.95 rg 60 60 475 700 re f",
            "0 0 0 rg",
            $"BT /F1 24 Tf 72 720 Td (Pagina {pageNumber}) Tj ET");

        var bytes = Encoding.Latin1.GetByteCount(content);
        return $"<</Length {bytes}>>\nstream\n{content}\nendstream";
    }
}
