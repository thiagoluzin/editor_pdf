using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.Core.Compare;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using SkiaSharp;

namespace PDFStudio.App;

public partial class ComparisonWindow
{
    [Flags]
    private enum Kind : byte { None=0, Text=1, Style=2, Image=4, Annotation=8, Graphic=16 }
    private static readonly (Kind Kind,string Label)[] KindNames=[(Kind.Text,"Texto"),(Kind.Style,"Formatação e posição"),
        (Kind.Image,"Imagens"),(Kind.Annotation,"Anotações e campos"),(Kind.Graphic,"Fundo e gráficos")];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<PageDiffSummary,Kind> _categoryCache=new();
    private sealed record Frame(BitmapSource? Current,BitmapSource? Other,Kind[] Mask,Kind Present,
        IReadOnlyList<Kind> RemovedKinds,IReadOnlyList<Kind> AddedKinds);

    private Frame Render(PageDiffSummary page,CancellationToken token)
    {
        var service = new PdfiumDocumentService();
        using var left=service.Open(_source);
        using var right=service.Open(_other);
        return Render(page,left,right,token);
    }
    private Frame Render(PageDiffSummary page,IPdfDocument left,IPdfDocument right,CancellationToken token)
    {
        PdfSize? ls=page.CurrentPage is int l ? left.GetPageSize(l-1) : null;
        PdfSize? rs=page.OtherPage is int r ? right.GetPageSize(r-1) : null;
        double longest=Math.Max(Math.Max(ls?.Width??0,ls?.Height??0),Math.Max(rs?.Width??0,rs?.Height??0));
        double scale=Math.Min(2,1600/longest);
        using var a=page.CurrentPage is int before ? left.RenderPage(before-1,scale,token) : null;
        using var b=page.OtherPage is int after ? right.RenderPage(after-1,scale,token) : null;
        int width=Math.Max(a?.Width??0,b?.Width??0),height=Math.Max(a?.Height??0,b?.Height??0);
        uint[] Pixels(SKBitmap? image,uint background)
        {
            var pixels=new uint[checked(width*height)];
            if (background!=0) Array.Fill(pixels,background);
            if (image==null) return pixels;
            var src=MemoryMarshal.Cast<byte,uint>(image.GetPixelSpan());
            for (int y=0;y<image.Height;y++)
                src.Slice(y*image.RowBytes/4,image.Width).CopyTo(pixels.AsSpan(y*width));
            return pixels;
        }
        BitmapSource Bitmap(uint[] pixels)
        {
            var result=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
            result.Freeze();
            return result;
        }
        SKRectI[] Regions(IReadOnlyList<ModelBounds> bounds,SKBitmap? bmp,PdfSize? size)
        {
            if (bmp==null || size is not { } s) return [];
            double sx=bmp.Width/s.Width,sy=bmp.Height/s.Height;
            int X(double v) => (int)Math.Clamp(v,0,width);
            int Y(double v) => (int)Math.Clamp(v,0,height);
            return bounds.Select(box => new SKRectI(X(Math.Floor(box.Left*sx)-1),Y(Math.Floor((s.Height-box.Top)*sy)-1),
                X(Math.Ceiling(box.Right*sx)+1),Y(Math.Ceiling((s.Height-box.Bottom)*sy)+1))).ToArray();
        }
        var oldRegions=Regions(page.CurrentTextChanges,a,ls);
        var newRegions=Regions(page.OtherTextChanges,b,rs);
        bool[] Area(IEnumerable<SKRectI> boxes)
        {
            var area=new bool[width*height];
            foreach (var box in boxes)
                for (int y=box.Top;y<box.Bottom;y++) area.AsSpan(y*width+box.Left,box.Width).Fill(true);
            return area;
        }
        var textArea=Area(oldRegions.Concat(newRegions));
        var restyled=Area(Regions(page.CurrentRestyledText,a,ls).Concat(Regions(page.OtherRestyledText,b,rs)));
        var original=Pixels(a,0xFFFFFFFF);
        var revised=Pixels(b,0xFFFFFFFF);
        var current=a!=null ? Bitmap(original) : null;
        var other=b!=null ? Bitmap(revised) : null;
        var changed=new List<int>();
        for (int i=0;i<original.Length;i++) if (original[i]!=revised[i]) changed.Add(i);
        var mask=new Kind[width*height];
        bool ocr=_report.Ranges?.RecognitionLanguage!=null;
        if (changed.Count!=0)
        {
            foreach (var layer in Enum.GetValues<ComparisonLayer>())
            {
                token.ThrowIfCancellationRequested();
                using var layerA=page.CurrentPage is int ca ? left.RenderComparisonLayer(ca-1,scale,layer,token) : null;
                using var layerB=page.OtherPage is int cb ? right.RenderComparisonLayer(cb-1,scale,layer,token) : null;
                var oldPixels=Pixels(layerA,0); var newPixels=Pixels(layerB,0);
                foreach (int i in changed)
                {
                    if (oldPixels[i]==newPixels[i] || ((oldPixels[i]|newPixels[i])>>24)==0) continue;
                    mask[i] |= layer switch
                    {
                        ComparisonLayer.Text => restyled[i] ? Kind.Text|Kind.Style : textArea[i] ? Kind.Text : Kind.Style,
                        ComparisonLayer.Images => ocr && textArea[i] ? Kind.Text : Kind.Image,
                        ComparisonLayer.Annotations => Kind.Annotation,
                        _ => Kind.Graphic
                    };
                }
            }
        }
        Kind present=Kind.None;
        foreach (int i in changed)
        {
            // A change to drawing order or blending can be visible only on the composite.
            if (mask[i]==Kind.None) mask[i]=Kind.Graphic;
            present |= mask[i];
        }
        foreach (var box in Regions(page.RemovedNotes.Select(n=>n.Bounds).ToArray(),a,ls)
            .Concat(Regions(page.AddedNotes.Select(n=>n.Bounds).ToArray(),b,rs)))
        {
            present |= Kind.Annotation;
            for (int y=box.Top;y<box.Bottom;y++)
            {
                if (box.Width<=0) continue;
                if (y==box.Top || y==box.Bottom-1)
                    for (int x=box.Left;x<box.Right;x++) mask[y*width+x]|=Kind.Annotation;
                else { mask[y*width+box.Left]|=Kind.Annotation; mask[y*width+box.Right-1]|=Kind.Annotation; }
            }
        }
        Kind LineKind(SKRectI box)
        {
            Kind found=Kind.None;
            for (int y=box.Top;y<box.Bottom;y++)
                for (int x=box.Left;x<box.Right;x++) found |= mask[y*width+x];
            // Tagged headers and footers can contain extractable text.
            if (found==Kind.Graphic) return Kind.Graphic;
            return (found&(Kind.Text|Kind.Style))==(Kind.Text|Kind.Style) ? Kind.Text|Kind.Style : Kind.Text;
        }
        _categoryCache[page]=present;
        return new(current,other,mask,present,oldRegions.Select(LineKind).ToArray(),newRegions.Select(LineKind).ToArray());
    }

    private static BitmapSource? Highlighted(BitmapSource? source,Kind[] mask,Kind selected,int red,int green,int blue)
    {
        if (source==null || selected==Kind.None) return source;
        int width=source.PixelWidth;
        var data=new byte[checked(mask.Length*4)];
        source.CopyPixels(data,width*4,0);
        for (int i=0;i<mask.Length;i++)
        {
            if ((mask[i]&selected)==0) continue;
            int j=i*4;
            data[j]=(byte)((data[j]+2*blue)/3);
            data[j+1]=(byte)((data[j+1]+2*green)/3);
            data[j+2]=(byte)((data[j+2]+2*red)/3);
        }
        var result=BitmapSource.Create(width,source.PixelHeight,96,96,PixelFormats.Bgra32,null,data,width*4);
        result.Freeze(); return result;
    }
    private void ToggleColors(object sender,RoutedEventArgs e) => UpdateImages();
    private void UpdateImages()
    {
        if (_frame is not { } frame || Page.SelectedItem is not PageDiffSummary page)
        {
            CurrentImage.Source=OtherImage.Source=null;
            return;
        }
        var filters=new[]{(TextChanges,Kind.Text),(StyleChanges,Kind.Style),(ImageChanges,Kind.Image),
            (AnnotationChanges,Kind.Annotation),(GraphicChanges,Kind.Graphic)};
        Kind selected=Kind.None;
        foreach (var (control,kind) in filters) if (control.IsChecked==true) selected |= kind;
        var tint=Highlight.IsChecked==true ? selected&frame.Present : Kind.None;
        CurrentImage.Source=Highlighted(frame.Current,frame.Mask,tint,210,45,85);
        OtherImage.Source=Highlighted(frame.Other,frame.Mask,tint,0,130,86);
        var lines=new List<string>();
        if (frame.Present==Kind.None && page.OtherChange=="Aparência da página alterada")
            lines.Add("A diferença aparece na análise em maior resolução.");
        if (page.OtherChange is { } structural && structural!="Aparência da página alterada" &&
            (structural!="Ordem do texto alterada" || selected.HasFlag(Kind.Text))) lines.Add(structural);
        foreach (var (control,kind) in filters)
            if ((selected&frame.Present&kind)!=0) lines.Add(control.Content.ToString()!);
        void AddLines(string name,IReadOnlyList<string> values,IReadOnlyList<Kind> kinds)
        {
            for (int i=0;i<values.Count;i++)
                if ((selected&(i<kinds.Count ? kinds[i] : Kind.Text))!=0) lines.Add(name+"  ·  "+values[i]);
        }
        AddLines("Documento atual",page.RemovedLines,frame.RemovedKinds);
        AddLines("Arquivo comparado",page.AddedLines,frame.AddedKinds);
        if (selected.HasFlag(Kind.Annotation))
        {
            lines.AddRange(page.RemovedNotes.Select(n=>"Documento atual  ·  "+n.Description));
            lines.AddRange(page.AddedNotes.Select(n=>"Arquivo comparado  ·  "+n.Description));
        }
        Details.Text=lines.Count>0 ? string.Join(Environment.NewLine,lines) : page.HasChanges || frame.Present!=Kind.None
            ? "Nenhuma alteração visível com os filtros selecionados." : "Texto e aparência iguais nesta página.";
        SizeImages();
    }
}
