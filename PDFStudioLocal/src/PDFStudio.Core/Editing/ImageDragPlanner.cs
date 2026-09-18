using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>Qual canto da imagem o usuario pegou para redimensionar.</summary>
public enum ImageResizeHandle
{
    TopLeft,
    TopRight,
    BottomRight,
    BottomLeft,
}

/// <summary>
/// A conta do gesto de imagem: qual alca o ponteiro pegou e que caixa sai do
/// arrasto.
/// </summary>
/// <remarks>
/// <para>
/// <b>Mora no Core porque e decisao, nao encanamento.</b> O projeto de teste de
/// unidade nao referencia <c>PDFStudio.UI</c>: uma conta escrita no code-behind
/// do controle nasce sem teste (armadilha nº 8 da S09). Aqui ela tem teste de
/// conteudo — mover, as quatro alcas, o tamanho minimo e o clique sem arrasto.
/// </para>
/// <para>
/// <b>Nao ha zoom aqui.</b> Tudo entra e sai em <b>pontos da pagina</b>. Quem
/// converte pixels de dispositivo em pontos e <c>PageGeometry</c>, e quem sabe o
/// zoom e o view model. A tolerancia da alca chega ja convertida (o view model
/// passa <c>HandleHitPx / zoom</c>), pelo mesmo motivo: uma segunda conta de
/// escala neste arquivo divergiria da primeira.
/// </para>
/// </remarks>
public static class ImageDragPlanner
{
    /// <summary>
    /// Lado minimo, em pontos, que uma imagem pode passar a ter por arrasto.
    /// </summary>
    /// <remarks>
    /// Existe para o gesto nao produzir uma imagem de 0,3 pt que o usuario nao
    /// consegue mais pegar para desfazer com o mouse. Nao e o limite do motor —
    /// <c>ImageEngine.PlanTransform</c> so recusa caixa <b>sem area</b>; este e
    /// um piso de <b>usabilidade</b>, e por isso e maior que zero.
    /// </remarks>
    public const double MinimumSizePt = 8.0;

    /// <summary>
    /// A alca sob o ponto, tomando os cantos do quadrilatero <b>exibido</b> da
    /// imagem.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O quadrilatero, e nao a caixa alinhada.</b> A alca e desenhada no canto
    /// do que esta na tela — <c>ImageObjectHitTester.DisplayQuad</c>, que com um
    /// <c>cm</c> girado e um paralelogramo. Pegar pela caixa alinhada daria uma
    /// zona de pega fora de onde a alca aparece (a mesma armadilha nº 1 da S09,
    /// do lado do gesto).
    /// </para>
    /// <para>
    /// <b>Os cantos entram na ordem de <c>DisplayQuad</c></b>: P0 topo-esquerda,
    /// P1 topo-direita, P2 base-direita, P3 base-esquerda — a mesma em que o
    /// overlay cria as alcas.
    /// </para>
    /// <para>
    /// A ordem de teste e <b>do canto para dentro</b> e nao importa qual vem
    /// primeiro, porque a tolerancia e pequena em relacao ao lado minimo — mas o
    /// caso de uma imagem menor que duas tolerancias tem de ser decidido, e
    /// vence o primeiro canto testado. Por isso a ordem e fixa e esta escrita.
    /// </para>
    /// </remarks>
    /// <param name="exibido">Quadrilatero da imagem no espaco exibido.</param>
    /// <param name="xPt">Ponto, em pontos da pagina.</param>
    /// <param name="yPt">Ponto, em pontos da pagina.</param>
    /// <param name="tolerancePt">Raio de acerto da alca, em pontos.</param>
    public static ImageResizeHandle? HandleAt(
        ModelQuad exibido, double xPt, double yPt, double tolerancePt)
    {
        if (exibido.IsDegenerate || tolerancePt <= 0)
        {
            return null;
        }

        if (Perto(xPt, yPt, exibido.P0, tolerancePt))
        {
            return ImageResizeHandle.TopLeft;
        }

        if (Perto(xPt, yPt, exibido.P1, tolerancePt))
        {
            return ImageResizeHandle.TopRight;
        }

        if (Perto(xPt, yPt, exibido.P2, tolerancePt))
        {
            return ImageResizeHandle.BottomRight;
        }

        if (Perto(xPt, yPt, exibido.P3, tolerancePt))
        {
            return ImageResizeHandle.BottomLeft;
        }

        return null;
    }

    /// <summary>
    /// A alca sob o ponto, para uma imagem cuja caixa e alinhada aos eixos.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A caixa de referencia e <see cref="ImageObject.CurrentBounds"/>.</b> No
    /// meio de um arrasto a alca tem de continuar onde o usuario a ve, e o que
    /// ele ve e a caixa ja movida.
    /// </para>
    /// <para>
    /// <b>Sobrecarga de conveniencia, e nao um segundo algoritmo.</b> Ela monta o
    /// quadrilatero com os cantos na ordem de <c>DisplayQuad</c> e chama a versao
    /// de quadrilatero: uma zona de pega so, com o mesmo teste por canto.
    /// </para>
    /// </remarks>
    /// <param name="bounds">Caixa atual da imagem, em pontos.</param>
    /// <param name="xPt">Ponto, em pontos da pagina.</param>
    /// <param name="yPt">Ponto, em pontos da pagina.</param>
    /// <param name="tolerancePt">Raio de acerto da alca, em pontos.</param>
    public static ImageResizeHandle? HandleAt(
        ModelBounds bounds, double xPt, double yPt, double tolerancePt)
    {
        if (bounds.IsEmpty || tolerancePt <= 0)
        {
            return null;
        }

        // Mesma ordem do DisplayQuad, que e a ordem em que as alcas nascem no
        // overlay. ModelQuad.FromBounds comeca na base-esquerda, entao nao serve
        // — o teste `ModelQuad_FromBounds_Tem_Outra_Ordem_Que_O_Exibido` mede
        // exatamente essa troca.
        return HandleAt(ModelQuad.FromBoundsTopLeft(bounds), xPt, yPt, tolerancePt);
    }

    /// <summary>
    /// Ponto dentro do quadrado de tolerancia em volta de um canto.
    /// </summary>
    /// <remarks>
    /// <b>Quadrado, e nao circulo.</b> A alca e desenhada como um quadrado de
    /// <c>Size</c> pixels: um raio circular recusaria o clique no canto do proprio
    /// quadrado que o usuario ve.
    /// </remarks>
    private static bool Perto(double x, double y, ModelPoint canto, double tolerancePt) =>
        Math.Abs(x - canto.X) <= tolerancePt && Math.Abs(y - canto.Y) <= tolerancePt;

    /// <summary>
    /// A caixa que sai do arrasto: mover quando <paramref name="handle"/> e
    /// <c>null</c>, redimensionar quando nao e.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Mover e transladar a caixa inteira</b> — largura e altura nao mudam.
    /// Redimensionar <b>move um canto e deixa o oposto parado</b>, que e o que
    /// faz a imagem crescer para o lado que o usuario esta puxando em vez de
    /// crescer para os dois.
    /// </para>
    /// <para>
    /// <b>A caixa e normalizada por <see cref="ModelBounds.FromEdges"/>.</b>
    /// Puxar a alca de cima para baixo da base, ou a da esquerda para a direita
    /// da direita, inverte a ordem das arestas — e uma caixa com largura ou
    /// altura negativa faria <c>ImageEngine.PlanTransform</c> recusar por "caixa
    /// sem area", com um motivo que nao faz sentido para quem arrastou. Mesma
    /// licao da S11d, do lado da caixa de texto.
    /// </para>
    /// </remarks>
    /// <param name="original">Caixa no inicio do gesto, em pontos.</param>
    /// <param name="handle">Alca pega, ou <c>null</c> para mover.</param>
    /// <param name="dxPt">Deslocamento horizontal do ponteiro, em pontos.</param>
    /// <param name="dyPt">Deslocamento vertical do ponteiro, em pontos.</param>
    public static ModelBounds BoundsFromDrag(
        ModelBounds original, ImageResizeHandle? handle, double dxPt, double dyPt)
    {
        if (handle is null)
        {
            return original.Offset(dxPt, dyPt);
        }

        var esquerda = original.Left;
        var direita = original.Right;
        var baseY = original.Bottom;
        var topo = original.Top;

        switch (handle)
        {
            case ImageResizeHandle.TopLeft:
                esquerda += dxPt;
                topo += dyPt;
                break;
            case ImageResizeHandle.TopRight:
                direita += dxPt;
                topo += dyPt;
                break;
            case ImageResizeHandle.BottomRight:
                direita += dxPt;
                baseY += dyPt;
                break;
            case ImageResizeHandle.BottomLeft:
                esquerda += dxPt;
                baseY += dyPt;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(handle), handle, "alca desconhecida.");
        }

        return ModelBounds.FromEdges(esquerda, baseY, direita, topo);
    }

    /// <summary>
    /// O motivo legivel pelo qual a caixa do gesto nao serve, ou <c>null</c>
    /// quando ela serve.
    /// </summary>
    /// <remarks>
    /// <b>E a mesma funcao para mover e para redimensionar.</b> Um clique sem
    /// arrasto produz a caixa de origem, e o construtor de
    /// <c>ImageBoundsCommand</c> <b>recusa</b> "a caixa de destino e a mesma de
    /// origem" com <c>InvalidOperationException</c> — a interface nao pode
    /// descobrir isso por excecao nem empilhar um comando que nao muda nada.
    /// </remarks>
    public static string? Problem(ModelBounds original, ModelBounds nova)
    {
        if (nova == original)
        {
            return "Nada mudou: arraste para mover ou puxe uma alca para redimensionar.";
        }

        if (nova.Width < MinimumSizePt || nova.Height < MinimumSizePt)
        {
            // Um literal interpolado so. Concatenar com `+` faz o argumento
            // virar `string` e o compilador escolhe a sobrecarga do
            // interpolated-string-handler, dando CS1620 — armadilha ja paga na
            // S11d, no aviso do custo da fonte.
            return string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"A imagem ficaria com {nova.Width:0.#} x {nova.Height:0.#} pt: o lado minimo e {MinimumSizePt:0} pt.");
        }

        return null;
    }
}
