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
}
