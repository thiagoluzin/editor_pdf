using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering.Native;

namespace PDFStudio.Rendering;

internal sealed partial class PdfiumDocument
{
    private delegate int ReadBox(IntPtr page, out float left, out float bottom, out float right, out float top);

    public IReadOnlyList<PrintBox> GetPrintBoxes(int pageIndex)
    {
        var size = GetPageSize(pageIndex);
        if (!DisplayToPage(pageIndex).TryInvert(out var toDisplay)) return [];
        PdfiumLibrary.Gate.Wait();
        IntPtr page = 0;
        try
        {
            EnsureNotDisposed();
            page = LoadPage(pageIndex);
            var results = new List<PrintBox>();
            void Add(PrintBoxKind kind, ReadBox read)
            {
                if (read(page, out var x0, out var y0, out var x1, out var y1) == 0 || x1 <= x0 || y1 <= y0) return;
                var box = toDisplay.TransformBounds(ModelBounds.FromEdges(x0, y0, x1, y1));
                var bounds = new PdfRect(box.Left / size.Width, 1 - box.Top / size.Height, box.Width / size.Width, box.Height / size.Height);
                if (double.IsFinite(bounds.X + bounds.Y + bounds.Width + bounds.Height)) results.Add(new(kind, bounds));
            }
            Add(PrintBoxKind.Bleed, PdfiumNative.FPDFPage_GetBleedBox);
            Add(PrintBoxKind.Trim, PdfiumNative.FPDFPage_GetTrimBox);
            Add(PrintBoxKind.Art, PdfiumNative.FPDFPage_GetArtBox);
            return results;
        }
        finally
        {
            if (page != 0) PdfiumNative.FPDF_ClosePage(page);
            PdfiumLibrary.Gate.Release();
        }
    }
}
