namespace PDFStudio.Office;

/// <summary>Uma pagina rasterizada, pronta para entrar no DOCX como imagem.</summary>
/// <param name="Bytes">PNG da pagina inteira.</param>
/// <param name="WidthPt">Largura da pagina em pontos.</param>
/// <param name="HeightPt">Altura da pagina em pontos.</param>
public sealed record LayoutPageImage(byte[] Bytes, double WidthPt, double HeightPt);

/// <summary>
/// De onde o modo Fidelidade tira a imagem da pagina.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que uma interface, e nao uma referencia ao PDFium.</b> Rasterizar e
/// trabalho do <c>PDFStudio.Rendering</c>, e o PDFium e uma DLL nativa com
/// estado global (<c>PdfiumLibrary.Gate</c>). Se o exportador chamasse o PDFium
/// direto, todo teste de DOCX — inclusive os que so conferem a ordem dos
/// paragrafos — passaria a carregar a nativa. Com a interface, quem rasteriza e
/// o <see cref="PdfiumPageImageSource"/> e o teste entrega uma imagem conhecida,
/// de tamanho conhecido, sem abrir PDF nenhum.
/// </para>
/// <para>
/// <b>Sem fonte de imagem, o modo Fidelidade degrada, nao mente.</b> A pagina
/// cai para o caminho de texto e o relatorio registra o aviso. Uma pagina em
/// branco no lugar do scan seria pior que o texto ruim.
/// </para>
/// </remarks>
public interface IPageImageSource
{
    /// <summary>Renderiza a pagina; falso quando nao ha como (sem fonte, pagina inexistente).</summary>
    bool TryGetPageImage(int pageIndex, out LayoutPageImage image);
}
