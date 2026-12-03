namespace PDFStudio.Rendering;

/// <summary>
/// Abertura de documentos PDF. E a porta de entrada de toda a cadeia nativa:
/// se este servico funciona, PDFium, build e resolucao de binario funcionam.
/// </summary>
public interface IPdfDocumentService
{
    /// <summary>
    /// Abre um PDF local.
    /// </summary>
    /// <param name="path">Caminho completo do arquivo.</param>
    /// <param name="password">Senha, quando o documento for protegido.</param>
    /// <exception cref="FileNotFoundException">Arquivo inexistente.</exception>
    /// <exception cref="PDFStudio.Core.Pdf.PdfPasswordException">Protegido por senha.</exception>
    /// <exception cref="PDFStudio.Core.Pdf.PdfCorruptedException">PDF invalido.</exception>
    /// <exception cref="PDFStudio.Core.Pdf.PdfUnsupportedException">Recurso nao suportado.</exception>
    IPdfDocument Open(string path, string? password = null);

    /// <summary>Opens a private snapshot so a live viewer never locks the original.</summary>
    IPdfDocument OpenSnapshot(string path, string? password = null) => Open(path, password);

    IPdfDocument OpenSnapshotFromRevision(string destination, string revisionPath)
        => new RevisionPdfDocument(OpenSnapshot(revisionPath), destination);

    /// <summary>The caller owns this revision and never changes its bytes in place.</summary>
    IPdfDocument OpenImmutableRevision(string destination, string revisionPath)
        => OpenSnapshotFromRevision(destination, revisionPath);

    void Validate(string path)
    {
        using var document = Open(path);
    }
}
