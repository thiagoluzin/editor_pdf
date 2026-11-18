using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Parágrafo lógico inferido a partir de linhas adjacentes (<see cref="TextObject"/>)
/// da mesma página.
/// </summary>
public sealed record ParagraphBlock(
    string Id,
    int PageIndex,
    IReadOnlyList<TextObject> Lines,
    ModelBounds BoundingBox,
    string CombinedText,
    double DominantFontSize,
    string? DominantFamily);

/// <summary>
/// Agrupa objetos de texto adjacentes de uma página em blocos de parágrafo
/// lógicos multi-linha.
/// </summary>
public static class ParagraphClusterer
{
    public static IReadOnlyList<ParagraphBlock> GroupPageParagraphs(PageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var candidates = page.TextObjects
            .Concat(page.InsertedTextObjects)
            .Where(t => !t.IsDeleted && !string.IsNullOrWhiteSpace(t.CurrentText))
            .OrderByDescending(t => t.BoundingBox.Top)
            .ThenBy(t => t.BoundingBox.Left)
            .ToList();

        if (candidates.Count == 0)
        {
            return Array.Empty<ParagraphBlock>();
        }

        var clusters = new List<List<TextObject>>();
        foreach (var candidate in candidates)
        {
            List<TextObject>? matched = null;
            for (var i = clusters.Count - 1; i >= 0; i--)
            {
                var last = clusters[i][^1];
                if (AreAdjacentLines(last, candidate))
                {
                    matched = clusters[i];
                    break;
                }
            }

            if (matched is not null)
            {
                matched.Add(candidate);
            }
            else
            {
                clusters.Add([candidate]);
            }
        }

        var result = new List<ParagraphBlock>(clusters.Count);
        for (var i = 0; i < clusters.Count; i++)
        {
            var lines = clusters[i];
            var left = lines.Min(l => l.BoundingBox.Left);
            var bottom = lines.Min(l => l.BoundingBox.Bottom);
            var right = lines.Max(l => l.BoundingBox.Right);
            var top = lines.Max(l => l.BoundingBox.Top);
            var bounds = ModelBounds.FromEdges(left, bottom, right, top);
            var combined = string.Join(" ", lines.Select(l => l.CurrentText.Trim()));
            var first = lines[0];
            var dominantSize = EffectiveFontSize(first);
            var dominantFamily = first.CurrentFontFamily ?? first.Font?.BaseFont;

            result.Add(new ParagraphBlock(
                Id: $"p{page.PageIndex}/para{i}",
                PageIndex: page.PageIndex,
                Lines: lines,
                BoundingBox: bounds,
                CombinedText: combined,
                DominantFontSize: dominantSize,
                DominantFamily: dominantFamily));
        }

        return result;
    }

    public static TextObject? FindNextMergeableLine(PageModel page, TextObject current)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(current);

        if (current.IsDeleted)
        {
            return null;
        }

        var paragraphs = GroupPageParagraphs(page);
        foreach (var para in paragraphs)
        {
            for (var i = 0; i < para.Lines.Count - 1; i++)
            {
                if (ReferenceEquals(para.Lines[i], current) || para.Lines[i].Id == current.Id)
                {
                    return para.Lines[i + 1];
                }
            }
        }

        return null;
    }

    private static bool AreAdjacentLines(TextObject upper, TextObject lower)
    {
        var sizeA = EffectiveFontSize(upper);
        var sizeB = EffectiveFontSize(lower);
        var maxSize = Math.Max(1.0, Math.Max(sizeA, sizeB));

        if (Math.Abs(sizeA - sizeB) > 1.5)
        {
            return false;
        }

        var gap = upper.BoundingBox.Bottom - lower.BoundingBox.Top;
        if (gap < -0.35 * maxSize || gap > 1.85 * maxSize)
        {
            return false;
        }

        var leftAligned = Math.Abs(upper.BoundingBox.Left - lower.BoundingBox.Left) <= 2.5 * maxSize;
        if (leftAligned)
        {
            return true;
        }

        var overlapLeft = Math.Max(upper.BoundingBox.Left, lower.BoundingBox.Left);
        var overlapRight = Math.Min(upper.BoundingBox.Right, lower.BoundingBox.Right);
        var overlapWidth = Math.Max(0.0, overlapRight - overlapLeft);
        var minWidth = Math.Max(1.0, Math.Min(upper.BoundingBox.Width, lower.BoundingBox.Width));
        return (overlapWidth / minWidth) >= 0.50;
    }

    private static double EffectiveFontSize(TextObject obj) =>
        Math.Max(1.0, obj.CurrentFontSize ?? obj.FontSize);
}
