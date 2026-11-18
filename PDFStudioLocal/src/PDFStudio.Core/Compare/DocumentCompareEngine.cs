using System.Text;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Compare;

public sealed record PageDiffSummary(
    int OneBasedPageNumber,
    IReadOnlyList<string> AddedLines,
    IReadOnlyList<string> RemovedLines,
    double SimilarityPercent)
{
    public bool HasChanges => AddedLines.Count > 0 || RemovedLines.Count > 0;
}

public sealed record DocumentCompareReport(
    int LeftPageCount,
    int RightPageCount,
    int ChangedPageCount,
    string Summary,
    IReadOnlyList<PageDiffSummary> Pages);

/// <summary>Comparador de documentos PDF página a página (Fase 6).</summary>
public static class DocumentCompareEngine
{
    public static DocumentCompareReport Compare(
        IReadOnlyList<PageModel> leftPages,
        IReadOnlyList<PageModel> rightPages)
    {
        ArgumentNullException.ThrowIfNull(leftPages);
        ArgumentNullException.ThrowIfNull(rightPages);

        var max = Math.Max(leftPages.Count, rightPages.Count);
        var diffs = new List<PageDiffSummary>(max);

        for (var i = 0; i < max; i++)
        {
            var leftLines = i < leftPages.Count ? ExtractLines(leftPages[i]) : [];
            var rightLines = i < rightPages.Count ? ExtractLines(rightPages[i]) : [];

            var leftSet = new HashSet<string>(leftLines, StringComparer.Ordinal);
            var rightSet = new HashSet<string>(rightLines, StringComparer.Ordinal);

            var removed = leftLines.Where(l => !rightSet.Contains(l)).ToList();
            var added = rightLines.Where(l => !leftSet.Contains(l)).ToList();

            var totalUnique = new HashSet<string>(leftSet, StringComparer.Ordinal);
            totalUnique.UnionWith(rightSet);
            var intersection = leftSet.Count(l => rightSet.Contains(l));
            var similarity = totalUnique.Count == 0
                ? 100.0
                : Math.Round(100.0 * intersection / totalUnique.Count, 1);

            diffs.Add(new PageDiffSummary(i + 1, added, removed, similarity));
        }

        var changedCount = diffs.Count(d => d.HasChanges);
        var summary = changedCount == 0 && leftPages.Count == rightPages.Count
            ? $"Documentos idênticos em texto ({max} página(s))."
            : $"Diferenças detectadas em {changedCount} de {max} página(s) (esq: {leftPages.Count}, dir: {rightPages.Count}).";

        return new DocumentCompareReport(leftPages.Count, rightPages.Count, changedCount, summary, diffs);
    }

    /// <summary>Comparação rápida baseada nos objetos e streams brutos quando modelos completos não foram carregados.</summary>
    public static DocumentCompareReport CompareRawFiles(string leftPdfPath, string rightPdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leftPdfPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightPdfPath);

        var leftReader = PdfTextObjectReader.FromFile(leftPdfPath);
        var rightReader = PdfTextObjectReader.FromFile(rightPdfPath);

        var leftPages = ReadRawPageCount(leftReader);
        var rightPages = ReadRawPageCount(rightReader);

        var leftBytes = File.ReadAllBytes(leftPdfPath);
        var rightBytes = File.ReadAllBytes(rightPdfPath);
        var sameBytes = leftBytes.AsSpan().SequenceEqual(rightBytes);

        var max = Math.Max(Math.Max(1, leftPages), Math.Max(1, rightPages));
        var diffs = new List<PageDiffSummary>(max);
        for (var i = 0; i < max; i++)
        {
            var added = !sameBytes && i == 0 ? new[] { $"Alteração binária em relação a {Path.GetFileName(leftPdfPath)}" } : Array.Empty<string>();
            diffs.Add(new PageDiffSummary(i + 1, added, Array.Empty<string>(), sameBytes ? 100.0 : 50.0));
        }

        var summary = sameBytes
            ? $"Arquivos binariamente idênticos ({leftPages} página(s))."
            : $"Arquivos diferem (esq: {leftPages} pág., dir: {rightPages} pág.).";

        return new DocumentCompareReport(leftPages, rightPages, sameBytes ? 0 : 1, summary, diffs);
    }

    private static List<string> ExtractLines(PageModel page) =>
        page.TextObjects
            .Where(t => !t.IsDeleted && !t.IsInvisible && !string.IsNullOrWhiteSpace(t.CurrentText))
            .Select(t => t.CurrentText.Trim())
            .Concat(page.InsertedTextObjects.Where(t => !string.IsNullOrWhiteSpace(t.CurrentText)).Select(t => t.CurrentText.Trim()))
            .ToList();

    private static int ReadRawPageCount(PdfTextObjectReader reader)
    {
        var root = reader.RootObjectNumber();
        var catalog = root > 0 ? reader.DictionaryOf(root) : null;
        if (catalog is null) return 0;

        var at = Core.Editing.PdfDictionaryText.FindTopLevelKey(catalog, "Pages");
        if (at < 0) return 0;
        var vs = Core.Editing.PdfDictionaryText.SkipWhitespace(catalog, at);
        var pagesRef = Core.Editing.PdfDictionaryText.ReadReference(catalog, vs).objNum;
        if (pagesRef <= 0) return 0;

        return Core.Editing.PdfPageTree.Read(pagesRef, reader).PageCount;
    }
}
