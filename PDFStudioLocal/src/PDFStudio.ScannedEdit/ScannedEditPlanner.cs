using OpenCvSharp;
using PDFStudio.DocumentModel;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// Decide <b>quais</b> regiões de uma página escaneada são editáveis (S20).
/// </summary>
/// <remarks>
/// <para>
/// <b>Só SCANNED e MIXED.</b> Numa página DIGITAL o texto é vetorial: existe
/// operador <c>Tj</c> para editar e reescrever a foto da letra seria trocar um
/// texto selecionável por um desenho — pior em todos os sentidos (busca,
/// acessibilidade, zoom). Numa página VECTOR não há texto nenhum. A regra vive
/// aqui, num lugar só, e não na interface: o botão não decide o que é editável.
/// </para>
/// <para>
/// <b>A confiança é propagada, não filtrada.</b> Região com OCR ruim continua
/// editável (o usuário é quem sabe se quer tentar) mas sai com
/// <see cref="ScannedEditRegion.Warning"/> preenchido. Esconder a região seria
/// pior: ele veria o texto na tela e não entenderia por que não dá para clicar.
/// </para>
/// </remarks>
public static class ScannedEditPlanner
{
    /// <summary>
    /// Abaixo desta confiança a região sai com aviso.
    /// </summary>
    /// <remarks>
    /// 0,85 não é um número escolhido: é a faixa em que o reconhecedor da S19
    /// começa a trocar caractere parecido (<c>O</c>/<c>0</c>, <c>5</c>/<c>S</c>)
    /// na página sintética de português, onde a média fica em 0,99. O aviso
    /// existe para o caso em que o texto apagado e o texto que o usuário acha
    /// que está apagando já divergem.
    /// </remarks>
    public const double LowConfidenceThreshold = 0.85;

    /// <summary>Planeja as regiões editáveis da página.</summary>
    /// <param name="classification">Classificação da página (S08).</param>
    /// <param name="page">Resultado do OCR da página (S19).</param>
    /// <param name="images">
    /// Imagens da página. A que tiver as <b>mesmas dimensões</b> do bitmap
    /// reconhecido é a que contém o texto — as outras são logos, carimbos e
    /// assinaturas.
    /// </param>
    /// <param name="pageRotation">
    /// O <c>/Rotate</c> da página (<c>PageModel.Rotation</c>): 0, 90, 180 ou 270.
    /// <b>Obrigatório</b>, e não opcional: um padrão <c>0</c> é um portão que o
    /// próximo chamador esquece em silêncio — foi assim que o defeito nasceu.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>Por que a resolução tem de bater (armadilha central desta sessão).</b>
    /// O OCR trabalha num bitmap renderizado da página; a imagem do PDF tem a
    /// <i>sua</i> grade de amostras. Se as duas não forem a mesma, a caixa do OCR
    /// (com erro de ±1 px na escala do render) vira ±3 px na escala da imagem num
    /// scan de 300 dpi reconhecido a 200 dpi — e o que sobra é uma fatia do
    /// caractere antigo. A 200% de zoom isso é o "fantasma" que a Definição de
    /// pronto proíbe. Então a sessão <b>exige</b> que o OCR tenha rodado na
    /// resolução da imagem e recusa com o motivo na mão em vez de escalar a
    /// máscara e entregar um resultado quase bom.
    /// </para>
    /// <para>
    /// <b>A tolerância é de 1 px, não de 1%.</b> Renderizar na resolução nativa
    /// passa por um arredondamento de ponto flutuante (<c>largura × dpi / 72</c>),
    /// que erra no máximo um pixel. Um por cento numa página de 2500 px seriam
    /// 25 px — folga suficiente para aceitar um OCR feito a 200 dpi por engano.
    /// </para>
    /// <para>
    /// <b>Mesma dimensão NÃO é mesma grade (S20a).</b> A dimensão é condição
    /// <i>necessária</i> para "o bitmap reconhecido é a grade de amostras da
    /// imagem" e <b>não</b> é suficiente: ela não diz nada sobre <i>orientação</i>.
    /// O bitmap do PDFium é a <b>vista exibida</b> (o <c>/Rotate</c> já aplicado —
    /// é o que <c>IPdfDocument.GetPageSize</c> devolve), e o XObject está no
    /// espaço do <b>conteúdo</b>. Numa página com <c>/Rotate 180</c> as dimensões
    /// coincidem, o portão por dimensão aceita, a máscara cai <b>espelhada</b> e a
    /// gravação escreve a fotografia inteira girada — medido na revisão da S20,
    /// com o bitmap renderizado voltando como XObject sem edição: 100,00 % igual
    /// ao giro de 180°, com o prefixo do arquivo byte-idêntico (não é o gravador,
    /// é o espaço de coordenadas). Com imagem <b>quadrada</b> o mesmo acontece em
    /// <c>/Rotate 90</c>, porque 600×600 não muda de tamanho ao girar.
    /// </para>
    /// <para>
    /// <b>Por que recusar em vez de converter.</b> Levar a região e a máscara do
    /// espaço exibido para o do XObject e devolver as amostras na grade certa é
    /// possível, mas é <i>feature</i>: passa a aceitar uma classe de documento
    /// que hoje é recusada, e a camada pesquisável da S19 precisaria de <c>Tm</c>
    /// para representar texto girado (o record atual só sabe texto horizontal).
    /// O que não é aceitável é o meio-termo de hoje — aceitar e corromper o
    /// arquivo do usuário em silêncio. Recusar é estritamente melhor.
    /// </para>
    /// </remarks>
    public static ScannedPagePlan Plan(
        PageClassification classification,
        OcrPage page,
        IReadOnlyList<ImageObject> images,
        int pageRotation)
    {
        ArgumentNullException.ThrowIfNull(classification);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(images);

        if (!SupportsRegionEditing(classification.Kind))
        {
            return new ScannedPagePlan(
                classification.Kind,
                false,
                $"A pagina e {classification.Kind}: a edicao por reconstrucao de regiao vale para " +
                "pagina SCANNED ou MIXED (imagem com texto dentro). Em pagina digital o texto e " +
                "vetorial e deve ser editado como texto.",
                []);
        }

        // O portao da rotacao vem ANTES do casamento de imagem de proposito: com
        // /Rotate 90 e imagem retangular a comparacao de dimensao tambem recusa,
        // mas com a mensagem errada (manda renderizar na resolucao da imagem, que
        // ja estava certa) — e com imagem quadrada nem recusa.
        if (pageRotation != 0)
        {
            return new ScannedPagePlan(
                classification.Kind,
                false,
                PaginaRotacionada(pageRotation),
                []);
        }

        var imagem = MatchImage(page, images);
        if (imagem is null)
        {
            return new ScannedPagePlan(
                classification.Kind,
                false,
                SemImagemCorrespondente(page, images),
                []);
        }

        if (!imagem.CanReplaceInPlace)
        {
            var porque = imagem.IsInline
                ? "a imagem e inline (BI/ID/EI): nao ha XObject para redefinir."
                : imagem.InsideFormXObject
                    ? "a imagem esta dentro de um Form XObject, compartilhado por varias paginas."
                    : "a imagem nao tem objeto indireto.";

            return new ScannedPagePlan(
                classification.Kind,
                false,
                $"Nao da para editar esta pagina: {porque}",
                []);
        }

        var regioes = new List<ScannedEditRegion>(page.Objects.Count);
        foreach (var objeto in page.Objects)
        {
            var poligono = Polygon(objeto, page.BitmapWidth, page.BitmapHeight);
            if (poligono.Length < 3)
            {
                continue;
            }

            var bounds = Cv2.BoundingRect(poligono);
            regioes.Add(new ScannedEditRegion(
                objeto,
                imagem,
                poligono,
                bounds,
                EditCapability.Ocr,
                objeto.Confidence,
                WarningFor(objeto)));
        }

        var motivo = regioes.Count == 0
            ? "A pagina e SCANNED/MIXED mas o OCR nao reconheceu nenhuma linha; rode o OCR antes de editar."
            : $"{regioes.Count} regiao(oes) editaveis.";

        return new ScannedPagePlan(classification.Kind, true, motivo, regioes);
    }

    /// <summary>
    /// A imagem cuja grade de amostras é a do bitmap reconhecido.
    /// </summary>
    /// <remarks>
    /// O critério é a dimensão, e não a posição: numa página escaneada a imagem
    /// do scan ocupa a página inteira e qualquer logo também está <i>dentro</i>
    /// dela. A dimensão é o que a correlaciona com o resultado do OCR — e é o
    /// mesmo critério que a S19 usa para saber em que bitmap reconheceu.
    /// </remarks>
    private static ImageObject? MatchImage(OcrPage page, IReadOnlyList<ImageObject> images)
    {
        foreach (var imagem in images)
        {
            if (Math.Abs(imagem.WidthInSamples - page.BitmapWidth) <= TolerancePx
                && Math.Abs(imagem.HeightInSamples - page.BitmapHeight) <= TolerancePx)
            {
                return imagem;
            }
        }

        return null;
    }

    /// <summary>
    /// Motivo da recusa quando a página tem <c>/Rotate</c> diferente de zero.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A mensagem diz <b>a causa</b> (dois espaços de coordenadas), <b>a
    /// consequência</b> (região espelhada e fotografia girada) e <b>a regra</b>
    /// (só vale em página sem <c>/Rotate</c>). O número entra porque "esta página
    /// está girada" não ajuda quem tem dez páginas e precisa saber qual — e é o
    /// mesmo cuidado das outras recusas desta sessão, que listam as duas
    /// dimensões em vez de dizer "a resolução não bate".
    /// </para>
    /// <para>
    /// <b>Não promete atalho que não existe.</b> Mandar "endireitar a página" sem
    /// dizer como, ou apontar para um comando que não foi medido neste caminho,
    /// seria trocar uma recusa honesta por uma instrução que pode não funcionar.
    /// </para>
    /// </remarks>
    private static string PaginaRotacionada(int rotation) =>
        $"A pagina tem /Rotate {rotation}: o OCR reconhece sobre a pagina EXIBIDA (ja girada) e a " +
        "imagem do arquivo esta no espaco do conteudo. Com os dois espacos diferentes, a regiao " +
        "editada sairia espelhada e a fotografia inteira seria gravada girada. A edicao por " +
        "regiao so vale em pagina sem /Rotate.";

    /// <summary>
    /// Motivo da recusa quando nenhuma imagem bate com o bitmap reconhecido.
    /// </summary>
    /// <remarks>
    /// A mensagem lista as dimensões <b>das duas pontas</b>. Sem os números, o
    /// usuário lê "rode o OCR na resolução da imagem" e não tem como saber qual é
    /// essa resolução nem o que ele rodou por engano.
    /// </remarks>
    private static string SemImagemCorrespondente(OcrPage page, IReadOnlyList<ImageObject> images)
    {
        var reconhecido = $"{page.BitmapWidth}x{page.BitmapHeight}";

        if (images.Count == 0)
        {
            return $"A pagina nao tem imagem nenhuma: o OCR reconheceu um bitmap de {reconhecido} px, " +
                "mas nao ha XObject de imagem para editar.";
        }

        var existentes = string.Join(
            ", ", images.Select(i => $"{i.WidthInSamples}x{i.HeightInSamples}"));

        return $"O OCR rodou sobre um bitmap de {reconhecido} px e as imagens da pagina tem {existentes} px. " +
            "A edicao por regiao precisa das duas na MESMA resolucao: rodar o OCR num bitmap menor " +
            "deixa o erro da caixa maior que o antialiasing, e sobra fantasma do texto antigo. " +
            "Renderize a pagina na resolucao da imagem e rode o OCR de novo.";
    }

    /// <summary>
    /// Diferença de dimensão tolerada entre o bitmap reconhecido e a imagem.
    /// </summary>
    /// <remarks>Um pixel: o erro de arredondamento de renderizar na resolução nativa.</remarks>
    public const int TolerancePx = 1;

    /// <summary>Verdadeiro para as classificações em que a edição faz sentido.</summary>
    public static bool SupportsRegionEditing(PageKind kind) =>
        kind is PageKind.Scanned or PageKind.Mixed;

    /// <summary>
    /// Contorno da região, preso ao bitmap.
    /// </summary>
    /// <remarks>
    /// Cai para a caixa <c>X/Y/Width/Height</c> quando o quadrilátero do OCR é
    /// degenerado (todos os cantos iguais). Isso acontece em resultado vindo de
    /// outra fonte que não a S19 — um OCR externo que só preencheu a caixa — e
    /// recusar a região seria pior que usar a informação que existe.
    /// </remarks>
    internal static Point[] Polygon(OCRObject objeto, int largura, int altura)
    {
        var quad = objeto.Quad;
        var cantos = new[]
        {
            quad.TopLeft, quad.TopRight, quad.BottomRight, quad.BottomLeft,
        };

        var distintos = cantos
            .Select(c => (X: (int)Math.Round(c.X), Y: (int)Math.Round(c.Y)))
            .Distinct()
            .Count();

        var pontos = distintos >= 3
            ? cantos.Select(c => new Point((int)Math.Round(c.X), (int)Math.Round(c.Y)))
            : [
                new Point((int)Math.Round(objeto.X), (int)Math.Round(objeto.Y)),
                new Point((int)Math.Round(objeto.X + objeto.Width), (int)Math.Round(objeto.Y)),
                new Point((int)Math.Round(objeto.X + objeto.Width), (int)Math.Round(objeto.Y + objeto.Height)),
                new Point((int)Math.Round(objeto.X), (int)Math.Round(objeto.Y + objeto.Height)),
            ];

        return [.. pontos.Select(p => new Point(
            Math.Clamp(p.X, 0, Math.Max(0, largura - 1)),
            Math.Clamp(p.Y, 0, Math.Max(0, altura - 1))))];
    }

    private static string? WarningFor(OCRObject objeto)
    {
        if (string.IsNullOrWhiteSpace(objeto.Text))
        {
            return "o OCR nao reconheceu texto nesta regiao.";
        }

        if (objeto.Confidence < LowConfidenceThreshold)
        {
            // Numero com cultura invariante, como no resto do projeto: em pt-BR
            // o separador decimal e a virgula, e "confianca 0,62" no meio de uma
            // frase vira duas coisas lidas de uma vez.
            var confianca = objeto.Confidence.ToString(
                "0.00", System.Globalization.CultureInfo.InvariantCulture);

            return $"confianca do OCR {confianca}: o resultado pode nao ficar perfeito " +
                   "— confira o texto reconhecido antes de confirmar.";
        }

        return null;
    }
}
