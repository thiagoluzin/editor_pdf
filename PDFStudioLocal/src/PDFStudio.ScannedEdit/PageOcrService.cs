using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using PDFStudio.OCR;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// O veredito de rodar (ou recusar) o OCR de uma pagina escaneada (S20b).
/// </summary>
/// <param name="Ok">Falso quando a recusa veio ANTES do render e do gasto.</param>
/// <param name="Motivo">
/// Sempre preenchido. Na recusa, a causa com os numeros; no sucesso, o que foi
/// feito (dpi, dimensoes, confianca) — o mesmo motivo e o que a tela mostra.
/// </param>
/// <param name="Ocr">O resultado do reconhecimento, quando <see cref="Ok"/>.</param>
/// <param name="Plano">A decisão do <see cref="ScannedEditPlanner"/> sobre a pagina.</param>
/// <param name="Camada">A camada pesquisavel da pagina, quando ha texto reconhecido.</param>
/// <remarks>
/// <b>Recusas sao resultado, nao excecao.</b> Sem modelos, pagina sem imagem,
/// grade que nao fecha, rotacao, pagina digital, OCR vazio: tudo volta aqui com
/// o <see cref="Motivo"/> preenchido — e a tela so mostra. Uma recusa que chega
/// como <c>InvalidOperationException</c> atras da Thread da UI e um dialogo de
/// erro generico esperando para acontecer.
/// </remarks>
public sealed record PageOcrOutcome(
    bool Ok,
    string Motivo,
    OcrPage? Ocr = null,
    ScannedPagePlan? Plano = null,
    SearchablePageText? Camada = null);

/// <summary>
/// Roda o OCR de <b>uma</b> pagina na resolucao da imagem dela (S20b, tarefa 3).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que mora no motor e nao na UI.</b> <c>PDFStudio.UI</c> e
/// <c>PDFStudio.App</c> sao <c>net10.0-windows</c> e a suíte e <c>net10.0</c>:
/// decisao que ficar na tela nao tem teste. Aqui a decisão e testavel e a UI
/// <i>liga e notifica</i> — o mesmo recorte da S18 (o painel so mostra) e da
/// S08 (o classificador decide, a barra de status exibe).
/// </para>
/// <para>
/// <b>Como o render entra sem amarrar o serviço ao PDFium.</b>
/// <c>IPdfDocument.RenderPage</c> vive em <c>PDFStudio.Rendering</c>, que
/// este projeto nao referencia (e nao deve: o ScannedEdit e a orquestracao da
/// edicao, nao o render). O delegado <see cref="RenderPage"/> recebe a escala e
/// devolve o bitmap — em producao e o metodo do documento aberto; em teste e um
/// lambda que desenha. A regra "um render so, na grade da imagem" vale para os
/// dois: o planejador recusa bitmap que nao fecha na grade (tolerancia de 1 px).
/// </para>
/// <para>
/// <b>A ordem dos portoes e o orcamento.</b> Recusa barata primeiro (sem
/// classificacao, grade que nao fecha — aritmetica pura), so entao o render
/// (que custa segundos e dezenas de MB) e o OCR. Inverter a ordem faz a janela
/// gastar 33 MB para devolver uma recusa que a aritmetica ja sabia.
/// <see cref="ScannedEditPlanner.Plan"/> continua sendo a autoridade final e
/// roda DEPOIS do reconhecimento — inclusive a recusa de pagina digital custa
/// um OCR, e e de proposito: a regra de editabilidade mora num lugar so (S09).
/// </para>
/// </remarks>
public sealed class PageOcrService
{
    /// <summary>
    /// Renderiza a pagina na escala pedida (pixels por ponto, 1,0 = 72 dpi).
    /// </summary>
    /// <remarks>
    /// O bitmap devolvido e <b>dono</b> do chamador (<see cref="IDisposable"/>),
    /// igual ao contrato de <c>IPdfDocument.RenderPage</c> — e o serviço descarta
    /// o dele, que num scan de 300 dpi vale ~33 MB.
    /// </remarks>
    public delegate SkiaSharp.SKBitmap RenderDelegate(double escala, CancellationToken ct);

    /// <summary>Motor de reconhecimento (S19). Um por documento, nao por pagina.</summary>
    private readonly IOcrEngine _engine;

    /// <summary>
    /// Pre-processamento aplicado antes do reconhecimento, ou <c>null</c>.
    /// </summary>
    /// <remarks>
    /// <b>T7 da S20b.</b> O <see cref="ImagePreprocessPanel"/> da S18 escolhe
    /// <see cref="PreprocessOptions"/>; este campo e a amarracao — o que a tela
    /// escolheu e o que entra no <c>Recognize</c>, nao um segundo caminho de
    /// pre-processamento.
    /// </remarks>
    private readonly PreprocessOptions? _preprocessamento;

    public PageOcrService(IOcrEngine engine, PreprocessOptions? preprocessamento = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _preprocessamento = preprocessamento;
    }

    /// <summary>
    /// Roda o OCR da pagina e devolve a camada pesquisavel junto do plano.
    /// </summary>
    /// <param name="pagina">Modelo da pagina (S08/S09), com <c>Rotation</c> e imagens.</param>
    /// <param name="classificacao">Classificacao da pagina (S08). <c>null</c> e recusa com motivo.</param>
    /// <param name="render">O render da pagina (ver <see cref="RenderDelegate"/>).</param>
    /// <param name="ct">Cancelamento: aborta entre portoes e durante o reconhecimento.</param>
    public PageOcrOutcome Executar(
        PageModel pagina,
        PageClassification? classificacao,
        RenderDelegate render,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pagina);
        ArgumentNullException.ThrowIfNull(render);

        ct.ThrowIfCancellationRequested();

        // Portao 1: sem classificacao nao ha o que decidir. Recusar com motivo e
        // honesto; inferir "SCANNED" por ter imagem e regra de editabilidade na
        // mao errada (S09: quem decide e o classificador).
        if (classificacao is null)
        {
            return new PageOcrOutcome(
                false,
                "a classificacao da pagina ainda nao chegou (S08); nao ha como decidir " +
                "se a pagina e escaneada antes do OCR terminar.");
        }

        var planoRaster = OcrRasterPlan.Escolher(pagina, pagina.ImageObjects);
        if (!planoRaster.Ok)
        {
            return new PageOcrOutcome(false, planoRaster.Motivo);
        }

        // Portao 2: a resolucao tem de fechar na grade da imagem ANTES do gasto.
        // Renderizar 33 MB para o planejador recusar por 8 px e o pior desenho.
        if (!planoRaster.BateComAGrade)
        {
            return new PageOcrOutcome(
                false,
                $"renderizar a pagina {pagina.PageIndex} na escala da imagem produz " +
                $"{planoRaster.LarguraEsperada}x{planoRaster.AlturaEsperada} px, mas a grade da " +
                $"imagem e {planoRaster.Imagem!.WidthInSamples}x{planoRaster.Imagem.HeightInSamples} " +
                "(tolerancia de 1 px); o OCR teria de rodar na resolucao da imagem.");
        }

        ct.ThrowIfCancellationRequested();

        // UM render, na grade da imagem — o mesmo bitmap vai para o reconhecedor.
        // Um segundo render (para "comparar") diverge por 1 px e e exatamente o
        // que a tolerancia pega (armadilha 1 da S20b).
        using var bitmap = render(planoRaster.Escala, ct);

        ct.ThrowIfCancellationRequested();

        var ocr = _engine.Recognize(bitmap, pagina.PageIndex, _preprocessamento, ct);

        // Portao 3: pagina que o OCR nao leu nada nao entra no fluxo de edicao.
        // Nao e falha (a S19 classifica de proposito pagina em branco com
        // HasText = false) — e a edicao de pagina em branco nao tem o que editar.
        if (!ocr.HasText)
        {
            return new PageOcrOutcome(
                false,
                $"o OCR nao reconheceu texto nenhum na pagina {pagina.PageIndex} " +
                $"({planoRaster.LarguraEsperada}x{planoRaster.AlturaEsperada} px, " +
                $"{planoRaster.Escala * 72:0} dpi); pagina em branco ou ilegivel.");
        }

        // O planejador decide o que e editavel — inclusive a recusa por rotacao,
        // com o numero, e por classe de pagina. A UI nao repete a regra.
        var plano = ScannedEditPlanner.Plan(classificacao, ocr, pagina.ImageObjects, pagina.Rotation);

        var camada = SearchableTextLayerBuilder.FromOcr(
            ocr, pagina.WidthPt, pagina.HeightPt);

        return new PageOcrOutcome(
            true,
            $"OCR da pagina {pagina.PageIndex + 1} a {planoRaster.Escala * 72:0} dpi " +
            $"({planoRaster.LarguraEsperada}x{planoRaster.AlturaEsperada} px): " +
            $"{ocr.Objects.Count} linha(s), confianca media {ocr.MeanConfidence * 100:0}%.",
            ocr,
            plano,
            camada);
    }
}
