using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Annotations;

/// <summary>Strokes touched by a circular eraser travelling between successive pointer samples.</summary>
public sealed class InkEraseGesture
{
    private sealed record Stroke(PdfAnnotationItem Owner, IReadOnlyList<ModelPoint> Points, ModelBounds Bounds);
    private readonly Stroke[] _strokes;
    private readonly HashSet<IReadOnlyList<ModelPoint>> _touched = [];
    private ModelPoint _previous;
    public PageModel Page { get; }
    public IEnumerable<IReadOnlyList<ModelPoint>> Touched => _touched;

    public InkEraseGesture(PageModel page, ModelPoint start)
    {
        Page = page;
        _previous = start;
        _strokes = page.ExistingComments.Concat(page.Annotations)
            .Where(a => a.Kind == PdfAnnotationKind.FreehandInk && !a.Removed && !a.IsLocked && !a.IsContentLocked && !a.HiddenInViewer)
            .SelectMany(a => a.InkStrokes.Where(s => s.Count > 0)
                .Select(s => new Stroke(a, s, ModelBounds.FromPoints(s.Select(p => (p.X, p.Y)))))).ToArray();
    }

    public bool Sweep(ModelPoint end, double radius)
    {
        var start = _previous;
        _previous = end;
        bool changed = false;
        foreach (var stroke in _strokes)
        {
            var reach = radius + stroke.Owner.InkWidth / 2;
            var b = stroke.Bounds;
            if (_touched.Contains(stroke.Points) || Math.Min(start.X,end.X) > b.Right + reach || Math.Max(start.X,end.X) < b.Left - reach ||
                Math.Min(start.Y,end.Y) > b.Top + reach || Math.Max(start.Y,end.Y) < b.Bottom - reach) continue;
            var first = stroke.Points[0];
            foreach (var next in stroke.Points)
            {
                if (Touch(start,end,first,next,reach * reach))
                {
                    _touched.Add(stroke.Points);
                    changed = true;
                    break;
                }
                first = next;
            }
        }
        return changed;
    }

    private static bool Touch(ModelPoint a, ModelPoint b, ModelPoint c, ModelPoint d, double radiusSquared)
    {
        static double Side(ModelPoint p, ModelPoint q, ModelPoint r) => (q.X-p.X)*(r.Y-p.Y) - (q.Y-p.Y)*(r.X-p.X);
        static double DistanceSquared(ModelPoint p, ModelPoint q, ModelPoint end)
        {
            double dx = end.X-q.X, dy = end.Y-q.Y;
            double length = dx*dx + dy*dy;
            var t = length == 0 ? 0 : Math.Clamp(((p.X-q.X)*dx + (p.Y-q.Y)*dy)/length,0,1);
            double x = p.X-q.X-t*dx, y = p.Y-q.Y-t*dy;
            return x*x + y*y;
        }
        if (Side(a,b,c)*Side(a,b,d) < 0 && Side(c,d,a)*Side(c,d,b) < 0) return true;
        return DistanceSquared(a,c,d) <= radiusSquared || DistanceSquared(b,c,d) <= radiusSquared ||
               DistanceSquared(c,a,b) <= radiusSquared || DistanceSquared(d,a,b) <= radiusSquared;
    }

    public IEnumerable<(PdfAnnotationItem Item, IReadOnlyList<IReadOnlyList<ModelPoint>> Remaining)> Changes() =>
        _strokes.Where(s => _touched.Contains(s.Points)).Select(s => s.Owner).Distinct()
            .Select(a => (a, (IReadOnlyList<IReadOnlyList<ModelPoint>>)a.InkStrokes.Where(s => !_touched.Contains(s)).ToArray()));
}
