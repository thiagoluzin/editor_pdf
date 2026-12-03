using PDFStudio.Security;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PDFStudio.Compression;

/// <summary>
/// Mede quanto pesa o stream de cada imagem de um PDF.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que isto não está no <see cref="CompressionAnalyzer"/>.</b> O analisador
/// trabalha <i>sobre o modelo</i> e por isso é testável sem abrir arquivo — foi
/// uma decisão da S24 e ela continua valendo. Só que o tamanho de um stream
/// <b>não está no modelo</b>: <see cref="ImageObject"/> descreve a imagem
/// (dimensões, cor, filtro, onde é desenhada) e não os bytes dela. Quem mede
/// precisa abrir o arquivo, e abrir arquivo é o que o analisador não faz.
/// </para>
/// <para>
/// A separação tem uma consequência prática que vale registrar: um preview que
/// usasse só o analisador cairia <b>sempre</b> no ramo "não foi possível
/// estimar", porque <c>StreamBytes</c> vem nulo dali. O recurso existiria e
/// nunca funcionaria — sem erro nenhum para denunciar.
/// </para>
/// </remarks>
public interface IImageStreamSizer
{
    /// <summary>
    /// Tamanho, em bytes, do stream de cada imagem do modelo.
    /// </summary>
    /// <returns>
    /// Id da imagem no modelo (<c>p0/i1</c>) para bytes do stream. Imagem que não
    /// puder ser localizada no arquivo <b>não entra</b> no mapa — ausência é
    /// "não sei", e um zero ali seria lido como "não pesa nada".
    /// </returns>
    IReadOnlyDictionary<string, long> Medir(string pdfPath, IReadOnlyList<PageModel> pages);
}

/// <inheritdoc cref="IImageStreamSizer"/>
/// <remarks>
/// Lê pelo PdfPig, como o <see cref="CompressionPipeline"/>, e pela mesma conta:
/// o índice da imagem no modelo (<see cref="ImageObject.ImageIndex"/>) é o
/// índice em <c>Page.GetImages()</c>. Usar o índice do modelo, e não uma busca
/// por dimensões, é o que garante que o preview e a compressão estejam falando
/// da <b>mesma</b> imagem.
/// </remarks>
public sealed class PdfImageStreamSizer : IImageStreamSizer
{
    /// <inheritdoc />
    public IReadOnlyDictionary<string, long> Medir(string pdfPath, IReadOnlyList<PageModel> pages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentNullException.ThrowIfNull(pages);

        var mapa = new Dictionary<string, long>(StringComparer.Ordinal);

        var imagens = pages.SelectMany(p => p.ImageObjects).ToList();

        // Documento sem imagem não abre o arquivo. Além de barato, isto mantém
        // o medidor longe de um PDF criptografado (o `Open` lançaria), que é
        // justamente o caso em que o modelo vem com zero páginas.
        if (imagens.Count == 0)
        {
            return mapa;
        }

        using var pdfStream = File.OpenRead(pdfPath);
        using var documento = PdfDocument.Open(pdfStream, PdfReadOptions.Create());

        // Uma passada por página, não por imagem: `GetPage` relê a página
        // inteira, e uma página com vinte fotos seria lida vinte vezes.
        foreach (var grupo in imagens.GroupBy(i => i.PageIndex))
        {
            if (grupo.Key < 0 || grupo.Key >= documento.NumberOfPages)
            {
                continue;
            }

            var daPagina = documento.GetPage(grupo.Key + 1).GetImages().ToList();

            foreach (var imagem in grupo)
            {
                if (ImageStreamBytes.Medir(daPagina, imagem) is { } bytes)
                {
                    mapa[imagem.Id] = bytes;
                }
            }
        }

        return mapa;
    }
}

/// <summary>
/// A conta de "quanto pesa o stream desta imagem", num lugar só.
/// </summary>
/// <remarks>
/// Existe para o <see cref="CompressionPipeline"/> e o
/// <see cref="PdfImageStreamSizer"/> <b>não</b> terem duas versões da mesma
/// medida. Duas cópias divergem com o tempo, e um preview que estima com uma
/// conta enquanto a gravação mede com outra produz exatamente a discrepância que
/// o preview existe para evitar.
/// </remarks>
internal static class ImageStreamBytes
{
    /// <summary>
    /// Bytes do stream, ou nulo quando a imagem não está na página lida.
    /// </summary>
    /// <param name="daPagina">Imagens da página, na ordem do leitor.</param>
    /// <param name="imagem">A imagem do modelo.</param>
    public static long? Medir(IReadOnlyList<IPdfImage> daPagina, ImageObject imagem)
    {
        ArgumentNullException.ThrowIfNull(daPagina);
        ArgumentNullException.ThrowIfNull(imagem);

        return imagem.ImageIndex >= 0 && imagem.ImageIndex < daPagina.Count
            ? daPagina[imagem.ImageIndex].RawMemory.Length
            : null;
    }

    /// <summary>
    /// Bytes do stream de uma imagem de um documento já aberto.
    /// </summary>
    /// <remarks>
    /// Relê a página a cada chamada, e por isso é o caminho de quem mede
    /// <b>uma</b> imagem. Quem mede muitas usa o mapa por página de
    /// <see cref="PdfImageStreamSizer.Medir"/>.
    /// </remarks>
    public static long? Medir(PdfDocument documento, ImageObject imagem)
    {
        ArgumentNullException.ThrowIfNull(documento);
        ArgumentNullException.ThrowIfNull(imagem);

        if (imagem.PageIndex < 0 || imagem.PageIndex >= documento.NumberOfPages)
        {
            return null;
        }

        return Medir(documento.GetPage(imagem.PageIndex + 1).GetImages().ToList(), imagem);
    }
}
