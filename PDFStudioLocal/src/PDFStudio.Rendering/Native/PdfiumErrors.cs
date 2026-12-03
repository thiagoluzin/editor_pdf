using PDFStudio.Core.Pdf;

namespace PDFStudio.Rendering.Native;

/// <summary>
/// Traduz o codigo de erro global do PDFium para excecoes tipadas do dominio.
/// </summary>
internal static class PdfiumErrors
{
    internal static Exception Create(string operation)
    {
        var code = PdfiumNative.FPDF_GetLastError();

        return code switch
        {
            // Senha ausente ou incorreta: nunca tentamos contornar.
            PdfiumNative.FPDF_ERR_PASSWORD => new PdfPasswordException(
                $"{operation}: o PDF esta protegido por senha."),

            // Esquema de seguranca que o PDFium nao implementa.
            PdfiumNative.FPDF_ERR_SECURITY => new PdfUnsupportedException(
                "Este PDF usa um método de proteção incompatível com o leitor. " +
                "Peça ao remetente uma cópia protegida por senha padrão de PDF ou use o leitor indicado pelo emissor."),

            // Conteudo da pagina ilegivel.
            PdfiumNative.FPDF_ERR_PAGE => new PdfCorruptedException(
                $"{operation}: pagina inexistente ou com conteudo ilegivel (codigo {PdfiumNative.FPDF_ERR_PAGE})."),

            // Arquivo ausente/ilegivel ou formato invalido.
            PdfiumNative.FPDF_ERR_FILE => new PdfCorruptedException(
                $"{operation}: arquivo nao encontrado ou nao pode ser lido (codigo {PdfiumNative.FPDF_ERR_FILE})."),

            PdfiumNative.FPDF_ERR_FORMAT => new PdfCorruptedException(
                $"{operation}: arquivo nao e um PDF valido (codigo {PdfiumNative.FPDF_ERR_FORMAT})."),

            _ => new PdfCorruptedException(
                $"{operation}: falha desconhecida do PDFium (codigo {code})."),
        };
    }
}
