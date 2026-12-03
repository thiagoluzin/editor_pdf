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
    public static IReadOnlyList<ParagraphBlock> GroupPageParagraphs(PageModel page) => GroupPageParagraphs(page, null);

    private static IReadOnlyList<ParagraphBlock> GroupPageParagraphs(PageModel page, WritingAxes? axes)
    {
        ArgumentNullException.ThrowIfNull(page);

        var candidates = page.TextObjects
            .Concat(page.InsertedTextObjects)
            .Where(t => !t.IsDeleted && !string.IsNullOrWhiteSpace(t.CurrentText))
            .Where(t => axes is null || axes.Value.IsParallel(t))
            .Select(t => (Text: t, Bounds: axes?.Bounds(t) ?? ReadingBounds(t.BoundingBox, page.Rotation)))
            .OrderByDescending(t => t.Bounds.Top)
            .ThenBy(t => t.Bounds.Left)
            .ToList();

        if (candidates.Count == 0)
        {
            return Array.Empty<ParagraphBlock>();
        }

        var clusters = new List<List<(TextObject Text, ModelBounds Bounds)>>();
        foreach (var candidate in candidates)
        {
            List<(TextObject Text, ModelBounds Bounds)>? matched = null;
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
            var lines = clusters[i].Select(t => t.Text).ToArray();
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

    public static IReadOnlyList<IReadOnlyList<TextObject>> EditingRows(PageModel page, TextObject selected)
    {
        var first = FindMixedStyleLine(page, selected, includeUniformStyle: true)?[0] ?? selected;
        var block = GroupPageParagraphs(page, WritingAxes.For(page, first)).FirstOrDefault(b => b.Lines.Contains(first));
        var rows = new List<IReadOnlyList<TextObject>>();
        var seen = new HashSet<TextObject>();
        foreach (var line in block?.Lines ?? [first])
        {
            if (seen.Contains(line) || !line.FormPath.SequenceEqual(first.FormPath)) continue;
            var runs = FindMixedStyleLine(page, line, includeUniformStyle: true) ?? [line];
            rows.Add(runs);
            seen.UnionWith(runs);
        }
        return rows;
    }

    public static IReadOnlyList<TextObject>? FindMixedStyleLine(PageModel page, TextObject selected, bool includeUniformStyle = false)
    {
        // Text state carries the baseline even for a glyph with no ink (e.g. a space).
        // Stay in the same content stream and stop at a column gutter.
        static bool EditableRun(TextObject t) => t.IsNativelyEditable && t.IsReliable && !t.IsDeleted && !t.IsInvisible &&
            t.WritingMode == WritingMode.Horizontal &&
            !t.CurrentText.Contains('\n') && !t.CurrentText.Contains('\r');
        if (!EditableRun(selected) || WritingAxes.For(page, selected) is not { } axes) return null;
        var baseline = axes.Baseline(selected);
        var candidates = page.TextObjects.Where(t => t.SourceStreamId == selected.SourceStreamId && t.FormPath.SequenceEqual(selected.FormPath) &&
            axes.IsParallel(t) && Math.Abs(axes.Baseline(t) - baseline) <= 0.6)
            .OrderBy(t => t.OriginalBaselineStart is { } start ? axes.Along(start, t.MoveOffset) : axes.Bounds(t).Left).ToList();
        var first = candidates.IndexOf(selected);
        if (first < 0) return null;
        var last = first;
        bool Adjacent(TextObject a, TextObject b)
        {
            var size = Math.Min(EffectiveFontSize(a), EffectiveFontSize(b));
            var gap = a.OriginalBaselineEnd is { } end && b.OriginalBaselineStart is { } start
                ? axes.Along(start, b.MoveOffset) - axes.Along(end, a.MoveOffset)
                : axes.Bounds(b).Left - axes.Bounds(a).Right;
            return EditableRun(a) && EditableRun(b) && gap >= -0.15 * size && gap <= 0.6 * size;
        }
        while (first > 0 && Adjacent(candidates[first - 1], candidates[first])) first--;
        while (last + 1 < candidates.Count && Adjacent(candidates[last], candidates[last + 1])) last++;
        if (last == first) return null;
        var runs = candidates.GetRange(first, last - first + 1);
        return includeUniformStyle || runs.Any(t => t.ResourceName != selected.ResourceName ||
            EffectiveFontSize(t) != EffectiveFontSize(selected) || t.FillColor != selected.FillColor) ? runs : null;
    }

    // Baselines are stored in PDF user space. Ink and drag offsets are in display space.
    private readonly record struct WritingAxes(double X, double Y, ModelMatrix DisplayToLine)
    {
        public static WritingAxes? For(PageModel page, TextObject text)
        {
            var m = text.TransformMatrix;
            var length = Math.Sqrt(m.A * m.A + m.B * m.B);
            if (text.WritingMode != WritingMode.Horizontal || length < 1e-8 || m.A * m.D <= m.B * m.C) return null;
            double x = m.A / length, y = m.B / length;
            return new(x, y, page.DisplayToPage.Multiply(new ModelMatrix(x, -y, y, x, 0, 0)));
        }

        public bool IsParallel(TextObject text)
        {
            var m = text.TransformMatrix;
            double advance = X * m.A + Y * m.B;
            return text.WritingMode == WritingMode.Horizontal && advance > 0 && m.A * m.D > m.B * m.C &&
                Math.Abs(X * m.B - Y * m.A) <= .001 * advance;
        }

        public double Baseline(TextObject text) => X * text.TransformMatrix.F - Y * text.TransformMatrix.E +
            DisplayToLine.B * text.MoveOffset.X + DisplayToLine.D * text.MoveOffset.Y;

        public double Along(ModelPoint point, ModelPoint offset) =>
            DisplayToLine.A * (point.X + offset.X) + DisplayToLine.C * (point.Y + offset.Y) + DisplayToLine.E;

        public ModelBounds Bounds(TextObject text)
        {
            var m = DisplayToLine;
            if (m.B == 0 && m.C == 0 || m.A == 0 && m.D == 0) return m.TransformBounds(text.BoundingBox);
            var q = text.Quad;
            if (q.IsDegenerate) return m.TransformBounds(text.BoundingBox);
            return ModelBounds.FromPoints([m.Transform(q.P0.X, q.P0.Y), m.Transform(q.P1.X, q.P1.Y),
                m.Transform(q.P2.X, q.P2.Y), m.Transform(q.P3.X, q.P3.Y)]);
        }
    }

    // Only distances and ordering matter here; neither needs the page-origin translation.
    private static ModelBounds ReadingBounds(ModelBounds b, int rotation) => rotation switch
    {
        90 => new(-b.Top, b.Left, b.Height, b.Width),
        180 => new(-b.Right, -b.Top, b.Width, b.Height),
        270 => new(b.Bottom, -b.Right, b.Height, b.Width),
        _ => b
    };

    private static bool AreAdjacentLines((TextObject Text, ModelBounds Bounds) upper, (TextObject Text, ModelBounds Bounds) lower)
    {
        var sizeA = EffectiveFontSize(upper.Text);
        var sizeB = EffectiveFontSize(lower.Text);
        var maxSize = Math.Max(1.0, Math.Max(sizeA, sizeB));

        if (Math.Abs(sizeA - sizeB) > 1.5)
        {
            return false;
        }

        var first = upper.Bounds;
        var second = lower.Bounds;
        var gap = first.Bottom - second.Top;
        if (gap < -0.35 * maxSize || gap > 1.85 * maxSize)
        {
            return false;
        }

        var overlapLeft = Math.Max(first.Left, second.Left);
        var overlapRight = Math.Min(first.Right, second.Right);
        var overlapWidth = Math.Max(0.0, overlapRight - overlapLeft);
        var indent = 2.5 * maxSize;
        // For short cells the normal paragraph indentation can span an entire column.
        if (overlapWidth == 0 && Math.Max(first.Width, second.Width) <= indent) return false;
        if (Math.Abs(first.Left - second.Left) <= indent) return true;
        var minWidth = Math.Max(1.0, Math.Min(first.Width, second.Width));
        return (overlapWidth / minWidth) >= 0.50;
    }

    private static double EffectiveFontSize(TextObject obj) =>
        Math.Max(1.0, obj.CurrentFontSize ?? obj.FontSize);
}
