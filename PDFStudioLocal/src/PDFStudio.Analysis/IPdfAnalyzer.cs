using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Contrato de analise: transforma um arquivo PDF no modelo de objetos interno.
/// </summary>
/// <remarks>
/// E a porta de entrada da Fase 2. Nada depois dela le PDF diretamente: o
/// overlay (S09), a edicao (S11) e a exportacao (S21) consomem o
/// <see cref="PdfDocumentModel"/>.
/// </remarks>
public interface IPdfAnalyzer
{
    /// <summary>
    /// Analisa o documento inteiro.
    /// </summary>
    /// <param name="filePath">Caminho do PDF.</param>
    /// <param name="cancellationToken">
    /// Cancelamento cooperativo: a analise verifica entre paginas. Nao trava a
    /// UI quando a S09 abrir um PDF grande (contrato §4).
    /// </param>
    /// <returns>
    /// O modelo do documento. <b>Nunca lanca</b> por causa de um objeto
    /// estranho: o que falha vira <see cref="AnalysisDiagnostic"/> e o resto
    /// segue (regra 5 da S07).
    /// </returns>
    PdfDocumentModel Analyze(string filePath, CancellationToken cancellationToken = default);
}
