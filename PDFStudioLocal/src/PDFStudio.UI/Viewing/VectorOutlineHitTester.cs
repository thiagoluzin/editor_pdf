using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public static class VectorOutlineHitTester
{
    private static readonly ConditionalWeakTable<VectorOutline, Geometry> Shapes = new();

    public static bool Contains(VectorPath path, ModelPoint point, double tolerance)
    {
        if (path.Appearance.Deleted || path.Outline is not { } outline) return false;
        var box = path.EditedBounds;
        double sx = path.Appearance.ScaleX, sy = path.Appearance.ScaleY;
        double width = Math.Max(0.1, path.LineWidth);
        double margin = tolerance + (path.IsStroked ? width * Math.Max(sx, sy) * 5 : 0);
        if (point.X < box.Left - margin || point.X > box.Right + margin ||
            point.Y < box.Bottom - margin || point.Y > box.Top + margin) return false;

        // Undo the pending edit, then convert displayed PDF points to the SVG coordinate system.
        var local = new Point((point.X - box.Left) / sx + path.BoundingBox.Left - outline.Origin.X,
            outline.Origin.Y - path.BoundingBox.Bottom - (point.Y - box.Bottom) / sy);
        var geometry = Shapes.GetValue(outline, static data =>
        {
            var shape = Geometry.Parse((data.EvenOdd ? "F0 " : "F1 ") + data.SvgPath);
            shape.Freeze();
            return shape;
        });
        if (path.IsFilled && geometry.FillContains(local)) return true;
        if (!path.IsStroked) return false;
        var cap = outline.LineCap switch { 1 => PenLineCap.Round, 2 => PenLineCap.Square, _ => PenLineCap.Flat };
        var pen = new Pen(Brushes.Black, width)
        {
            StartLineCap = cap, EndLineCap = cap, DashCap = cap,
            LineJoin = outline.LineJoin switch { 1 => PenLineJoin.Round, 2 => PenLineJoin.Bevel, _ => PenLineJoin.Miter }
        };
        if (outline.DashArray.Count > 0 && outline.DashArray.Any(d => d > 0))
            pen.DashStyle = new DashStyle(outline.DashArray.Select(d => d / width), outline.DashPhase / width);
        return geometry.StrokeContains(pen, local) || tolerance > 0 &&
            geometry.StrokeContainsWithDetail(pen, new EllipseGeometry(local, tolerance / sx, tolerance / sy)) != IntersectionDetail.Empty;
    }
}
