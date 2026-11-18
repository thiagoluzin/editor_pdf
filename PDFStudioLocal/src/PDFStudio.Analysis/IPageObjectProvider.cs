using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Fonte do modelo de objetos por pagina usada pela UI.
/// </summary>
/// <remarks>
/// <para>
/// Irmao do <see cref="IPageTextProvider"/>, e pela mesma razao: o viewer nao
/// quer saber se o modelo veio do <c>PdfAnalyzer</c> na abertura do documento,
/// de um cache ou de um teste. Ele quer os objetos de texto de uma pagina.
/// </para>
/// <para>
/// <b>Por que nao passar o <see cref="PdfDocumentModel"/> inteiro:</b> o overlay
/// da S09 precisa de <b>uma pagina</b> por vez, e so das paginas que o painel
/// virtualizado realizou (armadilha nº 6). Um contrato de pagina unica deixa essa
/// restricao explicita em vez de convidar a UI a varrer o documento.
/// </para>
/// <para>
/// <b>Espaco de coordenadas:</b> os <c>Quad</c> dos objetos ja vem no
/// <b>espaco exibido</b> (rotacao aplicada) — ver <c>TextObject</c>. Quem
/// converte para pixels e a <c>PageGeometry</c> montada com rotacao zero sobre o
/// tamanho exibido; ver <c>TextObjectHitTester.DisplayGeometry</c>.
/// </para>
/// </remarks>
public interface IPageObjectProvider
{
    /// <summary>Modelo da pagina, ou <c>null</c> quando a pagina nao esta disponivel.</summary>
    PageModel? GetPageModel(int pageIndex);

    /// <summary>Total de paginas do documento.</summary>
    int PageCount { get; }
}

/// <summary>
/// Adaptador de <see cref="PdfDocumentModel"/> para <see cref="IPageObjectProvider"/>.
/// </summary>
/// <remarks>
/// O modelo do analyzer traz <b>todas</b> as paginas; este adaptador so expoe a
/// consulta por indice, que e o que a UI consome. Uma consulta fora do intervalo
/// devolve <c>null</c> em vez de lancar: durante a rolagem o viewer pode pedir
/// uma pagina que o documento ainda nao tem.
/// </remarks>
public sealed class PdfDocumentObjectProvider : IPageObjectProvider
{
    private readonly PdfDocumentModel _document;

    public PdfDocumentObjectProvider(PdfDocumentModel document) =>
        _document = document ?? throw new ArgumentNullException(nameof(document));

    /// <summary>Modelo completo do documento subjacente a este provedor.</summary>
    public PdfDocumentModel Document => _document;

    public int PageCount => _document.PageCount;

    public PageModel? GetPageModel(int pageIndex) =>
        pageIndex >= 0 && pageIndex < _document.Pages.Count ? _document.Pages[pageIndex] : null;
}
