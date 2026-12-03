using System.Runtime.InteropServices;
using PDFStudio.Rendering.Native;

namespace PDFStudio.Rendering;

internal sealed partial class PdfiumDocument
{
    // Called while holding the PDFium gate. Form objects can be shared between pages.
    private static void DrawWithThinLines(nint page, Action draw, CancellationToken token)
    {
        var changed = new List<(nint Handle, float Width)>();
        var forms = new Stack<nint>();
        var visited = new HashSet<nint>();
        void Visit(nint item)
        {
            token.ThrowIfCancellationRequested();
            if (item == 0 || !visited.Add(item)) return;
            switch (FPDFPageObj_GetType(item))
            {
                case 2 when FPDFPath_GetDrawMode(item, out _, out var stroke) != 0 && stroke != 0:
                    if (FPDFPageObj_GetStrokeWidth(item, out var width) != 0 && width > 0 &&
                        FPDFPageObj_SetStrokeWidth(item, 0) != 0) changed.Add((item, width));
                    break;
                case 5: forms.Push(item); break;
            }
        }
        try
        {
            int count = FPDFPage_CountObjects(page);
            for (int i = 0; i < count; i++) Visit(FPDFPage_GetObject(page, i));
            while (forms.TryPop(out var form))
            {
                int children = FPDFFormObj_CountObjects(form);
                for (int i = 0; i < children; i++) Visit(FPDFFormObj_GetObject(form, (uint)i));
            }
            draw();
        }
        finally
        {
            foreach (var (item, width) in changed) FPDFPageObj_SetStrokeWidth(item, width);
        }
    }

    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPath_GetDrawMode(nint path, out int fillMode, out int stroke);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPageObj_GetStrokeWidth(nint item, out float width);
    [DllImport(PdfiumNative.LibraryName)] private static extern int FPDFPageObj_SetStrokeWidth(nint item, float width);
}
