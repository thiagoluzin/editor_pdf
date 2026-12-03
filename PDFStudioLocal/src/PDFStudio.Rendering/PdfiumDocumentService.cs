using PDFStudio.Security;
using System.Text;
using System.Security.Cryptography;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering.Native;

namespace PDFStudio.Rendering;

/// <summary>
/// Implementacao do servico de abertura sobre o PDFium.
/// </summary>
public sealed class PdfiumDocumentService : IPdfDocumentService
{
    public IPdfDocument Open(string path, string? password = null)
        => OpenCore(path, password, null);

    public void Validate(string path)
    {
        // Validation only needs PDFium to open the file and read the page tree.
        using var document = OpenCore(path, null, null, contentHash: string.Empty);
    }

    private static string SnapshotPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "viewer");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{Guid.NewGuid():N}.pdf");
    }

    public IPdfDocument OpenImmutableRevision(string destination, string revisionPath)
        => OpenImmutableRevision(destination, revisionPath, null);

    private IPdfDocument OpenImmutableRevision(string destination, string revisionPath, string? password)
    {
        var snapshot = SnapshotPath();
        if (!PDFStudio.Core.ImmutableRevisionFile.TryLink(revisionPath, snapshot))
            return new RevisionPdfDocument(OpenSnapshot(revisionPath, password), destination);
        try { return OpenCore(snapshot, password, Path.GetFullPath(destination)); }
        catch { File.Delete(snapshot); throw; }
    }

    internal static (IReadOnlyDictionary<string, bool> State, IPdfDocument View) OpenLayerView(IPdfDocument source,
        PdfLayerAction action, IReadOnlyDictionary<string, bool> state, CancellationToken token, string? password)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pdfstudio-camadas-{Guid.NewGuid():N}.pdf");
        try
        {
            var next = PdfLayerActions.WriteView(source.SourcePath, path, action, state, token, password);
            return (next, new PdfiumDocumentService().OpenImmutableRevision(source.FilePath, path, password));
        }
        finally { File.Delete(path); }
    }

    public IPdfDocument OpenSnapshot(string path, string? password = null)
    {
        var snapshot = SnapshotPath();
        try
        {
            using var content = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[65536];
                int read;
                while ((read = input.Read(buffer)) != 0)
                {
                    output.Write(buffer, 0, read);
                    content.AppendData(buffer, 0, read);
                }
            }
            return OpenCore(snapshot, password, Path.GetFullPath(path), Convert.ToHexString(content.GetHashAndReset()));
        }
        catch
        {
            File.Delete(snapshot);
            throw;
        }
    }

    public static SkiaSharp.SKBitmap RenderThumbnail(string path, int pageIndex, int maxDimension, bool transparent, CancellationToken token)
        => RenderThumbnail(path, _ => pageIndex, maxDimension, transparent, token);

    public static SkiaSharp.SKBitmap RenderThumbnail(string path, Func<int, int> selectPage, int maxDimension, bool transparent, CancellationToken token, double maxScale = 3)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDimension);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxScale);
        using var document = OpenCore(path, null, null, contentHash: string.Empty);
        int pageIndex = selectPage(document.PageCount);
        var size = document.GetPageSize(pageIndex);
        var scale = Math.Min(maxScale, maxDimension / Math.Max(size.Width, size.Height));
        return transparent ? document.RenderTransparentPage(pageIndex, scale, token) : document.RenderPage(pageIndex, scale, token);
    }

    public static SkiaSharp.SKBitmap ReadImagePixels(string path, int pageNumber, int imageIndex)
    {
        using var file = File.OpenRead(path);
        using var reader = UglyToad.PdfPig.PdfDocument.Open(file, PdfReadOptions.Create());
        var image = reader.GetPage(pageNumber).GetImages().ElementAt(imageIndex);
        using var document = OpenCore(path, null, null, contentHash: string.Empty);
        return document.RasterizeImage(pageNumber - 1, imageIndex, image.WidthInSamples, image.HeightInSamples, image.RawMemory);
    }

    private static PdfiumDocument OpenCore(string path, string? password, string? originalPath, string? contentHash = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Caminho do PDF nao informado.", nameof(path));
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("PDF nao encontrado.", path);
        }

        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        contentHash ??= Convert.ToHexString(SHA256.HashData(source));
        PdfiumLibrary.EnsureInitialized();

        // PDFium espera strings em UTF-8 terminadas em NUL.
        var pathBytes = ToUtf8WithNullTerminator(path);
        var passwordBytes = password is null ? null : ToUtf8WithNullTerminator(password);

        // Abrir e fechar documento tambem toca estado global do PDFium:
        // passa pelo mesmo gate do render (ver PdfiumLibrary.Gate).
        PdfiumLibrary.Gate.Wait();
        try
        {
            var handle = PdfiumNative.FPDF_LoadDocument(pathBytes, passwordBytes);
            if (handle == IntPtr.Zero)
            {
                throw PdfiumErrors.Create($"FPDF_LoadDocument('{Path.GetFileName(path)}')");
            }

            var pageCount = PdfiumNative.FPDF_GetPageCount(handle);
            if (pageCount <= 0)
            {
                PdfiumNative.FPDF_CloseDocument(handle);
                throw new PdfCorruptedException(
                    $"O PDF '{Path.GetFileName(path)}' foi aberto mas nao tem nenhuma pagina.");
            }

            try
            {
                return new PdfiumDocument(originalPath ?? path, handle, pageCount, contentHash,
                    originalPath is null ? null : path, password);
            }
            catch { PdfiumNative.FPDF_CloseDocument(handle); throw; }
        }
        finally
        {
            if (passwordBytes != null) CryptographicOperations.ZeroMemory(passwordBytes);
            PdfiumLibrary.Gate.Release();
        }
    }

    private static byte[] ToUtf8WithNullTerminator(string value)
    {
        var withTerminator = new byte[Encoding.UTF8.GetByteCount(value) + 1];
        Encoding.UTF8.GetBytes(value, withTerminator);
        return withTerminator;
    }
}
