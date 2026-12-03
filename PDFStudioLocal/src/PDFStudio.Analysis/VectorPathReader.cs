using PDFStudio.DocumentModel;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

internal sealed class VectorPathReader
{
    private readonly List<PdfSubpath> _parts = [];
    private long _start = -1;
    private bool _interrupted;
    private (double X, double Y) _cursor, _origin;
    private ModelBounds? _rectangle;
    private ModelMatrix _rectangleToPage;

    public bool CoversPage(ModelBounds media)
    {
        // A rectangle only restricts the printable area if a page corner falls outside it.
        // Test in its own coordinate system, including skewed and rotated transforms.
        if (_interrupted || _parts.Count != 1 || _rectangle is not { } rectangle || media.IsEmpty ||
            !_rectangleToPage.TryInvert(out var inverse)) return false;
        var local = inverse.TransformBounds(media);
        return rectangle.Contains(local.Left, local.Bottom) && rectangle.Contains(local.Right, local.Top);
    }

    public void BreakSequence() { if (_start >= 0) _interrupted = true; }

    public void Read(string op, List<IToken> operands, OperatorRange range, ModelMatrix ctm, bool clipped, string streamId,
        List<FormInvocation> forms, List<VectorPaintSource> sites)
    {
        if (op is "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n")
        {
            try
            {
                if (_parts.Count == 0 || _interrupted || op == "n" || operands.Count != 0) return;
                if (PdfSubpath.GetBoundingRectangle(_parts) is not { } box) return;
                sites.Add(new(streamId, new OperatorRange(_start, range.End), ctm,
                    ModelBounds.FromEdges(box.Left, box.Bottom, box.Right, box.Top),
                    op is not ("S" or "s"), op is not ("f" or "F" or "f*"), clipped, forms.ToArray())
                {
                    IsAxisAlignedRectangle = _rectangle.HasValue && _parts.Count == 1 &&
                        ((_rectangleToPage.B == 0 && _rectangleToPage.C == 0) || (_rectangleToPage.A == 0 && _rectangleToPage.D == 0))
                });
            }
            finally { _parts.Clear(); _start = -1; _interrupted = false; _rectangle = null; }
            return;
        }
        int expected = op switch { "m" or "l" => 2, "re" or "v" or "y" => 4, "c" => 6, "h" => 0, _ => -1 };
        if (expected < 0) { BreakSequence(); return; }
        if (_start < 0) _start = range.Start;
        if (_interrupted || expected != operands.Count || operands.Any(t => t is not NumericToken) ||
            _parts.Count == 0 && op is not ("m" or "re"))
        {
            _interrupted = true;
            return;
        }
        double N(int i) => ((NumericToken)operands[i]).Data;
        (double X, double Y) Point(int i) => ctm.Transform(N(i), N(i + 1));
        if (op != "h") _rectangle = null;
        if (op is "m" or "re")
        {
            var part = new PdfSubpath();
            _parts.Add(part);
            _origin = _cursor = Point(0);
            part.MoveTo(_origin.X, _origin.Y);
            if (op == "re")
            {
                var right = N(0) + N(2);
                var top = N(1) + N(3);
                _rectangle = ModelBounds.FromEdges(N(0), N(1), right, top);
                _rectangleToPage = ctm;
                foreach (var p in new[] { ctm.Transform(right,N(1)), ctm.Transform(right,top), ctm.Transform(N(0),top) })
                    part.LineTo(p.X, p.Y);
                part.CloseSubpath();
            }
            return;
        }
        var current = _parts[^1];
        if (op == "h") { current.CloseSubpath(); _cursor = _origin; return; }
        var end = Point(expected - 2);
        if (op == "l") current.LineTo(end.X, end.Y);
        else
        {
            var a = op == "v" ? _cursor : Point(0);
            var b = op == "y" ? end : Point(op == "v" ? 0 : 2);
            current.BezierCurveTo(a.X, a.Y, b.X, b.Y, end.X, end.Y);
        }
        _cursor = end;
    }
}
