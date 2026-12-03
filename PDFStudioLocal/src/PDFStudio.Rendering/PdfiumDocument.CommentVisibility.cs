using PDFStudio.Rendering.Native;

namespace PDFStudio.Rendering;

internal sealed partial class PdfiumDocument
{
    // Called with the PDFium gate held. Keep the original flags for printing and subsequent views.
    private static void DrawWithoutComments(nint page, Action draw, CancellationToken token)
    {
        const int hidden = 2;
        var changed = new List<(nint Annotation, int Flags)>();
        try
        {
            int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var annotation = PdfiumNative.FPDFPage_GetAnnot(page, i);
                if (annotation == 0) continue;
                // fpdf_annot.h: Text, and FreeText through Sound (including Popup).
                int subtype = PdfiumNative.FPDFAnnot_GetSubtype(annotation);
                int flags = PdfiumNative.FPDFAnnot_GetFlags(annotation);
                if ((subtype == 1 || subtype is >= 3 and <= 18) && (flags & hidden) == 0)
                {
                    changed.Add((annotation, flags));
                    if (PdfiumNative.FPDFAnnot_SetFlags(annotation, flags | hidden) == 0)
                        throw new InvalidDataException("Falha ao ocultar um comentário na página.");
                }
                else PdfiumNative.FPDFPage_CloseAnnot(annotation);
            }
            draw();
        }
        finally
        {
            foreach (var (annotation, flags) in changed)
            {
                PdfiumNative.FPDFAnnot_SetFlags(annotation, flags);
                PdfiumNative.FPDFPage_CloseAnnot(annotation);
            }
        }
    }
}
