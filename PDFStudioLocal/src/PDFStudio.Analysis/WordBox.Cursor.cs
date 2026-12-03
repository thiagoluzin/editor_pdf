using System.Globalization;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

public readonly record struct WordSlice(string Original, int Start, int End);

public readonly partial record struct WordBox
{
    public (ModelPoint Top, ModelPoint Bottom) CursorEdge(int offset)
    {
        var quad = OrientedBounds ?? new ModelQuad(new(Bounds.Left,Bounds.Bottom),new(Bounds.Right,Bounds.Bottom),
            new(Bounds.Right,Bounds.Top),new(Bounds.Left,Bounds.Top));
        double fraction = CharacterPositions is { } positions ? positions[offset] : offset / (double)Math.Max(1,Text.Length);
        return (At(quad.P0,quad.P1),At(quad.P3,quad.P2));
        ModelPoint At(ModelPoint a,ModelPoint b) => new(a.X + (b.X-a.X)*fraction,a.Y + (b.Y-a.Y)*fraction);
    }

    public int NearestBoundary(PdfPoint p)
    {
        int best = 0;
        double distance = double.PositiveInfinity;
        foreach (int offset in StringInfo.ParseCombiningCharacters(Text).Append(Text.Length))
        {
            var (a,b) = CursorEdge(offset);
            double dx = p.X - (a.X+b.X)/2, dy = p.Y - (a.Y+b.Y)/2;
            if (dx*dx+dy*dy < distance) { distance = dx*dx+dy*dy; best = offset; }
        }
        return best;
    }

    public WordBox Slice(WordSlice slice)
    {
        if (slice.Original != Text || slice.Start < 0 || slice.End > Text.Length || slice.End < slice.Start)
            throw new InvalidOperationException("A seleção mudou. Selecione o texto novamente.");
        if (slice.Start == 0 && slice.End == Text.Length) return this;
        var a = CursorEdge(slice.Start);
        var b = CursorEdge(slice.End);
        var quad = new ModelQuad(a.Top,b.Top,b.Bottom,a.Bottom);
        var box = quad.Bounds;
        List<StyledWordRun>? runs = null;
        if (Runs != null)
        {
            runs = [];
            int at = 0;
            foreach (var run in Runs)
            {
                int from = Math.Max(at,slice.Start), to = Math.Min(at + run.Text.Length,slice.End);
                if (to > from) runs.Add(new(run.Text.Substring(from-at,to-from),run.Style));
                at += run.Text.Length;
            }
        }
        return new(Text[slice.Start..slice.End],new(box.Left,box.Bottom,box.Width,box.Height))
            { OrientedBounds = quad, Runs = runs };
    }
}
