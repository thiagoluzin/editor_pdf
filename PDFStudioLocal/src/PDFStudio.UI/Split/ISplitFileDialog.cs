namespace PDFStudio.UI.Split;

/// <summary>
/// Diálogos de arquivo necessários para a tela de divisão de PDF, sem
/// acoplar <c>PDFStudio.UI</c> ao WPF concreto.
/// </summary>
public interface ISplitFileDialog
{
    /// <summary>Escolhe o PDF de origem a dividir.</summary>
    string? OpenSourcePdf();
    IReadOnlyList<string>? SelectPdfs() => null;

    /// <summary>Escolhe a pasta de destino para as partes geradas.</summary>
    string? SelectOutputFolder();
}
