using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Classifica uma pagina (DIGITAL / SCANNED / MIXED / VECTOR / FORM /
/// TABLE_HEAVY / BLANK / UNKNOWN) a partir do que a S07 extraiu.
/// </summary>
/// <remarks>
/// E isto que decide se o OCR sera necessario. A interface e pura de proposito:
/// <c>Classify</c> nao toca em disco, nao abre o PDF de novo e nao depende de
/// estado — a mesma <see cref="PageModel"/> tem que dar sempre a mesma classe.
/// </remarks>
public interface IPageClassifier
{
    /// <summary>Classifica uma pagina. Nunca lanca: falha vira <see cref="PageKind.Unknown"/>.</summary>
    PageClassification Classify(PageModel page);
}
