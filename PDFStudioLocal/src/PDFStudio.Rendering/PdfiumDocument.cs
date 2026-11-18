using PDFStudio.Core.Pdf;
using PDFStudio.Rendering.Native;
using SkiaSharp;

namespace PDFStudio.Rendering;

/// <summary>
/// Documento PDFium.
/// </summary>
/// <remarks>
/// <para>
/// Todas as chamadas nativas passam pelo gate global de
/// <see cref="PdfiumLibrary.Gate"/>: o PDFium nao e seguro para uso simultaneo,
/// <b>nem entre documentos distintos</b> (medido na S04 — ver o comentario do
/// gate). Nao use varios <see cref="IPdfDocument"/> em paralelo esperando que
/// cada um se proteja: a protecao e unica e por processo.
/// </para>
/// <para>
/// O <paramref name="cancellationToken"/> de <see cref="RenderPage"/> e honrado
/// na entrada e durante a espera pelo gate. O render nativo em si nao pode ser
/// interrompido no meio — quem cancela descarta o resultado.
/// </para>
/// </remarks>
internal sealed class PdfiumDocument : IPdfDocument
{
    public const int MaxRenderDimensionPx = 6144;
    private IntPtr _document;
    private volatile bool _disposed;
    private readonly string? _snapshotPath;
    private readonly FileStream? _snapshotProtection;

    internal PdfiumDocument(string filePath, IntPtr document, int pageCount, string? snapshotPath = null)
    {
        FilePath = filePath;
        _document = document;
        PageCount = pageCount;
        _snapshotPath = snapshotPath;
        if (snapshotPath is not null)
            _snapshotProtection = new FileStream(snapshotPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using var source = new FileStream(SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            SourceSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source));
        }
        catch { _snapshotProtection?.Dispose(); throw; }
    }

    public string FilePath { get; }
    public string SourcePath => _snapshotPath ?? FilePath;
    public string SourceSha256 { get; }

    public int PageCount { get; }

    public PdfSize GetPageSize(int pageIndex)
    {
        ValidatePageIndex(pageIndex);

        PdfiumLibrary.Gate.Wait();
        try
        {
            EnsureNotDisposed();

            var page = LoadPage(pageIndex);
            try
            {
                return new PdfSize(
                    PdfiumNative.FPDF_GetPageWidthF(page),
                    PdfiumNative.FPDF_GetPageHeightF(page));
            }
            finally
            {
                PdfiumNative.FPDF_ClosePage(page);
            }
        }
        finally
        {
            PdfiumLibrary.Gate.Release();
        }
    }

    public SKBitmap RenderPage(int pageIndex, double scale, CancellationToken cancellationToken = default)
    {
        ValidatePageIndex(pageIndex);
        if (double.IsNaN(scale) || scale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "A escala deve ser um numero positivo.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        PdfiumLibrary.Gate.Wait(cancellationToken);
        try
        {
            EnsureNotDisposed();

            var page = LoadPage(pageIndex);
            int width;
            int height;
            try
            {
                width = Math.Max(1, (int)Math.Round(PdfiumNative.FPDF_GetPageWidthF(page) * scale));
                height = Math.Max(1, (int)Math.Round(PdfiumNative.FPDF_GetPageHeightF(page) * scale));
                var maxDim = Math.Max(width, height);
                if (maxDim > MaxRenderDimensionPx)
                {
                    var clampRatio = MaxRenderDimensionPx / (double)maxDim;
                    width = Math.Max(1, (int)Math.Round(width * clampRatio));
                    height = Math.Max(1, (int)Math.Round(height * clampRatio));
                }
            }
            finally
            {
                PdfiumNative.FPDF_ClosePage(page);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // PDFium escreve direto no buffer do SKBitmap: sem copia extra.
            //
            // Alpha type (R2b da revisao S01-S03): o PDFium escreve BGRA
            // NAO-premultiplicado. Declarar Premul fazia o Skia interpretar os
            // bytes errados sempre que algo desenhasse sobre este bitmap.
            // Nao muda o layout de bytes — muda a interpretacao, que e o que
            // casa com PixelFormats.Bgra32 (tambem nao-premultiplicado) na UI.
            var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));

            // R2c: se o Skia nao alocar, GetPixels() devolve Zero e o
            // FPDFBitmap_CreateEx criaria o buffer DELE — o render iria para
            // lugar nenhum e sairia uma pagina em branco sem nenhum erro.
            var pixels = bitmap.GetPixels();
            if (pixels == IntPtr.Zero || bitmap.IsEmpty)
            {
                bitmap.Dispose();
                throw new PdfUnsupportedException(
                    $"SkiaSharp nao alocou o buffer de {width}x{height} px para a pagina {pageIndex + 1}.");
            }

            var rendered = false;
            try
            {
                page = LoadPage(pageIndex);
                try
                {
                    var nativeBitmap = PdfiumNative.FPDFBitmap_CreateEx(
                        width, height, PdfiumNative.FPDFBitmap_Bgra, pixels, bitmap.RowBytes);

                    if (nativeBitmap == IntPtr.Zero)
                    {
                        throw new PdfUnsupportedException(
                            $"FPDFBitmap_CreateEx falhou para {width}x{height}.");
                    }

                    try
                    {
                        // Fundo branco: PDF transparente nao deve virar preto.
                        PdfiumNative.FPDFBitmap_FillRect(nativeBitmap, 0, 0, width, height, 0xFFFFFFFF);
                        PdfiumNative.FPDF_RenderPageBitmap(
                            nativeBitmap, page, 0, 0, width, height, 0, PdfiumNative.DefaultRenderFlags);
                    }
                    finally
                    {
                        PdfiumNative.FPDFBitmap_Destroy(nativeBitmap);
                    }
                }
                finally
                {
                    PdfiumNative.FPDF_ClosePage(page);
                }

                rendered = true;
                return bitmap;
            }
            finally
            {
                if (!rendered)
                {
                    bitmap.Dispose();
                }
            }
        }
        finally
        {
            PdfiumLibrary.Gate.Release();
        }
    }

    public void Dispose()
    {
        PdfiumLibrary.Gate.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_document != IntPtr.Zero)
            {
                PdfiumNative.FPDF_CloseDocument(_document);
                _document = IntPtr.Zero;
            }
            if (_snapshotPath is not null)
            {
                _snapshotProtection?.Dispose();
                try { File.Delete(_snapshotPath); }
                catch (IOException) { /* OS cleanup can be retried independently of closing the PDF. */ }
                catch (UnauthorizedAccessException) { }
            }
        }
        finally
        {
            PdfiumLibrary.Gate.Release();
        }
    }

    private IntPtr LoadPage(int pageIndex)
    {
        var page = PdfiumNative.FPDF_LoadPage(_document, pageIndex);
        if (page == IntPtr.Zero)
        {
            throw PdfiumErrors.Create($"FPDF_LoadPage(pagina {pageIndex})");
        }

        return page;
    }

    private void ValidatePageIndex(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= PageCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageIndex), pageIndex, $"O documento tem {PageCount} pagina(s).");
        }
    }

    private void EnsureNotDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(PdfiumDocument));
        }
    }
}
