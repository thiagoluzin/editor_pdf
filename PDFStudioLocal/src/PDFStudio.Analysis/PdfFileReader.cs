using PDFStudio.Security;
using UglyToad.PdfPig;

namespace PDFStudio.Analysis;

internal sealed class PdfFileReader : IDisposable
{
    private readonly FileStream _stream;
    public PdfDocument Document { get; }

    public PdfFileReader(string path)
    {
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try { Document = PdfDocument.Open(_stream, PdfReadOptions.Create()); }
        catch { _stream.Dispose(); throw; }
    }

    public void Dispose()
    {
        try { Document.Dispose(); }
        finally { _stream.Dispose(); }
    }
}
