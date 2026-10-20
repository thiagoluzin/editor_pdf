using PDFStudio.Core.Pdf;
using SkiaSharp;

namespace PDFStudio.Rendering;

/// <summary>
/// Documento PDF aberto somente para leitura.
///
/// Contrato (§2): este objeto renderiza e mede geometria.
/// Nao existe nenhum metodo de gravacao aqui — edicao e responsabilidade
/// do Incremental Patch Writer (S12).
/// </summary>
public interface IPdfDocument : IDisposable
{
    /// <summary>Caminho do arquivo aberto.</summary>
    string FilePath { get; }

    /// <summary>Immutable revision used by rendering, analysis and saving.</summary>
    string SourcePath => FilePath;

    /// <summary>Content identity at open, independent of file size or timestamps.</summary>
    string SourceSha256 => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(SourcePath)));

    /// <summary>Total de paginas.</summary>
    int PageCount { get; }

    /// <summary>
    /// Tamanho da pagina em pontos PDF (independente de zoom).
    /// Ja vem <b>com a rotacao aplicada</b>: e o tamanho que aparece na tela e
    /// o tamanho do bitmap renderizado.
    /// </summary>
    PdfSize GetPageSize(int pageIndex);

    /// <summary>
    /// Renderiza a pagina em um bitmap BGRA.
    /// O chamador passa a ser dono do bitmap e deve descarta-lo.
    /// </summary>
    /// <param name="pageIndex">Indice zero-based da pagina.</param>
    /// <param name="scale">Fator de escala (1.0 = 72 DPI, 2.0 = 144 DPI...).</param>
    /// <param name="cancellationToken">Cancelamento da operacao.</param>
    SKBitmap RenderPage(int pageIndex, double scale, CancellationToken cancellationToken = default);
}
