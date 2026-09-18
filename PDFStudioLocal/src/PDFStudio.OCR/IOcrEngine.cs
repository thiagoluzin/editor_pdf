using PDFStudio.Imaging;
using SkiaSharp;

namespace PDFStudio.OCR;

/// <summary>
/// Reconhecimento optico de caracteres, 100% local.
/// </summary>
/// <remarks>
/// <b>Nenhuma implementacao desta interface pode falar com a rede.</b> O OCR e
/// a ultima etapa que um usuario espera que funcione num documento confidencial
/// aberto sem conexao; mandar a imagem da pagina para um servico violaria isso
/// mesmo que fosse rapido. Modelos em disco, inferencia no processo.
/// </remarks>
public interface IOcrEngine
{
    /// <summary>
    /// Reconhece o texto de uma pagina ja renderizada.
    /// </summary>
    /// <param name="page">Bitmap da pagina.</param>
    /// <param name="preprocessing">
    /// Pre-processamento da S18 a aplicar antes do reconhecimento, ou
    /// <c>null</c> para usar a imagem como esta.
    /// </param>
    /// <param name="ct">Cancelamento (o lote precisa poder abortar no meio).</param>
    /// <returns>
    /// O resultado por linha, na escala do bitmap de entrada.
    /// <b>Pagina sem texto devolve <see cref="OcrPage"/> vazio, nao nulo.</b>
    /// </returns>
    OcrPage Recognize(
        SKBitmap page,
        PreprocessOptions? preprocessing = null,
        CancellationToken ct = default);

    /// <summary>
    /// O mesmo que <see cref="Recognize(SKBitmap, PreprocessOptions?, CancellationToken)"/>,
    /// informando a pagina de origem (o lote reconhece varias de uma vez e o
    /// resultado precisa saber de qual pagina veio).
    /// </summary>
    OcrPage Recognize(
        SKBitmap page,
        int pageIndex,
        PreprocessOptions? preprocessing = null,
        CancellationToken ct = default);
}
