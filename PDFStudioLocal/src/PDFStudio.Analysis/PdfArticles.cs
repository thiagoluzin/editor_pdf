using PDFStudio.Security;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using static PDFStudio.Core.Pdf.PdfTokenNavigator;

namespace PDFStudio.Analysis;

public sealed record ArticlePassage(int Page, ModelBounds Bounds)
{
    public int BeadIndex { get; init; }
}
public sealed record PdfArticle(string Title, IReadOnlyList<ArticlePassage> Passages)
{
    public int ThreadIndex { get; init; }
}

public static class PdfArticles
{
    public static IReadOnlyList<PdfArticle> Read(string source, CancellationToken token)
    {
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        var catalog = pdf.Structure.Catalog.CatalogDictionary;
        var threads = GetArray(pdf, catalog, "Threads");
        if (threads.Count == 0) return [];
        var pages = new Dictionary<IndirectReference, int>();
        foreach (var page in ArticleThreadLinks.PageReferences(pdf, token)) pages[page] = pages.Count + 1;
        var articles = new List<PdfArticle>();
        for (int threadIndex = 0; threadIndex < threads.Count; threadIndex++)
        {
            token.ThrowIfCancellationRequested();
            var dictionary = ResolveDictionary(pdf, threads[threadIndex]);
            var info = GetDictionary(pdf, dictionary, "I");
            var title = ArticleThreadLinks.TextString(pdf, Get(info, "Title"));
            var passages = new List<ArticlePassage>();
            int beadIndex = 0;
            foreach (var bead in ArticleThreadLinks.Beads(pdf, dictionary))
            {
                token.ThrowIfCancellationRequested();
                var region = ResolveDictionary(pdf, bead);
                if (Get(region, "P") is IndirectReferenceToken page && pages.TryGetValue(page.Data, out int number)
                    && ArticleThreadLinks.Bounds(pdf, region) is { } bounds)
                {
                    passages.Add(new(number, bounds) { BeadIndex = beadIndex });
                }
                beadIndex++;
            }
            if (passages.Count > 0) articles.Add(new(string.IsNullOrWhiteSpace(title) ? $"Artigo {threadIndex + 1}" : title, passages) { ThreadIndex = threadIndex });
        }
        return articles;
    }

    // Fractions in the rendered page, with the origin at the top left.
    public static (double Left, double Top, double Right, double Bottom) VisibleRegion(string source, ArticlePassage passage)
    {
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        var frame = PdfPageDisplayFrame.Read(pdf, pdf.GetPage(passage.Page));
        ModelMatrix.DisplayToPage(frame.Crop, frame.Rotation).TryInvert(out var display);
        var region = display.TransformBounds(passage.Bounds);
        var page = display.TransformBounds(frame.Crop);
        return (Math.Clamp(region.Left / page.Width, 0, 1), Math.Clamp(1 - region.Top / page.Height, 0, 1),
            Math.Clamp(region.Right / page.Width, 0, 1), Math.Clamp(1 - region.Bottom / page.Height, 0, 1));
    }
}
