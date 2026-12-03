using System.Text;
using PDFStudio.Core.Annotations;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Operations.PathConstruction;
using UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState;
using UglyToad.PdfPig.Parser;

namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    // A custom appearance can use different brushes for individual strokes. Reuse its actual paint
    // wherever the surviving strokes can be isolated without including deleted ink.
    private static int? ClipInkAppearance(PdfAnnotationItem item, string dictionary, ModelBounds bounds, ModelMatrix frame,
        PatchSource source, IReadOnlyDictionary<int, (long offset, int gen)> map, FontPlanSet changes,
        ObjectNumberAllocator allocator, List<AppendedObject> appended)
    {
        var ap = AppearanceEntry(dictionary, "AP", source, map, changes);
        if (ap == null) return null;
        var number = ReferenceAtKey(ap, "N");
        if (!map.TryGetValue(number, out var entry) || PendingDictionary(source, map, changes, number) is not { } stream ||
            ReadBoxEntry(source, map, stream, "BBox") is not { } originalBox ||
            ReadBoxEntry(source, map, dictionary, "Rect") is not { } originalRect) return null;
        var matrix = ReadNumericArray(source, map, stream, "Matrix") switch
        {
            null => ModelMatrix.Identity,
            [var a,var b,var c,var d,var e,var f] => new ModelMatrix(a,b,c,d,e,f),
            _ => default
        };
        var transformed = matrix.TransformBounds(originalBox);
        if (transformed.IsEmpty || originalRect.IsEmpty) return null;
        var kept = item.InkStrokes.ToHashSet();
        ModelBounds Box(IReadOnlyList<ModelPoint> stroke) => frame.TransformBounds(PdfAnnotationEngine.InkBounds([stroke], item.InkWidth));
        var erased = item.SavedInk.Where(s => !kept.Contains(s)).Select(Box).ToArray();
        var clips = kept.Select(Box).ToArray();
        double sx = originalRect.Width / transformed.Width, sy = originalRect.Height / transformed.Height;
        var toPage = new ModelMatrix(sx,0,0,sy,originalRect.Left - sx * transformed.Left, originalRect.Bottom - sy * transformed.Bottom);
        string resource = $"{number} {entry.gen} R";
        if (clips.Any(clip => erased.Any(clip.IntersectsWith)))
        {
            if (!frame.TryInvert(out var toDisplay)) return null;
            var filtered = RetainInkPaths(ReadDecodedStream(source, number, entry), matrix.Multiply(toPage).Multiply(toDisplay), item);
            if (filtered == null) return null;
            int replacement = allocator.Next();
            var uncompressed = PdfDictionaryText.RemoveEntry(PdfDictionaryText.RemoveEntry(stream,"Filter"),"DecodeParms");
            appended.Add(new(replacement,BuildStreamObject(replacement, SetDictEntryValue(uncompressed,"Length",LengthPlaceholder),filtered)));
            resource = $"{replacement} 0 R";
        }
        var paint = new StringBuilder("q\n");
        foreach (var clip in clips)
            paint.AppendLine($"{Num(clip.Left)} {Num(clip.Bottom)} {Num(clip.Width)} {Num(clip.Height)} re");
        paint.AppendLine($"W n {Num(sx)} 0 0 {Num(sy)} {Num(toPage.E)} {Num(toPage.F)} cm /Original Do Q");
        int face = allocator.Next();
        var dict = $"<< /Type /XObject /Subtype /Form /BBox [{Num(bounds.Left)} {Num(bounds.Bottom)} {Num(bounds.Right)} {Num(bounds.Top)}] " +
            $"/Resources << /XObject << /Original {resource} >> >> /Length {LengthPlaceholder} >>";
        appended.Add(new(face, BuildStreamObject(face, dict, Encoding.ASCII.GetBytes(paint.ToString()))));
        return face;
    }

    private static byte[]? RetainInkPaths(byte[] operators, ModelMatrix transform, PdfAnnotationItem item)
    {
        var paths = item.SavedInk.ToHashSet();
        var kept = item.InkStrokes.ToHashSet();
        var stack = new Stack<ModelMatrix>();
        var points = new List<ModelPoint>();
        using var output = new MemoryStream();
        using var input = new MemoryInputBytes(operators);
        var parser = new PageContentParser(ReflectionGraphicsStateOperationFactory.Instance, new StackDepthGuard(256), true);
        foreach (var op in parser.Parse(0, input, new ParsingOptions().Logger))
        {
            switch (op)
            {
                case BeginNewSubpath move when points.Count == 0: Point(move.X,move.Y); break;
                case AppendStraightLineSegment line when points.Count > 0: Point(line.X,line.Y); break;
                case ModifyCurrentTransformationMatrix cm:
                    var v = cm.Value;
                    transform = new ModelMatrix(v[0],v[1],v[2],v[3],v[4],v[5]).Multiply(transform);
                    break;
                default:
                    switch (op.Operator)
                    {
                        case "q": stack.Push(transform); break;
                        case "Q" when stack.Count > 0: transform = stack.Pop(); break;
                        case "S":
                            var matches = paths.Where(s => s.Count == points.Count && s.Zip(points).All(p =>
                                Math.Abs(p.First.X - p.Second.X) < .01 && Math.Abs(p.First.Y - p.Second.Y) < .01)).Take(2).ToArray();
                            if (matches.Length != 1) return null;
                            points.Clear();
                            paths.Remove(matches[0]);
                            if (!kept.Contains(matches[0])) { output.Write("n\n"u8); continue; }
                            break;
                        case "w" or "J" or "j" or "M" or "d" or "G" or "g" or "RG" or "rg" or "K" or "k" or "gs"
                            or "CS" or "cs" or "SC" or "sc" or "SCN" or "scn" or "ri" or "i": break;
                        default: return null;
                    }
                    break;
            }
            op.Write(output);
        }
        return points.Count == 0 && paths.Count == 0 && stack.Count == 0 ? output.ToArray() : null;

        void Point(double x, double y)
        {
            var p = transform.Transform(x,y);
            points.Add(new(p.X,p.Y));
        }
    }
}
