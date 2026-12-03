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
internal sealed partial class PdfiumDocument : IPdfDocument
{
    public const int MaxRenderDimensionPx = 6144;
    private IntPtr _document;
    private volatile bool _disposed;
    private readonly string? _snapshotPath;
    private readonly FileStream? _snapshotProtection;
    private readonly System.Security.SecureString? _navigationPassword;
    private readonly bool _hasAcroForm;
    private PdfiumFormRenderer? _forms;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> _knockout = new();
    [System.Runtime.InteropServices.DllImport(PdfiumNative.LibraryName)]
    private static extern int FPDFPage_HasTransparency(nint page);
    [System.Runtime.InteropServices.DllImport(PdfiumNative.LibraryName)]
    private static extern int FPDFPageObj_HasTransparency(nint item);

    private static bool MayContainTransparency(nint page)
    {
        if (FPDFPage_HasTransparency(page) != 0) return true;
        int count = FPDFPage_CountObjects(page);
        for (int i = 0; i < count; i++)
        {
            var item = FPDFPage_GetObject(page, i);
            if (FPDFPageObj_GetType(item) == 5 || FPDFPageObj_HasTransparency(item) != 0) return true;
        }
        return false;
    }

    internal PdfiumDocument(string filePath, IntPtr document, int pageCount, string contentHash, string? snapshotPath = null, string? password = null)
    {
        FilePath = filePath;
        _document = document;
        PageCount = pageCount;
        _hasAcroForm = PdfiumFormRenderer.FPDF_GetFormType(document) == 1;
        SecurityRevision = PdfiumNative.FPDF_GetSecurityHandlerRevision(document);
        ReaderPermissions = PdfiumNative.FPDF_GetDocUserPermissions(document);
        _snapshotPath = snapshotPath;
        if (snapshotPath is not null)
            _snapshotProtection = new FileStream(snapshotPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        SourceSha256 = contentHash;
        if (IsEncrypted && !string.IsNullOrEmpty(password))
        {
            _navigationPassword = new System.Security.SecureString();
            foreach (char value in password) _navigationPassword.AppendChar(value);
            _navigationPassword.MakeReadOnly();
        }
    }

    public string FilePath { get; }
    public string SourcePath => _snapshotPath ?? FilePath;
    public bool OwnsImmutableSnapshot => _snapshotPath is not null;
    public string SourceSha256 { get; }

    public int PageCount { get; }
    internal int SecurityRevision { get; }
    internal uint ReaderPermissions { get; }
    public bool IsEncrypted => SecurityRevision >= 0;

    public PDFStudio.DocumentModel.ModelMatrix DisplayToPage(int pageIndex)
    {
        var size = GetPageSize(pageIndex);
        const int grid = 1_000_000;
        PdfiumLibrary.Gate.Wait();
        IntPtr page = 0;
        try
        {
            EnsureNotDisposed();
            page = LoadPage(pageIndex);
            if (PdfiumNative.FPDF_DeviceToPage(page, 0, 0, grid, grid, 0, 0, grid, out var x, out var y) == 0 ||
                PdfiumNative.FPDF_DeviceToPage(page, 0, 0, grid, grid, 0, grid, grid, out var rightX, out var rightY) == 0 ||
                PdfiumNative.FPDF_DeviceToPage(page, 0, 0, grid, grid, 0, 0, 0, out var topX, out var topY) == 0)
                throw new InvalidDataException($"Falha ao medir a orientação da página {pageIndex + 1}.");
            return new((rightX - x) / size.Width, (rightY - y) / size.Width,
                (topX - x) / size.Height, (topY - y) / size.Height, x, y);
        }
        finally
        {
            if (page != 0) PdfiumNative.FPDF_ClosePage(page);
            PdfiumLibrary.Gate.Release();
        }
    }

    public PdfSize GetPageSize(int pageIndex)
    {
        ValidatePageIndex(pageIndex);

        PdfiumLibrary.Gate.Wait();
        try
        {
            EnsureNotDisposed();

            // The page dictionary supplies the rotated size without decoding the content stream.
            if (PdfiumNative.FPDF_GetPageSizeByIndex(_document, pageIndex, out var width, out var height) == 0 ||
                !(width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height)))
            {
                var page = LoadPage(pageIndex);
                try
                {
                    width = PdfiumNative.FPDF_GetPageWidthF(page);
                    height = PdfiumNative.FPDF_GetPageHeightF(page);
                    if (!(width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height)))
                        throw new PdfCorruptedException($"A página {pageIndex + 1} não tem dimensões válidas.");
                }
                finally { PdfiumNative.FPDF_ClosePage(page); }
            }
            return new PdfSize(width, height);
        }
        finally
        {
            PdfiumLibrary.Gate.Release();
        }
    }

    public SKBitmap RenderPage(int pageIndex, double scale, CancellationToken cancellationToken = default)
        => Render(pageIndex, scale, null, cancellationToken);

    public bool SupportsRegionRendering => true;

    public IReadOnlyList<PDFStudio.DocumentModel.ModelBounds> GetAnnotationBounds(int pageIndex)
    {
        var bounds = new List<PDFStudio.DocumentModel.ModelBounds>();
        PdfiumLibrary.Gate.Wait();
        IntPtr page = 0;
        try
        {
            EnsureNotDisposed();
            page = LoadPage(pageIndex);
            int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
            for (int i = 0; i < count; i++)
            {
                var annotation = PdfiumNative.FPDFPage_GetAnnot(page, i);
                if (annotation == 0) continue;
                try
                {
                    if (PdfiumNative.FPDFAnnot_GetRect(annotation, out var rect) != 0)
                        bounds.Add(PDFStudio.DocumentModel.ModelBounds.FromEdges(rect.Left, rect.Bottom, rect.Right, rect.Top));
                }
                finally { PdfiumNative.FPDFPage_CloseAnnot(annotation); }
            }
        }
        finally
        {
            if (page != 0) PdfiumNative.FPDF_ClosePage(page);
            PdfiumLibrary.Gate.Release();
        }
        return bounds;
    }

    public SKBitmap RenderRegion(int pageIndex, double scale, SKRectI pixels, CancellationToken token)
        => Render(pageIndex, scale, pixels, token);

    public SKBitmap RenderWithThinLines(int pageIndex, double scale, SKRectI? region, CancellationToken token) =>
        Render(pageIndex, scale, region, token, thinLines: true);

    public SKBitmap RenderForDisplay(int pageIndex, double scale, SKRectI? region, bool showComments, bool thinLines, CancellationToken token)
        => Render(pageIndex, scale, region, token, thinLines: thinLines, showComments: showComments);

    public SKBitmap RenderForPrint(int pageIndex, double scale, SKRectI? region = null, CancellationToken token = default)
        => Render(pageIndex, scale, region, token, flags: PdfiumNative.PrintRenderFlags);

    public SKBitmap RenderTransparentPage(int pageIndex, double scale, CancellationToken token) => Render(pageIndex, scale, null, token, 0);

    private SKBitmap Render(int pageIndex, double scale, SKRectI? region, CancellationToken cancellationToken,
        uint background = 0xFFFFFFFF, int flags = PdfiumNative.DefaultRenderFlags, bool thinLines = false, bool showComments = true,
        ComparisonLayer? comparisonLayer = null)
    {
        ValidatePageIndex(pageIndex);
        if (!double.IsFinite(scale) || scale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "A escala deve ser um numero positivo.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        PdfiumLibrary.Gate.Wait(cancellationToken);
        try
        {
            EnsureNotDisposed();

            var page = LoadPage(pageIndex);
            int fullWidth, fullHeight;
            double pageWidth, pageHeight;
            bool transparentArt;
            try
            {
                pageWidth = PdfiumNative.FPDF_GetPageWidthF(page);
                pageHeight = PdfiumNative.FPDF_GetPageHeightF(page);
                transparentArt = comparisonLayer == null && !IsEncrypted && (_knockout.TryGetValue(pageIndex, out var known)
                    ? known : MayContainTransparency(page));
                if (!transparentArt && comparisonLayer == null) _knockout.TryAdd(pageIndex, false);
                fullWidth = Math.Max(1, checked((int)Math.Round(pageWidth * scale)));
                fullHeight = Math.Max(1, checked((int)Math.Round(pageHeight * scale)));
                var maxDim = Math.Max(fullWidth, fullHeight);
                if (region is null && maxDim > MaxRenderDimensionPx)
                {
                    var clampRatio = MaxRenderDimensionPx / (double)maxDim;
                    fullWidth = Math.Max(1, (int)Math.Round(fullWidth * clampRatio));
                    fullHeight = Math.Max(1, (int)Math.Round(fullHeight * clampRatio));
                }
            }
            finally
            {
                PdfiumNative.FPDF_ClosePage(page);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var bounds = region ?? SKRectI.Create(fullWidth, fullHeight);
            if (bounds.Left < 0 || bounds.Top < 0 || bounds.Right > fullWidth || bounds.Bottom > fullHeight ||
                bounds.IsEmpty || bounds.Width > MaxRenderDimensionPx || bounds.Height > MaxRenderDimensionPx)
                throw new ArgumentOutOfRangeException(nameof(region));
            int width = bounds.Width, height = bounds.Height;

            if (transparentArt && (!_knockout.TryGetValue(pageIndex, out var knockout) || knockout))
            {
                // No open page handle here. Probing a PDF or launching the colour renderer must not hold the global PDFium gate.
                PdfiumLibrary.Gate.Release();
                try
                {
                    knockout = _knockout.GetOrAdd(pageIndex, index =>
                    {
                        try { return KnockoutGroups.OnPage(SourcePath, index, cancellationToken); }
                        catch (Exception ex) when (ex is IOException or FormatException or ArgumentException or
                            UglyToad.PdfPig.Core.PdfDocumentFormatException or NotSupportedException)
                        {
                            return false;
                        }
                    });
                    if (knockout)
                        return KnockoutGroups.Render(SourcePath, pageIndex, fullWidth / pageWidth, fullHeight / pageHeight,
                            fullHeight, bounds, background == 0, flags == PdfiumNative.PrintRenderFlags, cancellationToken, showComments);
                }
                finally { PdfiumLibrary.Gate.Wait(); }
                EnsureNotDisposed();
            }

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
                        PdfiumNative.FPDFBitmap_FillRect(nativeBitmap, 0, 0, width, height, background);
                        void Draw() => PdfiumNative.FPDF_RenderPageBitmap(
                            nativeBitmap, page, -bounds.Left, -bounds.Top, fullWidth, fullHeight, 0, flags);
                        void DrawPageAndFields()
                        {
                            if (thinLines) DrawWithThinLines(page, Draw, cancellationToken);
                            else Draw();
                            if (!_hasAcroForm || comparisonLayer is not (null or ComparisonLayer.Annotations)) return;
                            _forms ??= new PdfiumFormRenderer(_document);
                            _forms.Draw(nativeBitmap, page, pageIndex, -bounds.Left, -bounds.Top, fullWidth, fullHeight, flags);
                        }
                        if (comparisonLayer is { } layer) DrawComparisonLayer(page,layer,DrawPageAndFields,cancellationToken);
                        else if (showComments) DrawPageAndFields();
                        else DrawWithoutComments(page, DrawPageAndFields, cancellationToken);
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
            _navigationPassword?.Dispose();

            if (_document != IntPtr.Zero)
            {
                _forms?.Dispose();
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
