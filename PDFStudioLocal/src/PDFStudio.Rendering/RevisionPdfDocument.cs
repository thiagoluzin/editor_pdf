using PDFStudio.Core.Pdf;
using SkiaSharp;

namespace PDFStudio.Rendering;

/// <summary>Retains the user destination while reading a recovered immutable revision.</summary>
internal sealed class RevisionPdfDocument(IPdfDocument inner, string destination) : IPdfDocument
{
    public string FilePath => destination;
    public string SourcePath => inner.SourcePath;
    public string SourceSha256 => inner.SourceSha256;
    public int PageCount => inner.PageCount;
    public PdfSize GetPageSize(int pageIndex) => inner.GetPageSize(pageIndex);
    public SKBitmap RenderPage(int pageIndex, double scale, CancellationToken cancellationToken = default)
        => inner.RenderPage(pageIndex, scale, cancellationToken);
    public void Dispose() => inner.Dispose();
}
