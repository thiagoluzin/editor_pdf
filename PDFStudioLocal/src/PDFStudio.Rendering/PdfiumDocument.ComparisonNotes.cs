using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering.Native;

namespace PDFStudio.Rendering;

public sealed record ComparisonNote(ModelBounds Bounds,int Type,string Name,string Author,string Subject,string Value,string State,int Flags)
{
    public bool Password { get; init; }
    public string Description => string.Join(" · ",new[]{Type==20 ? "Campo" : "Comentário",Name,Author,Subject,
        Password ? "Valor de senha protegido" : Value,State}.Where(s => s.Length>0));
}

internal sealed partial class PdfiumDocument
{
    public IReadOnlyList<ComparisonNote> ReadComparisonNotes(int pageIndex,CancellationToken token)
    {
        if (!DisplayToPage(pageIndex).TryInvert(out var display)) throw new InvalidDataException("Geometria de página inválida.");
        var notes=new List<ComparisonNote>();
        PdfiumLibrary.Gate.Wait(token);
        nint page=0;
        try
        {
            EnsureNotDisposed();
            page=LoadPage(pageIndex);
            int count=PdfiumNative.FPDFPage_GetAnnotCount(page);
            if (count==0) return notes;
            void Read(nint form)
            {
                for (int i=0;i<count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    nint annotation=PdfiumNative.FPDFPage_GetAnnot(page,i);
                    if (annotation==0) continue;
                    try
                    {
                        int type=PdfiumNative.FPDFAnnot_GetSubtype(annotation);
                        if (type==0 || type==2 || type==16 || PdfiumNative.FPDFAnnot_GetRect(annotation,out var rect)==0) continue;
                        var bounds=display.TransformBounds(ModelBounds.FromEdges(rect.Left,rect.Bottom,rect.Right,rect.Top));
                        string Get(string key) => ReadWide((buffer,length) => FPDFAnnot_GetStringValue(annotation,key,buffer,length));
                        if (type==20 && form!=0)
                        {
                            int flags=FPDFAnnot_GetFormFieldFlags(form,annotation);
                            bool password=(flags&8192)!=0;
                            string name=ReadWide((buffer,length) => FPDFAnnot_GetFormFieldName(form,annotation,buffer,length));
                            string value=ReadWide((buffer,length) => FPDFAnnot_GetFormFieldValue(form,annotation,buffer,length));
                            if (password) value=Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
                            notes.Add(new(bounds,type,name,"",Get("TU"),value,"",flags) { Password=password });
                        }
                        else notes.Add(new(bounds,type,"",Get("T"),Get("Subj"),Get("Contents"),Get("State"),
                            PdfiumNative.FPDFAnnot_GetFlags(annotation)));
                    }
                    finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
                }
            }
            if (_hasAcroForm)
            {
                _forms??=new PdfiumFormRenderer(_document);
                _forms.WithPage(page,pageIndex,Read);
            }
            else Read(0);
            return notes;
        }
        finally { if(page!=0) PdfiumNative.FPDF_ClosePage(page); PdfiumLibrary.Gate.Release(); }
    }
    private static string ReadWide(Func<byte[]?,uint,uint> read)
    {
        uint length=read(null,0);
        if (length<=2) return "";
        var bytes=new byte[checked((int)length)];
        if (read(bytes,length)!=length) throw new InvalidDataException("Falha ao ler o valor da anotação.");
        return Encoding.Unicode.GetString(bytes,0,bytes.Length-2);
    }
    [DllImport(PdfiumNative.LibraryName)] private static extern uint FPDFAnnot_GetStringValue(nint annotation,[MarshalAs(UnmanagedType.LPStr)] string key,[Out] byte[]? buffer,uint length);
    [DllImport(PdfiumNative.LibraryName)] private static extern uint FPDFAnnot_GetFormFieldName(nint form,nint annotation,[Out] byte[]? buffer,uint length);
    [DllImport(PdfiumNative.LibraryName)] private static extern uint FPDFAnnot_GetFormFieldValue(nint form,nint annotation,[Out] byte[]? buffer,uint length);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFAnnot_GetFormFieldFlags(nint form,nint annotation);
}
