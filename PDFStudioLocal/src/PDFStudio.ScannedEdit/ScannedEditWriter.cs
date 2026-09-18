using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.ScannedEdit;

/// <summary>Uma região editada e o resultado da edição dela (S20).</summary>
/// <param name="Region">A região que foi editada.</param>
/// <param name="Edit">A imagem nova e a linha nova.</param>
public sealed record ScannedRegionOutcome(ScannedEditRegion Region, ScannedRegionEdit Edit);

/// <summary>
/// Transforma o resultado de uma edição de região no patch que o gravador
/// incremental entende (S20).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a ponte existe, em vez de o gravador receber o bitmap.</b> O
/// <c>IncrementalPatchWriter</c> vive no Core, que não conhece OpenCV nem Skia
/// (ver o comentário do <c>.csproj</c>). Ele recebe amostras RGB e uma lista de
/// linhas de camada; quem sabe converter bitmap em amostras e OCR em linhas é
/// esta camada. A alternativa — o Core referenciar este projeto — inverteria a
/// dependência e arrastaria OpenCV para dentro do gravador.
/// </para>
/// <para>
/// <b>A camada é montada a partir da página <i>final</i>.</b> Duas regiões
/// editadas na mesma página precisam entrar numa camada só; se cada patch
/// levasse a camada do seu próprio estado, o último a ser gravado apagaria a
/// edição do outro. Por isso a montagem recebe <b>todos</b> os resultados e
/// aplica as trocas em sequência, como a interface faz ao confirmar cada edição.
/// </para>
/// </remarks>
public static class ScannedEditWriter
{
    /// <summary>
    /// Monta o patch de gravação de uma região.
    /// </summary>
    /// <param name="region">Região editada.</param>
    /// <param name="edit">Resultado da edição (imagem nova + linha nova).</param>
    /// <param name="page">Resultado do OCR da página, <b>antes</b> da edição.</param>
    /// <param name="pageWidthPt">Largura da página em pontos (para a camada).</param>
    /// <param name="pageHeightPt">Altura da página em pontos.</param>
    /// <param name="updateLayer">
    /// Falso grava só a imagem e deixa a camada pesquisável como está — o que a
    /// sessão <b>não</b> recomenda: a busca continuaria achando o texto antigo.
    /// </param>
    /// <param name="sharedReferenceCount">
    /// Quantas vezes o XObject é desenhado no documento (<c>EditPlanBuilder.SharedReferenceCount</c>).
    /// </param>
    /// <param name="allowShared">Confirmação para gravar mesmo com XObject compartilhado.</param>
    public static ScannedEditPatch BuildPatch(
        ScannedEditRegion region,
        ScannedRegionEdit edit,
        OcrPage page,
        double pageWidthPt,
        double pageHeightPt,
        bool updateLayer = true,
        int sharedReferenceCount = 1,
        bool allowShared = false) =>
        BuildPagePatch(
            page,
            [new ScannedRegionOutcome(region, edit)],
            pageWidthPt,
            pageHeightPt,
            updateLayer,
            sharedReferenceCount,
            allowShared);

    /// <summary>
    /// Monta o patch de gravação de <b>todas</b> as regiões editadas de uma página.
    /// </summary>
    /// <param name="page">Resultado do OCR da página, antes das edições.</param>
    /// <param name="outcomes">Regiões editadas, na ordem em que foram confirmadas.</param>
    /// <param name="pageWidthPt">Largura da página em pontos.</param>
    /// <param name="pageHeightPt">Altura da página em pontos.</param>
    /// <param name="updateLayer">Falso grava só as imagens.</param>
    /// <param name="sharedReferenceCount">Quantas vezes o XObject é desenhado no documento.</param>
    /// <param name="allowShared">Confirmação para gravar mesmo com XObject compartilhado.</param>
    /// <exception cref="ArgumentException">Uma linha editada não pertence à página.</exception>
    /// <exception cref="InvalidOperationException">Os pixels não puderam virar XObject.</exception>
    public static ScannedEditPatch BuildPagePatch(
        OcrPage page,
        IReadOnlyList<ScannedRegionOutcome> outcomes,
        double pageWidthPt,
        double pageHeightPt,
        bool updateLayer = true,
        int sharedReferenceCount = 1,
        bool allowShared = false)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(outcomes);

        if (outcomes.Count == 0)
        {
            throw new ArgumentException("Nenhuma regiao editada.", nameof(outcomes));
        }

        var imagens = new List<ScannedImageReplacement>(outcomes.Count);
        var comTexto = page;

        foreach (var resultado in outcomes)
        {
            ArgumentNullException.ThrowIfNull(resultado);
            imagens.Add(new ScannedImageReplacement(
                resultado.Region.Image, Stream(resultado.Edit.Image)));
            comTexto = WithReplacedText(comTexto, resultado.Edit.UpdatedText);
        }

        var linhas = updateLayer
            ? SearchableTextLayerBuilder.FromOcr(comTexto, pageWidthPt, pageHeightPt).Lines
            : null;

        return new ScannedEditPatch(
            page.PageIndex,
            imagens,
            linhas,
            sharedReferenceCount,
            allowShared);
    }

    /// <summary>Amostras da imagem editada no formato de XObject do PDF.</summary>
    private static ImageXObjectStream Stream(SkiaSharp.SKBitmap imagem)
    {
        var rgb = SkiaBitmapBridge.ToRgb(imagem);
        var stream = ImageStreamBuilder.BuildFromRgb(rgb, imagem.Width, imagem.Height);

        if (!stream.CanApply)
        {
            throw new InvalidOperationException(
                $"Nao foi possivel converter a imagem editada em XObject: {stream.Warning}");
        }

        return stream;
    }

    /// <summary>
    /// A página do OCR com uma linha trocada pela versão editada.
    /// </summary>
    /// <remarks>
    /// <b>Troca por <see cref="OCRObject.Id"/>, e recusa quando não acha.</b> O
    /// <c>Id</c> (<c>p0/o12</c>) é a única chave estável entre o resultado do OCR e
    /// a região que o usuário editou. Trocar por posição na lista funcionaria
    /// enquanto ninguém reordenasse nada, e falharia em silêncio depois: a linha
    /// editada sairia com o texto de outra, e a busca acharia o valor no lugar
    /// errado da página.
    /// </remarks>
    public static OcrPage WithReplacedText(OcrPage page, OCRObject updated)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(updated);

        var trocado = false;
        var objetos = new List<OCRObject>(page.Objects.Count);
        foreach (var objeto in page.Objects)
        {
            if (!trocado && objeto.Id == updated.Id)
            {
                objetos.Add(updated);
                trocado = true;
                continue;
            }

            objetos.Add(objeto);
        }

        if (!trocado)
        {
            throw new ArgumentException(
                $"A linha '{updated.Id}' nao pertence ao OCR desta pagina ({page.Objects.Count} linhas).",
                nameof(updated));
        }

        return new OcrPage
        {
            PageIndex = page.PageIndex,
            BitmapWidth = page.BitmapWidth,
            BitmapHeight = page.BitmapHeight,
            Objects = objetos,
            MeanConfidence = objetos.Count == 0 ? 0 : objetos.Average(o => o.Confidence),
            Elapsed = page.Elapsed,
            Warning = page.Warning,
        };
    }
}
