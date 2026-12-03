using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Troca dos pixels de <b>uma</b> imagem (S20).
/// </summary>
/// <param name="Image">A imagem do documento cujo XObject será redefinido.</param>
/// <param name="Stream">Os pixels novos, já no formato de XObject.</param>
public sealed record ScannedImageReplacement(ImageObject Image, ImageXObjectStream Stream);

/// <summary>
/// O que gravar depois de editar uma região de página escaneada (S20).
/// </summary>
/// <param name="PageIndex">Página editada (base zero).</param>
/// <param name="Images">Imagens cujos pixels mudaram — na prática, a do scan.</param>
/// <param name="Layer">
/// Camada pesquisável <b>completa</b> da página depois da edição, ou <c>null</c>
/// para deixar a camada como está. Uma lista vazia apaga a camada de OCR do editor.
/// </param>
/// <param name="SharedReferenceCount">
/// Quantas vezes o XObject da imagem é desenhado no documento (S14b). Maior que 1
/// significa que a troca atinge outra página.
/// </param>
/// <param name="AllowShared">
/// Verdadeiro quando o usuário confirmou que a troca pode atingir todas as páginas
/// que desenham o mesmo XObject.
/// </param>
/// <remarks>
/// <para>
/// <b>Por que a camada é da página, e não da região.</b> A camada pesquisável é um
/// content stream por página. Se cada região trouxesse "a sua" camada, uma página
/// com duas regiões editadas ficaria com duas camadas — e o texto antigo de uma
/// delas sobreviveria, que é exatamente o defeito que a sessão existe para evitar.
/// Por isso o patch carrega a lista <b>inteira</b> de linhas da página, e o
/// gravador junta vários patches da mesma página numa camada só.
/// </para>
/// <para>
/// <b>O que a gravação garante.</b> As duas operações — redefinir a imagem e
/// trocar a camada — vão para o <b>mesmo</b> incremental update. Separá-las em
/// dois salvamentos faria o segundo reescrever os offsets que o primeiro acabou
/// de produzir, e um arquivo com a imagem nova e a camada velha é um documento que
/// busca o valor errado.
/// </para>
/// </remarks>
public sealed record ScannedEditPatch(
    int PageIndex,
    IReadOnlyList<ScannedImageReplacement> Images,
    IReadOnlyList<SearchableTextLine>? Layer = null,
    int SharedReferenceCount = 1,
    bool AllowShared = false,
    bool IsolateImage = false)
{
    public PDFStudio.DocumentModel.ModelMatrix? DisplayToPage { get; init; }
}
