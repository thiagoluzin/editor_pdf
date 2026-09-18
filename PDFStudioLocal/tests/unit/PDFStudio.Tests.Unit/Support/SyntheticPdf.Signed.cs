using System.Text;

namespace PDFStudio.Tests.Unit.Support;

/// <summary>
/// A parte <b>assinada</b> do escritor sintético: um PDF com campo de
/// assinatura de verdade, no formato que o qpdf enxerga.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que um arquivo novo em vez de mexer no <c>SyntheticPdf.cs</c>.</b>
/// A classe é <c>partial</c> justamente para crescer por assunto; criar um
/// arquivo separado mantém o conflito de merge longe do escritor que várias
/// sessões já usam. Os membros <c>Write</c>, <c>Latin1</c> e <c>Stream</c> são
/// <c>private</c> da classe e continuam acessíveis aqui — é o mesmo tipo.
/// </para>
/// <para>
/// <b>Por que não é um PDF realmente assinado.</b> Não temos a chave privada de
/// ninguém, e fabricar uma assinatura válida seria justamente o que a S25
/// proíbe. O que este PDF tem é a <b>estrutura</b> de um documento assinado:
/// <c>/AcroForm</c> com <c>/SigFlags</c>, um widget <c>/FT /Sig</c> e o
/// dicionário <c>/Type /Sig</c> com <c>/ByteRange</c>. É o suficiente para
/// testar detecção e aviso, que é o escopo da sessão. O <c>/Contents</c> da
/// assinatura é um placeholder — a detecção olha a estrutura, não a validade
/// criptográfica (validar exigiria rede, o que a sessão proíbe).
/// </para>
/// </remarks>
internal static partial class SyntheticPdf
{
    /// <summary>
    /// Uma página com um campo de assinatura (<c>/FT /Sig</c>) e o dicionário
    /// <c>/Type /Sig</c> correspondente.
    /// </summary>
    /// <param name="width">Largura da página.</param>
    /// <param name="height">Altura da página.</param>
    /// <returns>Os bytes de um PDF com assinatura.</returns>
    public static byte[] BuildSignedPage(int width = 400, int height = 600) =>
        Write(
        [
            (1, Latin1(
                "<< /Type /Catalog /Pages 2 0 R " +
                "/AcroForm << /Fields [5 0 R] /SigFlags 3 >> >>")),
            (2, Latin1("<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
            (3, Latin1(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] " +
                "/Resources << >> /Contents 4 0 R /Annots [5 0 R] >>")),
            (4, Stream("<< /Length 1 >>", Latin1(" "))),
            (5, Latin1(
                "<< /Type /Annot /Subtype /Widget /FT /Sig " +
                "/Rect [0 0 0 0] /T (assinatura) /V 6 0 R >>")),
            (6, Latin1(
                "<< /Type /Sig /Filter /Adobe.PPKLite " +
                "/SubFilter /adbe.pkcs7.detached " +
                "/ByteRange [0 100000 120000 100000] /Contents <00> >>")),
        ]);
}
