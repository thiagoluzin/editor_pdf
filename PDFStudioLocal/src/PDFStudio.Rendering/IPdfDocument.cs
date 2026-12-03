using PDFStudio.Core.Pdf;
using SkiaSharp;

namespace PDFStudio.Rendering;

public enum PrintBoxKind { Art, Trim, Bleed }
public sealed record PrintBox(PrintBoxKind Kind, PdfRect Fraction);

public sealed record PdfLinkTarget(int PageIndex, uint Fit = 0, double? Left = null, double? Top = null,
    double? Zoom = null, double? RegionWidth = null, double? RegionHeight = null, Uri? Address = null,
    NamedPageAction? Action = null, LinkedArticleFile? ArticleFile = null, EmbeddedPdfLink? Embedded = null, PdfLayerAction? Layers = null);
public sealed record PdfNamedDestination(int Index, string Name, int Page)
{
    public string Description => $"{Name}   ·   Página {Page}";
}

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
    bool OwnsImmutableSnapshot => false;

    /// <summary>Content identity at open, independent of file size or timestamps.</summary>
    string SourceSha256
    {
        get
        {
            using var input = File.OpenRead(SourcePath);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
        }
    }

    /// <summary>Total de paginas.</summary>
    int PageCount { get; }

    bool IsEncrypted => false;
    (IReadOnlyDictionary<string, bool> State, IPdfDocument View) OpenLayerView(PdfLayerAction action,
        IReadOnlyDictionary<string, bool> state, CancellationToken token) =>
        PdfiumDocumentService.OpenLayerView(this, action, state, token, null);

    /// <summary>
    /// Tamanho da pagina em pontos PDF (independente de zoom).
    /// Ja vem <b>com a rotacao aplicada</b>: e o tamanho que aparece na tela e
    /// o tamanho do bitmap renderizado.
    /// </summary>
    PdfSize GetPageSize(int pageIndex);
    IReadOnlyList<PrintBox> GetPrintBoxes(int pageIndex) => [];
    IReadOnlyDictionary<int, string> ReadPageLabels(CancellationToken token) => new Dictionary<int, string>();
    PdfLinkTarget? LinkAt(int pageIndex, double horizontalFraction, double verticalFraction, bool detectTextAddresses = false) => null;
    IReadOnlyList<PdfNamedDestination> NamedDestinations(CancellationToken token) => [];
    PdfLinkTarget? ReadNamedDestination(int index) => null;

    IReadOnlyList<PDFStudio.DocumentModel.ModelBounds> GetAnnotationBounds(int pageIndex) => [];

    /// <summary>Maps bottom-left display coordinates in points back to the original PDF page.</summary>
    PDFStudio.DocumentModel.ModelMatrix DisplayToPage(int pageIndex) => PDFStudio.DocumentModel.ModelMatrix.Identity;

    /// <summary>
    /// Renderiza a pagina em um bitmap BGRA.
    /// O chamador passa a ser dono do bitmap e deve descarta-lo.
    /// </summary>
    /// <param name="pageIndex">Indice zero-based da pagina.</param>
    /// <param name="scale">Fator de escala (1.0 = 72 DPI, 2.0 = 144 DPI...).</param>
    /// <param name="cancellationToken">Cancelamento da operacao.</param>
    SKBitmap RenderPage(int pageIndex, double scale, CancellationToken cancellationToken = default);
    SKBitmap RenderWithThinLines(int pageIndex, double scale, SKRectI? region, CancellationToken token)
        => region is { } pixels ? RenderRegion(pageIndex, scale, pixels, token) : RenderPage(pageIndex, scale, token);
    SKBitmap RenderForDisplay(int pageIndex, double scale, SKRectI? region, bool showComments, bool thinLines, CancellationToken token)
        => thinLines ? RenderWithThinLines(pageIndex, scale, region, token)
            : region is { } pixels ? RenderRegion(pageIndex, scale, pixels, token) : RenderPage(pageIndex, scale, token);
    SKBitmap RenderForPrint(int pageIndex, double scale, SKRectI? region = null, CancellationToken token = default)
        => region is { } pixels ? RenderRegion(pageIndex, scale, pixels, token) : RenderPage(pageIndex, scale, token);
    bool SupportsRegionRendering => false;
    IReadOnlyList<PdfRect> GetTextRegions(int page, CancellationToken token) => throw new NotSupportedException();
    SKBitmap RenderRegion(int pageIndex, double scale, SKRectI pixels, CancellationToken token)
        => throw new NotSupportedException();
    SKBitmap RenderTransparentPage(int pageIndex, double scale, CancellationToken token)
        => throw new NotSupportedException();
    SKBitmap RenderComparisonLayer(int pageIndex,double scale,ComparisonLayer layer,CancellationToken token)
        => throw new NotSupportedException();
    IReadOnlyList<ComparisonNote> ReadComparisonNotes(int pageIndex,CancellationToken token) => throw new NotSupportedException();
}
