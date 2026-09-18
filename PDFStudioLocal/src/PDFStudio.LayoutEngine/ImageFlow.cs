using PDFStudio.Analysis;
using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>Bytes de uma imagem do PDF, prontos para embutir no DOCX.</summary>
/// <param name="Bytes">Conteudo do arquivo de imagem.</param>
/// <param name="Extension">Extensao sem ponto (<c>png</c>, <c>jpeg</c>).</param>
/// <param name="Warning">Motivo quando a imagem saiu degradada; nulo no caminho normal.</param>
public sealed record LayoutImageData(byte[] Bytes, string Extension, string? Warning = null);

/// <summary>
/// De onde o exportador tira os bytes das imagens.
/// </summary>
/// <remarks>
/// <b>Interface, e nao chamada direta ao <c>ImageExtractor</c>.</b> O exportador
/// precisa ser testavel sem um PDF em disco: com a interface, o teste entrega
/// bytes conhecidos e verifica o DOCX; sem ela, todo teste de DOCX dependeria de
/// um arquivo real com imagem.
/// </remarks>
public interface ILayoutImageSource
{
    /// <summary>Tenta obter os bytes da imagem; falso quando a extracao e recusada.</summary>
    bool TryGetImage(string pdfPath, ImageObject image, out LayoutImageData data);
}

/// <summary>
/// Extrai a imagem do PDF pela via ja existente (<c>ImageExtractor</c>, S14b).
/// </summary>
/// <remarks>
/// <para>
/// <b>Nao ha extracao nova aqui.</b> A S14b ja resolveu o problema dificil
/// (JPEG sai como os bytes originais, PNG e montado pelo leitor, a imagem e
/// conferida contra o modelo antes de ser usada). Reimplementar isso no
/// exportador seria a segunda copia de uma regra — exatamente o que o contrato
/// proibe.
/// </para>
/// <para>
/// <b>O custo e reabrir o PDF por imagem.</b> <c>ImageExtractor.Plan</c> abre o
/// documento a cada chamada. Para um documento com poucas imagens e aceitavel;
/// para um catalogo de 500 paginas com uma foto por pagina, nao e. Fica
/// registrado em <c>PENDENCIAS.md</c> em vez de escondido.
/// </para>
/// </remarks>
public sealed class PdfImageSource : ILayoutImageSource
{
    /// <inheritdoc/>
    public bool TryGetImage(string pdfPath, ImageObject image, out LayoutImageData data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentNullException.ThrowIfNull(image);

        var plan = ImageExtractor.Plan(pdfPath, image);
        if (!plan.CanApply || plan.Bytes.Length == 0)
        {
            data = null!;
            return false;
        }

        data = new LayoutImageData(plan.Bytes, plan.SuggestedExtension);
        return true;
    }
}

/// <summary>
/// Fluxo de imagens: legenda, e a fonte de pixels do modo Fidelidade.
/// </summary>
internal static class ImageFlow
{
    /// <summary>Palavras que abrem uma legenda.</summary>
    private static readonly string[] CaptionStarters =
    [
        "figura", "fig.", "fig", "tabela", "tab.", "imagem", "grafico", "quadro",
        "foto", "ilustracao", "figure", "table", "image", "chart",
    ];

    /// <summary>
    /// Acha a legenda de uma imagem: a linha logo abaixo, curta e/ou com o
    /// vocabulario de legenda.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Duas condicoes, e nao uma.</b> "Estar logo abaixo da figura" sozinho
    /// pegaria o primeiro paragrafo do texto que continua depois dela. O que
    /// fecha a legenda e o formato: linha curta (nao ocupa a largura da figura)
    /// <i>ou</i> comecando pelo vocabulario de legenda.
    /// </para>
    /// <para>
    /// <b>A legenda e retirada do fluxo.</b> Ela vira propriedade do bloco da
    /// imagem; sem isso o mesmo texto sairia duas vezes no DOCX — uma como
    /// legenda e outra como paragrafo.
    /// </para>
    /// </remarks>
    /// <param name="image">Caixa da imagem na pagina.</param>
    /// <param name="candidates">Linhas abaixo da imagem, ordenadas de cima para baixo.</param>
    /// <param name="options">Limiares.</param>
    /// <param name="line">A linha escolhida, quando ha legenda.</param>
    public static bool TryFindCaption(
        ModelBounds image,
        IReadOnlyList<LayoutLine> candidates,
        LayoutOptions options,
        out LayoutLine? line)
    {
        line = null;

        foreach (var candidate in candidates)
        {
            var gap = image.Bottom - candidate.Box.Top;
            if (gap < -options.IndentTolerancePt)
            {
                continue;
            }

            if (gap > options.CaptionGapFactor * candidate.FontSizePt)
            {
                break;
            }

            var startsWithMarker = StartsWithCaptionMarker(candidate.Text);
            var narrow = candidate.Box.Width <= image.Width * 0.6;

            if (startsWithMarker || narrow)
            {
                line = candidate;
                return true;
            }

            break;
        }

        return false;
    }

    /// <summary>O texto comeca com o vocabulario de legenda?</summary>
    public static bool StartsWithCaptionMarker(string text)
    {
        var trimmed = text.TrimStart();
        return CaptionStarters.Any(marker =>
            trimmed.StartsWith(marker, StringComparison.OrdinalIgnoreCase) &&
            (trimmed.Length == marker.Length || !char.IsLetter(trimmed[marker.Length])));
    }
}
