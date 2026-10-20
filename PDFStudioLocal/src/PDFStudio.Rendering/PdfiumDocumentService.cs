using System.Text;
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

    public IPdfDocument OpenSnapshot(string path, string? password = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "PDFStudioLocal", "viewer");
        Directory.CreateDirectory(directory);
        var snapshot = Path.Combine(directory, $"{Guid.NewGuid():N}.pdf");
        try
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            return OpenCore(snapshot, password, Path.GetFullPath(path));
        }
        catch
        {
            File.Delete(snapshot);
            throw;
        }
    }

    private static IPdfDocument OpenCore(string path, string? password, string? originalPath)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Caminho do PDF nao informado.", nameof(path));
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("PDF nao encontrado.", path);
        }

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
                return new PdfiumDocument(originalPath ?? path, handle, pageCount,
                    originalPath is null ? null : path);
            }
            catch { PdfiumNative.FPDF_CloseDocument(handle); throw; }
        }
        finally
        {
            PdfiumLibrary.Gate.Release();
        }
    }

    private static byte[] ToUtf8WithNullTerminator(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var withTerminator = new byte[bytes.Length + 1];
        Buffer.BlockCopy(bytes, 0, withTerminator, 0, bytes.Length);
        withTerminator[^1] = 0;
        return withTerminator;
    }
}
