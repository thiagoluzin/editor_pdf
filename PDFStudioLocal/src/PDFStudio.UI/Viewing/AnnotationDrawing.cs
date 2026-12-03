using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

internal static class AnnotationDrawing
{
    internal static FormattedText FreeTextLayout(string value, double size, double boxWidth, Brush color)
    {
        return new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Arial"), size, color, 1)
        {
            MaxTextWidth = Math.Max(1, boxWidth - 4),
            LineHeight = size * 1.18
        };
    }

    internal static DrawingImage Draw(PageModel page,PdfAnnotationItem item)
    {
        var drawing=new DrawingGroup();
        using (var context=drawing.Open())
        {
            var paper=new Rect(0,0,page.WidthPt,page.HeightPt);
            context.DrawRectangle(Brushes.Transparent,null,paper);
            context.PushClip(new RectangleGeometry(paper));
            Point ToScreen(ModelPoint p)=>new(p.X,page.HeightPt-p.Y);
            var b=item.Bounds;
            var rect=new Rect(b.Left,page.HeightPt-b.Top,b.Width,b.Height);
            var color=new SolidColorBrush(Color.FromArgb(item.Color.A,item.Color.R,item.Color.G,item.Color.B));
            context.PushOpacity(Math.Clamp(item.Opacity,0,1));
            switch(item.Kind)
            {
                case PdfAnnotationKind.Highlight:
                case PdfAnnotationKind.Underline:
                case PdfAnnotationKind.StrikeOut:
                    foreach(var q in item.MarkupQuads.Count>0 ? item.MarkupQuads : [ModelQuad.FromBoundsTopLeft(b)])
                    {
                        if(item.Kind==PdfAnnotationKind.Highlight)
                        {
                            var path=new StreamGeometry();
                            using(var g=path.Open())
                            {
                                g.BeginFigure(ToScreen(q.P0),true,true);
                                g.PolyLineTo([ToScreen(q.P1),ToScreen(q.P2),ToScreen(q.P3)],true,false);
                            }
                            context.DrawGeometry(color,null,path);
                        }
                        else
                        {
                            double t=item.Kind==PdfAnnotationKind.Underline ? .1 : .5;
                            Point At(ModelPoint low,ModelPoint high)=>ToScreen(new(low.X+(high.X-low.X)*t,low.Y+(high.Y-low.Y)*t));
                            context.DrawLine(new Pen(color,1.4),At(q.P3,q.P0),At(q.P2,q.P1));
                        }
                    }
                    break;
                case PdfAnnotationKind.FreehandInk:
                    var pen=new Pen(color,item.InkWidth) { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round };
                    foreach(var stroke in item.InkStrokes.Where(s=>s.Count!=0))
                    {
                        var path=new StreamGeometry();
                        using(var g=path.Open())
                        {
                            g.BeginFigure(ToScreen(stroke[0]),false,false);
                            g.PolyLineTo(stroke.Skip(1).Select(ToScreen).ToArray(),true,true);
                        }
                        if(stroke.Count==1) context.DrawEllipse(color,null,ToScreen(stroke[0]),item.InkWidth/2,item.InkWidth/2);
                        else context.DrawGeometry(null,pen,path);
                    }
                    break;
                case PdfAnnotationKind.Rectangle:
                    var interior = item.InteriorColor is { } fill ? new SolidColorBrush(Color.FromRgb(fill.R,fill.G,fill.B)) : null;
                    context.DrawRectangle(interior,item.InkWidth > 0 ? new Pen(color,item.InkWidth) : null,rect);
                    break;
                case PdfAnnotationKind.StickyNote: context.DrawRectangle(color,new Pen(Brushes.DimGray,1),rect); break;
                case PdfAnnotationKind.FreeText:
                    context.PushClip(new RectangleGeometry(rect));
                    context.DrawRectangle(Brushes.White,null,rect);
                    context.DrawText(FreeTextLayout(item.Text,item.FontSizePt,b.Width,color),
                        new Point(rect.Left+2,rect.Top+2));
                    context.Pop();
                    break;
                case PdfAnnotationKind.Stamp:
                    context.PushClip(new RectangleGeometry(rect));
                    context.DrawRectangle(Brushes.White,new Pen(color,2),rect);
                    var text=new FormattedText(item.Text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                        new Typeface("Arial"),Math.Max(.1,item.FontSizePt),color,1);
                    context.DrawText(text,new Point(rect.Left+Math.Min(5,b.Width/12),rect.Top+Math.Max(0,(b.Height-text.Height)/2)));
                    context.Pop();
                    break;
            }
            context.Pop();
            context.Pop();
        }
        var image=new DrawingImage(drawing); image.Freeze(); return image;
    }
}
