using PDFStudio.Core.Pdf;
using SkiaSharp;

namespace PDFStudio.Rendering;

/// <summary>Retains the user destination while reading a recovered immutable revision.</summary>
internal sealed class RevisionPdfDocument(IPdfDocument inner, string destination) : IPdfDocument
{
    public string FilePath => destination;
    public string SourcePath => inner.SourcePath;
    public bool OwnsImmutableSnapshot => inner.OwnsImmutableSnapshot;
    public string SourceSha256 => inner.SourceSha256;
    public int PageCount => inner.PageCount;
    public bool IsEncrypted => inner.IsEncrypted;
    public (IReadOnlyDictionary<string, bool> State, IPdfDocument View) OpenLayerView(PdfLayerAction action,
        IReadOnlyDictionary<string, bool> state, CancellationToken token) => inner.OpenLayerView(action, state, token);
    public IReadOnlyList<PdfNamedDestination> NamedDestinations(CancellationToken token) => inner.NamedDestinations(token);
    public PdfLinkTarget? ReadNamedDestination(int index) => inner.ReadNamedDestination(index);
    public PdfLinkTarget? LinkAt(int pageIndex, double horizontalFraction, double verticalFraction, bool detectTextAddresses = false)
        => inner.LinkAt(pageIndex, horizontalFraction, verticalFraction, detectTextAddresses);
    public bool SupportsRegionRendering => inner.SupportsRegionRendering;
    public IReadOnlyList<PdfRect> GetTextRegions(int page, CancellationToken token) => inner.GetTextRegions(page, token);
    public SKBitmap RenderRegion(int pageIndex, double scale, SKRectI pixels, CancellationToken token)
        => inner.RenderRegion(pageIndex, scale, pixels, token);
    public PdfSize GetPageSize(int pageIndex) => inner.GetPageSize(pageIndex);
    public SKBitmap RenderForDisplay(int pageIndex, double scale, SKRectI? region, bool showComments, bool thinLines, CancellationToken token)
        => inner.RenderForDisplay(pageIndex, scale, region, showComments, thinLines, token);
    public SKBitmap RenderForPrint(int pageIndex, double scale, SKRectI? region = null, CancellationToken token = default)
        => inner.RenderForPrint(pageIndex, scale, region, token);
    public SKBitmap RenderWithThinLines(int pageIndex, double scale, SKRectI? region, CancellationToken token)
        => inner.RenderWithThinLines(pageIndex, scale, region, token);
    public IReadOnlyDictionary<int, string> ReadPageLabels(CancellationToken token) => inner.ReadPageLabels(token);
    public IReadOnlyList<PDFStudio.DocumentModel.ModelBounds> GetAnnotationBounds(int pageIndex) => inner.GetAnnotationBounds(pageIndex);
    public PDFStudio.DocumentModel.ModelMatrix DisplayToPage(int pageIndex) => inner.DisplayToPage(pageIndex);
    public SKBitmap RenderPage(int pageIndex, double scale, CancellationToken cancellationToken = default)
        => inner.RenderPage(pageIndex, scale, cancellationToken);
    public SKBitmap RenderTransparentPage(int pageIndex, double scale, CancellationToken token)
        => inner.RenderTransparentPage(pageIndex,scale,token);
    public SKBitmap RenderComparisonLayer(int pageIndex,double scale,ComparisonLayer layer,CancellationToken token)
        => inner.RenderComparisonLayer(pageIndex,scale,layer,token);
    public IReadOnlyList<ComparisonNote> ReadComparisonNotes(int pageIndex,CancellationToken token) => inner.ReadComparisonNotes(pageIndex,token);
    public void Dispose() => inner.Dispose();
}
