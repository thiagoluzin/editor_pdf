using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.Support;

/// <summary>
/// Documento falso: permite testar a fila e o cancelamento sem gastar tempo
/// de render nativo.
/// </summary>
internal sealed class FakeDocument : IPdfDocument
{
    private readonly Action? _onRender;
    private readonly Func<int, PdfSize>? _size;

    public FakeDocument(int pageCount = 1, Action? onRender = null, Func<int, PdfSize>? size = null)
    {
        PageCount = pageCount;
        _onRender = onRender;
        _size = size;
    }

    public string FilePath => "fake.pdf";

    public int PageCount { get; }

    /// <summary>Quantos renders foram concluidos.</summary>
    public int RenderCount { get; private set; }

    public PdfSize GetPageSize(int pageIndex) => _size?.Invoke(pageIndex) ?? PdfSize.A4;

    public SKBitmap RenderPage(int pageIndex, double scale, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _onRender?.Invoke();

        var bitmap = new SKBitmap(new SKImageInfo(2, 2, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        bitmap.Erase(SKColors.White);
        RenderCount++;
        return bitmap;
    }

    public void Dispose()
    {
    }
}
