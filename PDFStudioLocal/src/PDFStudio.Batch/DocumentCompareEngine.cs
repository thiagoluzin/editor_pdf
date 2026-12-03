using PDFStudio.Analysis;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using PDFStudio.OCR;
using PDFStudio.Rendering;

namespace PDFStudio.Core.Compare;

public sealed record PageDiffSummary(int? CurrentPage, int? OtherPage, IReadOnlyList<string> AddedLines,
    IReadOnlyList<string> RemovedLines, double SimilarityPercent)
{
    public PageDiffSummary(int page, IReadOnlyList<string> added, IReadOnlyList<string> removed, double similarity)
        : this(page, page, added, removed, similarity) { }

    public string? OtherChange { get; init; }
    public IReadOnlyList<ModelBounds> CurrentTextChanges { get; init; } = [];
    public IReadOnlyList<ModelBounds> OtherTextChanges { get; init; } = [];
    public IReadOnlyList<ModelBounds> CurrentRestyledText { get; init; } = [];
    public IReadOnlyList<ModelBounds> OtherRestyledText { get; init; } = [];
    public IReadOnlyList<ComparisonNote> RemovedNotes { get; init; } = [];
    public IReadOnlyList<ComparisonNote> AddedNotes { get; init; } = [];
    public bool HasChanges => OtherChange is not null || AddedLines.Count > 0 || RemovedLines.Count > 0 || RemovedNotes.Count>0 || AddedNotes.Count>0;
    public int OneBasedPageNumber => CurrentPage ?? OtherPage!.Value;
    public string PageLabel => CurrentPage == OtherPage ? $"Página {CurrentPage}" :
        $"Atual {CurrentPage?.ToString() ?? "—"} · Comparado {OtherPage?.ToString() ?? "—"}";
}

public sealed record ComparisonRanges(string Current, string Other, OcrRecognitionProfile? RecognitionLanguage = null);

public sealed record DocumentCompareReport(int LeftPageCount, int RightPageCount, int ChangedPageCount,
    string Summary, IReadOnlyList<PageDiffSummary> Pages)
{
    public ComparisonRanges? Ranges { get; init; }
}

public static class DocumentCompareEngine
{
    private sealed record Style(string Font,double Size,ModelColor Fill,ModelColor Stroke,TextRenderMode Mode,
        double LetterSpacing,double WordSpacing,double A,double B,double C,double D);
    private sealed record Line(string Text,ModelBounds Bounds,ModelPoint Anchor=default,Style? Style=null);
    public static DocumentCompareReport Compare(IReadOnlyList<PageModel> leftPages, IReadOnlyList<PageModel> rightPages)
    {
        var diffs = new List<PageDiffSummary>();
        for (var i = 0; i < Math.Max(leftPages.Count, rightPages.Count); i++)
        {
            diffs.Add(ComparePair(i < leftPages.Count ? i + 1 : null, i < rightPages.Count ? i + 1 : null,
                i < leftPages.Count ? Lines(leftPages[i]) : null, i < rightPages.Count ? Lines(rightPages[i]) : null));
        }
        return Report(leftPages.Count, rightPages.Count, diffs, "Texto idêntico nas páginas comparadas.");
    }

    private static PageDiffSummary ComparePair(int? leftNumber, int? rightNumber, List<Line>? before, List<Line>? after)
    {
        var left = before ?? [];
        var right = after ?? [];
        var removed = ExtraOccurrences(left, right);
        var added = ExtraOccurrences(right, left);
        string? other = null;
        if (before is null) other = "Página adicionada";
        else if (after is null) other = "Página removida";
        else if (added.Count == 0 && removed.Count == 0 && !left.Select(l => l.Text).SequenceEqual(right.Select(l => l.Text))) other = "Ordem do texto alterada";
        int total = left.Count + added.Count;
        double similarity = total == 0 ? 100 : Math.Round(100.0 * (left.Count - removed.Count) / total, 1);
        var oldStyles=new List<ModelBounds>();
        var newStyles=new List<ModelBounds>();
        var candidates=added.Where(l => l.Style!=null).ToLookup(l => l.Anchor);
        foreach (var group in removed.Where(l => l.Style!=null).GroupBy(l => l.Anchor))
        {
            if (group.Count()!=1) continue;
            var matches=candidates[group.Key];
            if (matches.Count()!=1) continue;
            var previous=group.First(); var next=matches.First();
            if (previous.Style==next.Style) continue;
            oldStyles.Add(previous.Bounds); newStyles.Add(next.Bounds);
        }
        return new(leftNumber, rightNumber, added.Select(l => l.Text).ToArray(), removed.Select(l => l.Text).ToArray(), similarity)
        {
            OtherChange = other, CurrentTextChanges = removed.Select(l => l.Bounds).ToArray(),
            OtherTextChanges = added.Select(l => l.Bounds).ToArray(),
            CurrentRestyledText = oldStyles, OtherRestyledText = newStyles
        };
    }

    public static DocumentCompareReport CompareRawFiles(string leftPdfPath, string rightPdfPath) => CompareRawFiles(leftPdfPath, rightPdfPath, null);

    public static DocumentCompareReport CompareRawFiles(string leftPdfPath, string rightPdfPath, ComparisonRanges? ranges,
        CancellationToken token = default, IProgress<(int Pair, int Count)>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var renderer = new PdfiumDocumentService();
        using var left = renderer.Open(leftPdfPath);
        using var right = renderer.Open(rightPdfPath);
        var aPages = SelectPages(ranges?.Current, left.PageCount);
        var bPages = SelectPages(ranges?.Other, right.PageCount);
        bool wholeFiles = aPages.Count == left.PageCount && bPages.Count == right.PageCount;
        if (wholeFiles && IdenticalFiles(leftPdfPath, rightPdfPath, token))
        {
            var same = aPages.Select(n => new PageDiffSummary(n, n, [], [], 100)).ToArray();
            return Report(left.PageCount, right.PageCount, same, "Arquivos binariamente idênticos.") with { Ranges = ranges };
        }

        token.ThrowIfCancellationRequested();
        using var recognition = ranges?.RecognitionLanguage is { } language ? PDFStudio.Batch.BatchOcr.OpenEngine(language) : null;
        using var before = ReadTextPages(leftPdfPath, left, aPages, recognition, token).GetEnumerator();
        using var after = ReadTextPages(rightPdfPath, right, bPages, recognition, token).GetEnumerator();
        var diffs = new List<PageDiffSummary>();
        int pairs = Math.Max(aPages.Count, bPages.Count);
        for (var i = 0; i < pairs; i++)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report((i + 1, pairs));
            int? ln = i < aPages.Count ? aPages[i] : null;
            int? rn = i < bPages.Count ? bPages[i] : null;
            var diff = ComparePair(ln, rn, before.MoveNext() ? before.Current : null, after.MoveNext() ? after.Current : null);
            var oldNotes=ln is int lp ? left.ReadComparisonNotes(lp-1,token) : [];
            var newNotes=rn is int rp ? right.ReadComparisonNotes(rp-1,token) : [];
            diff=diff with { RemovedNotes=UnmatchedNotes(oldNotes,newNotes), AddedNotes=UnmatchedNotes(newNotes,oldNotes) };
            diffs.Add(diff);
            if (ln is null || rn is null) continue;
            var size = left.GetPageSize(ln.Value - 1);
            if (size != right.GetPageSize(rn.Value - 1))
            {
                diffs[i] = diffs[i] with { OtherChange = "Dimensões da página alteradas" };
                continue;
            }
            if (diff.OtherChange is not null || diff.AddedLines.Count > 0 || diff.RemovedLines.Count > 0) continue;
            double longest=Math.Max(size.Width,size.Height);
            double preview=Math.Min(2,1600/longest),detail=Math.Min(1,2400/longest);
            bool Different(double scale)
            {
                using var a=left.RenderPage(ln.Value-1,scale,token);
                using var b=right.RenderPage(rn.Value-1,scale,token);
                return a.Width!=b.Width || a.Height!=b.Height || !a.GetPixelSpan().SequenceEqual(b.GetPixelSpan());
            }
            if (Different(preview) || (detail>preview && Different(detail)))
                diffs[i] = diffs[i] with { OtherChange = "Aparência da página alterada" };
        }
        token.ThrowIfCancellationRequested();
        return Report(left.PageCount, right.PageCount, diffs, wholeFiles
            ? "Os arquivos diferem em bytes. Texto e aparência coincidem na resolução comparada (possível mudança em metadados ou estrutura)."
            : "Texto e aparência coincidem nas páginas selecionadas.") with { Ranges = ranges };
    }

    private static IEnumerable<List<Line>> ReadTextPages(string path, IPdfDocument file, IReadOnlyList<int> pages,
        RapidOcrEngine? recognition, CancellationToken token)
    {
        if (recognition is null)
        {
            foreach (var page in PdfAnalyzer.ReadSelectedPages(path, pages, token)) yield return Lines(page);
            yield break;
        }
        foreach (int number in pages)
        {
            token.ThrowIfCancellationRequested();
            var size = file.GetPageSize(number - 1);
            double scale = Math.Min(300 / 72d, 6000 / Math.Max(size.Width, size.Height));
            List<Line> text;
            using (var bitmap = file.RenderPage(number - 1, scale, token))
                text = recognition.Recognize(bitmap, number - 1, ct: token).Objects.Where(o => !string.IsNullOrWhiteSpace(o.Text)).Select(o =>
                {
                    var b = o.Quad.Bounds;
                    double sx=size.Width/bitmap.Width, sy=size.Height/bitmap.Height;
                    return new Line(o.Text.Trim(),new(b.X*sx,size.Height-(b.Y+b.Height)*sy,b.Width*sx,b.Height*sy));
                }).ToList();
            yield return text;
        }
    }

    private static bool IdenticalFiles(string leftPath, string rightPath, CancellationToken token)
    {
        using var left = File.OpenRead(leftPath);
        using var right = File.OpenRead(rightPath);
        if (left.Length != right.Length) return false;
        var a = new byte[65536];
        var b = new byte[a.Length];
        while (left.Position < left.Length)
        {
            token.ThrowIfCancellationRequested();
            int size = (int)Math.Min(a.Length, left.Length - left.Position);
            left.ReadExactly(a.AsSpan(0, size));
            right.ReadExactly(b.AsSpan(0, size));
            if (!a.AsSpan(0, size).SequenceEqual(b.AsSpan(0, size))) return false;
        }
        return true;
    }

    private static IReadOnlyList<int> SelectPages(string? range, int count)
    {
        if (range is null) return Enumerable.Range(1, count).ToArray();
        var result = PageRangeParser.Parse(range, count);
        if (result.HasErrors) throw new ArgumentException(result.Errors[0].Message);
        return result.Pages;
    }

    private static List<Line> Lines(PageModel page) => page.TextObjects.Concat(page.InsertedTextObjects)
        .Where(t => !t.IsDeleted && !t.IsInvisible && !string.IsNullOrWhiteSpace(t.CurrentText))
        .Select(t =>
        {
            var m=t.TransformMatrix;
            var anchor=t.OriginalBaselineStart ?? new ModelPoint(m.E,m.F);
            string face=t.CurrentFontFamily ?? t.Font?.BaseFont ?? "";
            if (t.Font?.SubsetPrefix is { Length:>0 } prefix && face.StartsWith(prefix,StringComparison.Ordinal))
                face=face[prefix.Length..].TrimStart('+');
            return new Line(t.CurrentText.Trim(),t.BoundingBox,new(Math.Round(anchor.X,2),Math.Round(anchor.Y,2)),
                new(face,t.CurrentFontSize??t.FontSize,t.CurrentFillColor??t.FillColor,t.StrokeColor,t.TextRenderMode,
                    t.LetterSpacing,t.WordSpacing,m.A,m.B,m.C,m.D));
        }).ToList();

    private static List<Line> ExtraOccurrences(List<Line> lines, List<Line> reference)
    {
        var exact = reference.CountBy(s => (s.Text,s.Bounds)).ToDictionary();
        var unmatched = new List<Line>();
        foreach (var line in lines)
        {
            var key=(line.Text,line.Bounds);
            if (exact.TryGetValue(key,out int count) && count>0) exact[key]=count-1;
            else unmatched.Add(line);
        }
        var counts = exact.Where(p => p.Value>0).GroupBy(p => p.Key.Text).ToDictionary(g => g.Key,g => g.Sum(p => p.Value));
        return unmatched.Where(l =>
        {
            if (counts.GetValueOrDefault(l.Text)==0) return true;
            counts[l.Text]--;
            return false;
        }).ToList();
    }

    private static List<ComparisonNote> UnmatchedNotes(IReadOnlyList<ComparisonNote> source,IReadOnlyList<ComparisonNote> reference)
    {
        var expected=reference.CountBy(n => n).ToDictionary();
        var changes=new List<ComparisonNote>();
        foreach (var note in source)
        {
            if (expected.TryGetValue(note,out int count) && count>0) expected[note]=count-1;
            else changes.Add(note);
        }
        return changes;
    }

    private static DocumentCompareReport Report(int left, int right, IReadOnlyList<PageDiffSummary> pages, string unchanged)
    {
        var changed = pages.Where(p => p.HasChanges).ToArray();
        string Describe(PageDiffSummary page)
        {
            var removed=page.RemovedLines.Concat(page.RemovedNotes.Select(n=>n.Description)).Select(l=>"− "+l);
            var added=page.AddedLines.Concat(page.AddedNotes.Select(n=>n.Description)).Select(l=>"+ "+l);
            return page.PageLabel+" — "+string.Join(" / ",new[]{page.OtherChange}.OfType<string>().Concat(removed).Concat(added));
        }
        var summary = changed.Length == 0 ? unchanged : string.Join(Environment.NewLine, changed.Select(Describe));
        return new DocumentCompareReport(left, right, changed.Length, summary, pages);
    }
}
