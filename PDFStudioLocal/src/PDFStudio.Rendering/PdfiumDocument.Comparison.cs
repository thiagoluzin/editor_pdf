using System.Runtime.InteropServices;
using PDFStudio.Rendering.Native;
using SkiaSharp;

namespace PDFStudio.Rendering;

public enum ComparisonLayer { Text, Images, Annotations, Graphics }

internal sealed partial class PdfiumDocument
{
    public SKBitmap RenderComparisonLayer(int pageIndex,double scale,ComparisonLayer layer,CancellationToken token) =>
        Render(pageIndex,scale,null,token,background:0,flags:layer == ComparisonLayer.Annotations ?
            PdfiumNative.DefaultRenderFlags : PdfiumNative.DefaultRenderFlags & ~PdfiumNative.FPDF_ANNOT,comparisonLayer:layer);

    private static void DrawComparisonLayer(nint page,ComparisonLayer layer,Action draw,CancellationToken token)
    {
        var hidden = new List<nint>();
        var visited = new HashSet<nint>();
        var objects = new Stack<nint>();
        var markName = new byte[18]; // UTF-16 "Artifact" plus its terminator.
        bool IsArtifact(nint item)
        {
            int marks=FPDFPageObj_CountMarks(item);
            for (int j=0;j<marks;j++)
            {
                var mark=FPDFPageObj_GetMark(item,(uint)j);
                if (mark!=0 && FPDFPageObjMark_GetName(mark,markName,(uint)markName.Length,out uint bytes)!=0 &&
                    bytes==markName.Length && System.Text.Encoding.Unicode.GetString(markName,0,16)=="Artifact") return true;
            }
            return false;
        }
        try
        {
            for (int i=0,count=FPDFPage_CountObjects(page);i<count;i++) objects.Push(FPDFPage_GetObject(page,i));
            while (objects.TryPop(out var item))
            {
                token.ThrowIfCancellationRequested();
                if (item==0 || !visited.Add(item) || FPDFPageObj_GetIsActive(item,out int active)==0 || active==0) continue;
                int type=FPDFPageObj_GetType(item);
                if (layer!=ComparisonLayer.Annotations)
                {
                    if (IsArtifact(item)) { if (layer==ComparisonLayer.Graphics) continue; }
                    else if (type==5)
                    {
                        for (int i=0,count=FPDFFormObj_CountObjects(item);i<count;i++) objects.Push(FPDFFormObj_GetObject(item,(uint)i));
                        continue;
                    }
                    else if (layer==(type switch { 1=>ComparisonLayer.Text,3=>ComparisonLayer.Images,_=>ComparisonLayer.Graphics })) continue;
                }
                if (FPDFPageObj_SetIsActive(item,0)==0) throw new InvalidDataException("Falha ao separar os elementos da página.");
                hidden.Add(item);
            }
            draw();
        }
        finally { foreach (var item in hidden) FPDFPageObj_SetIsActive(item,1); }
    }

    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPageObj_GetIsActive(nint item,out int active);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPageObj_SetIsActive(nint item,int active);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPageObj_CountMarks(nint item);
    [DllImport(PdfiumNative.LibraryName)] private static extern nint FPDFPageObj_GetMark(nint item,uint index);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPageObjMark_GetName(nint mark,[Out] byte[] buffer,uint size,out uint written);
}
