using PDFStudio.Core.Pdf;
using SkiaSharp;

namespace PDFStudio.Rendering;

/// <summary>
/// Render assincrono de pagina. E a unica porta de entrada para pixels:
/// todo mundo que precisa de uma imagem de pagina passa por aqui.
/// </summary>
public interface IPageRenderService
{
    /// <summary>
    /// Renderiza a pagina na escala pedida.
    /// </summary>
    /// <param name="pageIndex">Indice zero-based.</param>
    /// <param name="scale">Escala do PDFium (1.0 = 72 DPI). Para a tela use
    /// <c>zoom * dpiScale</c>.</param>
    /// <param name="cancellationToken">
    /// Cancelamento. O render nativo nao e interrompivel no meio: o token e
    /// honrado antes de comecar, durante a espera e na entrega.
    /// </param>
    /// <returns>Bitmap que o chamador passa a ser dono (descartar com Dispose).</returns>
    Task<SKBitmap> RenderAsync(int pageIndex, double scale, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IPageRenderService"/>
/// <remarks>
/// <para>
/// <b>R1 (revisao S01-S03), decidida na S04.</b> Das duas opcoes que a revisao
/// deixou em aberto, a de pool de handles foi <b>descartada por medicao</b>: o
/// PDFium corrompe a memoria (0xC0000005) quando dois documentos renderizam ao
/// mesmo tempo. Restou a fila serializada — e e o que ha aqui.
/// </para>
/// <para>
/// A serializacao de fato acontece em <see cref="PdfiumLibrary.Gate"/> (um por
/// processo). Este servico faz o resto da fila:
/// </para>
/// <list type="bullet">
/// <item>limita quantos renders ficam em voo, para nao ocupar uma thread do pool
/// por pagina enquanto esperam o gate;</item>
/// <item>roda o render fora da thread de chamada (a UI nunca bloqueia);</item>
/// <item>propaga cancelamento.</item>
/// </list>
/// <para>
/// Custo medido: 200 paginas A4 simples a 100% saem em ~370 ms (~1,8 ms/pagina).
/// Cabe na "rolagem fluida" com pre-render de margem, que e trabalho do viewer.
/// </para>
/// </remarks>
public sealed class PageRenderService : IPageRenderService
{
    /// <summary>
    /// Quantos renders podem ficar enfileirados esperando o gate do PDFium.
    /// Nao e paralelismo: e o limite de threads paradas na fila.
    /// </summary>
    public const int DefaultMaxInFlight = 4;

    private readonly IPdfDocument _document;
    private readonly SemaphoreSlim _inFlight;

    public PageRenderService(IPdfDocument document, int maxInFlight = DefaultMaxInFlight)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxInFlight, 1);

        _document = document;
        _inFlight = new SemaphoreSlim(maxInFlight, maxInFlight);
    }

    public async Task<SKBitmap> RenderAsync(
        int pageIndex,
        double scale,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _inFlight.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Task.Run e obrigatorio: se o semaforo foi liberado de forma
            // sincrona, ainda estamos na thread de UI — renderizar ali travaria
            // a janela. O gate do PDFium fica la dentro.
            return await Task.Run(
                () => _document.RenderPage(pageIndex, scale, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _inFlight.Release();
        }
    }
}

/// <summary>
/// Leitura dos tamanhos de pagina, feita uma unica vez na abertura.
/// </summary>
public static class PdfPageSizes
{
    /// <summary>
    /// Tamanho de cada pagina em pontos PDF, ja com a rotacao aplicada
    /// (o PDFium devolve a pagina como ela aparece na tela).
    /// </summary>
    public static PdfSize[] Read(IPdfDocument document) => Read(document, default);

    public static PdfSize[] Read(IPdfDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        var sizes = new PdfSize[document.PageCount];
        for (var i = 0; i < sizes.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { sizes[i] = document.GetPageSize(i); }
            catch (PdfException ex) when (ex is not PdfPasswordException)
            {
                // Reserve space for the page's error panel so neighbouring pages remain reachable.
                sizes[i] = i > 0 ? sizes[i - 1] : PdfSize.A4;
                Serilog.Log.Warning(ex, "Não foi possível medir a página {Page}", i + 1);
            }
        }

        return sizes;
    }
}
