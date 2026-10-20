using PDFStudio.Office;

namespace PDFStudio.App.Services;

/// <summary>
/// Caixas de dialogo de arquivo.
/// </summary>
/// <remarks>
/// Existe como interface para que o ViewModel nao precise conhecer
/// <c>Microsoft.Win32</c> — e para que um teste possa devolver um caminho fixo.
/// </remarks>
public interface IFileDialogService
{
    /// <summary>Mostra "Abrir PDF". Devolve <c>null</c> se o usuario cancelar.</summary>
    string? OpenPdf();

    /// <summary>
    /// Mostra "Salvar PDF como". <paramref name="initialPath"/> sugere o nome e
    /// a pasta. Devolve <c>null</c> se o usuario cancelar.
    /// </summary>
    string? SavePdfAs(string? initialPath);

    /// <summary>
    /// Mostra "Salvar" para o arquivo da exportacao Office (Fase 6).
    /// </summary>
    /// <remarks>
    /// O filtro e a extensao saem do <paramref name="format"/> — nao de uma
    /// string que o chamador monta —, para que o dialogo e o exportador nunca
    /// discordem sobre o formato do arquivo. O nome sugerido e o do PDF com a
    /// extensao nova (<c>nota-fiscal.docx</c>), que e o que o usuario espera ver.
    /// </remarks>
    /// <param name="format">Formato de destino da exportacao.</param>
    /// <param name="filePath">Identidade do PDF apresentado ao usuário, para sugerir nome e pasta.</param>
    /// <returns>O caminho escolhido, ou <c>null</c> quando o usuario cancela.</returns>
    string? SaveOfficeAs(OfficeExportFormat format, string? filePath);
}
