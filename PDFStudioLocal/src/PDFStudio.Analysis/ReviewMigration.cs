using PDFStudio.Security;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;

namespace PDFStudio.Analysis;

public sealed record CommentPageMatch(int SourcePage, int Comments, string Excerpt, int? SuggestedPage);
public sealed record CommentDestination(int Page, ModelPoint? Offset = null);
public sealed record MigratedComments(int Added, int Existing, int WithoutTextAnchor);

public sealed partial class ReviewMigration
{
    private sealed record Word(string Text, double X, double Y);
    private sealed record Comment(string Id, JsonObject Dictionary, int Page);
    private sealed record PageInfo(ModelBounds Crop, int Rotation, Word[] Words, HashSet<string> Vocabulary, List<Comment> Comments);
    private readonly QpdfInventory _source, _target;
    private readonly PageInfo[] _before, _after;
    public IReadOnlyList<CommentPageMatch> Pages { get; }
    public int TargetPageCount => _after.Length;
    public string PreviousFile => _source.Path;
    public string RevisedFile => _target.Path;
    public string TargetExcerpt(int page) => string.Join(" ", _after[page-1].Words.Take(10).Select(w => w.Text));
    public ModelPoint PagePoint(bool previous, int page, double left, double top)
    {
        var info = (previous ? _before : _after)[page-1];
        var sideways = info.Rotation is 90 or 270;
        var (x,y) = ModelMatrix.DisplayToPage(info.Crop,info.Rotation).Transform(
            left * (sideways ? info.Crop.Height : info.Crop.Width), (1-top) * (sideways ? info.Crop.Width : info.Crop.Height));
        return new(x,y);
    }

    public ReviewMigration(string previous, string revised, CancellationToken token)
    {
        _source = QpdfInventory.Read(previous, token);
        _target = QpdfInventory.Read(revised, token);
        _before = ReadPages(_source, token);
        _after = ReadPages(_target, token);
        Pages = _before.Select((p,i) => (p,i)).Where(pair => pair.p.Comments.Any(c => !Popup(c)))
            .Select(pair => new CommentPageMatch(pair.i + 1, pair.p.Comments.Count(c => !Popup(c)),
                string.Join(" ", pair.p.Words.Take(12).Select(w => w.Text)), Suggest(pair.p))).ToArray();
    }

    private static bool Popup(Comment c) => (string?)c.Dictionary["/Subtype"] == "/Popup";
    private static bool IsComment(string? type) => type is "/Text" or "/FreeText" or "/Line" or "/Square" or "/Circle" or "/Polygon"
        or "/PolyLine" or "/Highlight" or "/Underline" or "/Squiggly" or "/StrikeOut" or "/Stamp" or "/Caret"
        or "/Ink" or "/FileAttachment" or "/Sound" or "/Popup";

    private static PageInfo[] ReadPages(QpdfInventory inventory, CancellationToken token)
    {
        using var pdf = PdfDocument.Open(inventory.Path, PdfReadOptions.Create());
        var pages = new PageInfo[inventory.Pages.Length];
        for (int i = 0; i < pages.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var page = pdf.GetPage(i + 1);
            var frame = PdfPageDisplayFrame.Read(pdf, page);
            var matrix = frame.FromExtractor.Multiply(ModelMatrix.DisplayToPage(frame.Crop, frame.Rotation));
            var words = page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text)).Select(w =>
            {
                var center = w.BoundingBox.Centroid;
                var (x,y) = matrix.Transform(center.X, center.Y);
                return new Word(w.Text.Trim(), x,y);
            }).ToArray();
            var comments = new List<Comment>();
            if (inventory.Resolve(inventory.Dictionary(inventory.Pages[i])["/Annots"]) is JsonArray annots)
                for (int j = 0; j < annots.Count; j++)
                    if (inventory.Resolve(annots[j]) is JsonObject d && IsComment((string?)d["/Subtype"]))
                        comments.Add(new(QpdfInventory.Reference(annots[j]) ?? $"@{i+1}.{j}", d, i+1));
            pages[i] = new(frame.Crop, frame.Rotation, words, words.Select(w => w.Text).ToHashSet(StringComparer.OrdinalIgnoreCase), comments);
        }
        return pages;
    }

    private int? Suggest(PageInfo source)
    {
        if (source.Words.Length == 0) return null;
        var ranked = _after.Select((p,i) =>
        {
            double score = source.Words.Length == p.Words.Length &&
                source.Words.Select(w => w.Text).SequenceEqual(p.Words.Select(w => w.Text), StringComparer.OrdinalIgnoreCase)
                ? 1 : (double)source.Vocabulary.Count(p.Vocabulary.Contains) / Math.Max(1, Math.Max(p.Vocabulary.Count, source.Vocabulary.Count));
            return (Page: i+1, Score: score);
        }).OrderByDescending(m => m.Score).Take(2).ToArray();
        return ranked.Length > 0 && ranked[0].Score >= .65 && (ranked.Length == 1 || ranked[0].Score - ranked[1].Score >= .12)
            ? ranked[0].Page : null;
    }

    private (double X, double Y, bool Anchored) Displacement(Comment comment, int targetPage)
    {
        var from = _before[comment.Page-1];
        var to = _after[targetPage-1];
        if (_source.Resolve(comment.Dictionary["/Rect"]) is not JsonArray { Count: 4 } rect)
            throw new InvalidDataException($"Comentário sem retângulo na página {comment.Page}.");
        double x = ((double)rect[0]! + (double)rect[2]!)/2, y = ((double)rect[1]! + (double)rect[3]!)/2;
        // Use the text under the markup; surrounding words distinguish repeated terms.
        var nearby = from.Words.Select((w,i) => (w,i,Dist: Math.Pow(w.X-x,2)+Math.Pow(w.Y-y,2)))
            .Where(v => v.Dist <= 60*60).OrderBy(v => v.Dist).Take(8);
        foreach (var (w,i,_) in nearby)
        {
            bool Same(int a, int b) => a >= 0 && b >= 0 && a < from.Words.Length && b < to.Words.Length &&
                string.Equals(from.Words[a].Text, to.Words[b].Text, StringComparison.OrdinalIgnoreCase);
            var matches = Enumerable.Range(0,to.Words.Length).Where(j => Same(i,j))
                .Select(j => (j, Score: new[]{-2,-1,1,2}.Count(k => Same(i+k,j+k))))
                .OrderByDescending(m => m.Score).Take(2).ToArray();
            if (matches.Length > 0 && (matches.Length == 1 || matches[0].Score > matches[1].Score))
            {
                var hit = to.Words[matches[0].j];
                return (hit.X-w.X, hit.Y-w.Y, true);
            }
        }
        return (to.Crop.Left + (x-from.Crop.Left)*to.Crop.Width/from.Crop.Width-x,
            to.Crop.Bottom + (y-from.Crop.Bottom)*to.Crop.Height/from.Crop.Height-y, false);
    }
}
