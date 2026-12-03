using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Decide qual <see cref="ImageObject"/> esta sob um ponto da tela, e traduz o
/// quadrilatero desenhado da imagem para pixels de dispositivo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 1 da S09, agora do lado da imagem.</b> A imagem e desenhada
/// como o <b>quadrado unitario</b> transformado pela <see cref="ImageObject.Ctm"/>.
/// Com um <c>cm</c> rotacionado ou cisalhado a area desenhada e um
/// <b>paralelogramo</b> e a caixa alinhada aos eixos (<see
/// cref="ImageObject.BoundingBox"/>) o cobre <i>por fora</i>. Testar por caixa
/// alinhada selecionaria a imagem num ponto onde ela nao esta desenhada — o
/// mesmo defeito que a S09 mediu no texto em diagonal, onde o AABB cobria
/// <b>4,29x</b> a area do bloco.
/// </para>
/// <para>
/// <b>O corpus nao distingue os dois casos.</b> Medido em 2026-09-15: nos quatro
/// casos com imagem (<c>hard-08</c> duas, <c>hard-15</c>, <c>hard-11</c>) o
/// quadrilatero pela CTM coincide com a <c>BoundingBox</c> dentro de 0,5 pt,
/// porque todo <c>cm</c> sintetico e alinhado aos eixos. A diferenca so aparece
/// com <c>cm</c> rotacionado, e por isso existe um teste que constroi esse
/// <c>cm</c> em vez de esperar que o corpus o tenha.
/// </para>
/// <para>
/// <b>Nao ha conta de zoom nem de rotacao aqui.</b> Quem converte e
/// <see cref="PageGeometry"/>, pela <see cref="TextObjectHitTester.DisplayGeometry"/>.
/// O <see cref="ImageObject"/> ja esta no espaco <b>exibido</b> da pagina, a
/// mesma convencao do <see cref="TextObject"/>.
/// </para>
/// </remarks>
public static class ImageObjectHitTester
{
    /// <summary>
    /// O quadrilatero que a imagem <b>desenha</b>, no espaco exibido da pagina.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Imagem intocada: os cantos saem do quadrado unitario pela
    /// <see cref="ImageObject.Ctm"/></b> — a matriz efetiva do desenho, que ja
    /// contem o <c>cm</c> da propria imagem, todo <c>cm</c> externo e a rotacao
    /// da pagina. A ordem dos cantos segue a convencao de
    /// <see cref="ModelQuad"/>: <c>P0</c> topo-esquerda, <c>P1</c> topo-direita,
    /// <c>P2</c> base-direita, <c>P3</c> base-esquerda. No espaco da imagem a
    /// origem fica na base-esquerda, entao <c>P0</c> e o canto <c>(0,1)</c>.
    /// </para>
    /// <para>
    /// <b>Imagem ja movida ou redimensionada: os cantos saem de
    /// <see cref="ImageObject.CurrentBounds"/>.</b> <see cref="ImageObject.Ctm"/>
    /// e <c>init</c>-only e descreve a caixa <i>do arquivo</i>: ela nao muda
    /// quando o gesto muda a caixa. Desenhar pelo <c>Ctm</c> depois de um arrasto
    /// deixa a moldura parada onde a imagem estava — e, pior, a <b>zona de
    /// pega</b> tambem fica la, entao o clique seguinte acerta a imagem no lugar
    /// errado. Medido na captura da S14c: depois de mover a imagem de (20,40)
    /// para (70,40), a moldura continuava em x=20 e o arrasto seguinte na alca
    /// nova nao pegou nada (desselecionou).
    /// </para>
    /// <para>
    /// <b>Esta e a unica formula de geometria de imagem desta sessao.</b> O
    /// overlay desenha este mesmo quadrilatero e o hit-test usa este mesmo
    /// quadrilatero: se cada um tivesse a sua conta, o clique erraria o objeto
    /// que esta na tela (armadilha nº 1 da S09).
    /// </para>
    /// <para>
    /// <b>O que o corpus nao prova.</b> Com um <c>cm</c> girado a area desenhada
    /// e um paralelogramo, e a caixa corrente (alinhada) nao o descreve: um
    /// redimensionamento nessa imagem ja parte de uma caixa alinhada. Nenhum
    /// arquivo do corpus tem <c>cm</c> girado nem imagem com rotacao de pagina,
    /// entao isso e limite declarado, nao comportamento medido.
    /// </para>
    /// </remarks>
    public static ModelQuad DisplayQuad(ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(image);

        // Bloco novo (S14d) sai da caixa, SEMPRE — nunca da `Ctm`. Ele nao esta no
        // arquivo: nao tem `cm` capturado nem CTM de pagina, entao `Ctm` e a
        // identidade e o quadrilatero seria o quadrado unitario `(0,0)-(1,1)` —
        // um ponto no canto inferior esquerdo da folha. O sintoma e cruel: o
        // bloco "existe", a gravacao o escreve na caixa certa, e na tela nao
        // aparece nada (a nao ser um risco de 1 pt no canto).
        if (image.IsInserted || image.IsMovedOrResized && !image.HasLocalizedDraw)
        {
            return ModelQuad.FromBoundsTopLeft(image.CurrentBounds);
        }

        var m = image.DisplayTransform(image.CurrentBounds);
        return new ModelQuad(
            Aplicar(m, 0, 1),
            Aplicar(m, 1, 1),
            Aplicar(m, 1, 0),
            Aplicar(m, 0, 0));
    }

    /// <summary>
    /// Imagem sob o ponto informado, em <b>pixels de dispositivo</b>, ou
    /// <c>null</c> quando o ponto cai no vazio.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Ponto-dentro-do-quadrilatero</b>, nunca ponto-dentro-do-AABB.
    /// </para>
    /// <para>
    /// <b>Havendo mais de uma imagem sob o ponto, vence a ultima da lista.</b> A
    /// lista vem na ordem do leitor (<see cref="ImageObject.ImageIndex"/>) e o
    /// que e desenhado por ultimo fica por cima — mesma convencao do
    /// <see cref="TextObjectHitTester"/>. Ordem <i>entre</i> imagens e texto e
    /// outra decisao e mora em <see cref="PageObjectHitTester"/>, porque exige
    /// comparar as duas listas.
    /// </para>
    /// <para>
    /// <b>Imagem apagada nao e selecionavel.</b> Depois de <c>Delete</c> ela sai
    /// do PDF salvo; continuar respondendo ao clique deixaria o usuario
    /// selecionar um retangulo sobre um vazio.
    /// </para>
    /// <para>
    /// <b>Blocos novos (S14d) entram na varredura, e na frente.</b>
    /// <see cref="PageModel.InsertedImageObjects"/> e a lista do que o usuario
    /// inseriu e ainda nao foi gravado. Ela e varrida <b>antes</b> de
    /// <see cref="PageModel.ImageObjects"/> porque o bloco novo e anexado ao
    /// <c>/Contents</c> no Save, logo e pintado por ultimo — a mesma regra de
    /// "quem desenha depois fica por cima" que <see cref="PageObjectHitTester"/>
    /// aplica entre imagem e texto. Sem isto, inserir uma imagem e clicar nela
    /// selecionaria a imagem que estiver embaixo.
    /// </para>
    /// </remarks>
    public static ImageObject? HitTest(PageModel page, PageGeometry geometry, double xPx, double yPx)
    {
        ArgumentNullException.ThrowIfNull(page);

        var point = geometry.ToPoints(xPx, yPx);

        // Os blocos novos vem PRIMEIRO porque sao desenhados por ULTIMO: a
        // gravacao anexa um content stream novo ao `/Contents` da pagina, e em PDF
        // quem pinta depois fica por cima. Um bloco novo inserido sobre uma imagem
        // do arquivo tem de ser o selecionado no ponto em que os dois se cobrem —
        // senao o usuario insere uma imagem, clica nela, e seleciona a de baixo.
        for (var i = page.InsertedImageObjects.Count - 1; i >= 0; i--)
        {
            var inserida = page.InsertedImageObjects[i];
            if (inserida.IsDeleted)
            {
                continue;
            }

            if (DisplayQuad(inserida).Contains(point.X, point.Y))
            {
                return inserida;
            }
        }

        for (var i = page.ImageObjects.Count - 1; i >= 0; i--)
        {
            var image = page.ImageObjects[i];
            if (image.IsDeleted)
            {
                continue;
            }

            if (DisplayQuad(image).Contains(point.X, point.Y))
            {
                return image;
            }
        }

        return null;
    }

    /// <summary>
    /// Os quatro cantos do quadrilatero em pixels de dispositivo.
    /// </summary>
    /// <remarks>
    /// <b>Delega para o conversor do texto de proposito.</b> A conversao
    /// modelo&nbsp;→&nbsp;dispositivo e uma so (<see cref="PageGeometry.ToPixels"/>)
    /// e ja esta encapsulada em <see cref="TextObjectHitTester.DeviceCorners"/>,
    /// que recebe um <see cref="ModelQuad"/> generico. Duplicar a chamada aqui
    /// criaria um segundo caminho para a mesma conta — e a armadilha nº 1 da S09
    /// e exatamente "duas formulas para a mesma coordenada".
    /// </remarks>
    public static PdfPoint[] DeviceCorners(PageGeometry geometry, ModelQuad quad) =>
        TextObjectHitTester.DeviceCorners(geometry, quad);

    /// <summary>Ponto do quadrado unitario pela matriz.</summary>
    private static ModelPoint Aplicar(ModelMatrix m, double x, double y) =>
        new((m.A * x) + (m.C * y) + m.E, (m.B * x) + (m.D * y) + m.F);
}
