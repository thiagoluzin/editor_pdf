using System.Globalization;
using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Comportamento do overlay de objetos da S09 (tarefas 2 e 5): hit-test,
/// bordas da caixa, ordem de leitura e virtualizacao.
/// </summary>
/// <remarks>
/// <para>
/// O overlay WPF em si nao e testavel aqui — o projeto de teste e
/// <c>net10.0</c> e o <c>PDFStudio.UI</c> e <c>net10.0-windows</c>. O que se
/// testa e a <b>decisao</b> que o overlay usa (<see cref="TextObjectHitTester"/>
/// e <see cref="ModelQuad"/>), que e onde as armadilhas nº 1, nº 2, nº 3, nº 4 e
/// nº 6 realmente moram. A parte visual entra por captura de tela.
/// </para>
/// <para>
/// Todos os numeros deste arquivo foram <b>medidos</b> numa sonda antes de
/// virar assercao (ver o relatorio da S09). Nenhum veio de "parece razoavel".
/// </para>
/// </remarks>
public sealed class ObjectOverlayTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    // ============================ armadilha nº 2 ============================
    // O hit-test e ponto-dentro-do-QUADRILATERO. Em texto em diagonal o AABB
    // cobre muito mais area que os glifos.

    /// <summary>
    /// O caso que a armadilha nº 2 descreve: existe regiao dentro do AABB do
    /// bloco diagonal que <b>nao</b> esta em nenhum glifo. Clicar ali nao pode
    /// selecionar coisa nenhuma.
    /// </summary>
    /// <remarks>
    /// Medido: o canto inferior-esquerdo do AABB de <c>hard-16 p0/t1</c> esta a
    /// 4,6 pt do quadrilatero real. Com hit-test por AABB o clique selecionaria
    /// o bloco diagonal; com ponto-dentro-do-quadrilatero, nao seleciona nada.
    /// E a diferenca entre os dois testes que prova que o quadrilatero e usado.
    /// </remarks>
    [Fact]
    public void Hard16_PontoNoAabbForaDoQuadrilatero_NaoSelecionaNada()
    {
        var page = AnalysisTestSupport.Analyze("hard-16-texto-diagonal.pdf").Pages[0];
        var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);
        var diagonal = page.TextObjects[0];

        var insideAabb = new ModelPoint(
            diagonal.BoundingBox.Left + 0.5,
            diagonal.BoundingBox.Bottom + 0.5);

        // Pre-condicao: o ponto esta no AABB e FORA do quadrilatero.
        Assert.True(InBounds(diagonal.BoundingBox, insideAabb));
        Assert.False(diagonal.Quad.Contains(insideAabb.X, insideAabb.Y));

        var (px, py) = geometry.ToPixels(insideAabb.X, insideAabb.Y);

        Assert.Null(TextObjectHitTester.HitTest(page, geometry, px, py));

        // Controle positivo: o centro do proprio quadrilatero acerta o objeto.
        // Sem isto o teste passaria mesmo se o hit-test estivesse quebrado.
        var (cx, cy) = QuadCentrePt(diagonal);
        var (cpx, cpy) = geometry.ToPixels(cx, cy);
        Assert.Equal(diagonal.Id, TextObjectHitTester.HitTest(page, geometry, cpx, cpy)?.Id);
    }

    /// <summary>
    /// Quantifica o motivo da armadilha nº 2: a razao entre a area do AABB e a do
    /// quadrilatero. Em 0° e 90° ela e exatamente 1; na diagonal, nao.
    /// </summary>
    [Fact]
    public void RazaoAabbSobreQuadrilatero_DiagonalEhMuitoMaiorQueUm()
    {
        var page = AnalysisTestSupport.Analyze("hard-16-texto-diagonal.pdf").Pages[0];
        var diagonal = page.TextObjects[0];

        var ratio = (diagonal.BoundingBox.Width * diagonal.BoundingBox.Height) / diagonal.Quad.Area;

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"hard-16 t1: quad={diagonal.Quad.Area:0.##} pt² aabb={diagonal.BoundingBox.Width * diagonal.BoundingBox.Height:0.##} pt² razao={ratio:0.###}"));

        // Medido: 4,291. O AABB cobre o bloco vizinho inteiro.
        Assert.InRange(ratio, 4.2, 4.4);

        // E o vizinho cai todo dentro do AABB do diagonal — o que faz o clique
        // errado ser plausivel, nao hipotetico.
        var neighbour = page.TextObjects[1];
        foreach (var corner in new[] { neighbour.Quad.P0, neighbour.Quad.P1, neighbour.Quad.P2, neighbour.Quad.P3 })
        {
            Assert.True(InBounds(diagonal.BoundingBox, corner));
        }
    }

    /// <summary>
    /// Corpus inteiro: clicar no centro do proprio quadrilatero tem que acertar o
    /// proprio objeto. Pega qualquer troca de espaco de coordenada de uma vez.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_CentroDoProprioQuadrilatero_AcertaOProprioObjeto()
    {
        var problems = new List<string>();
        var checkedObjects = 0;

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var model = AnalysisTestSupport.Analyze(Path.GetFileName(path));
            if (model.IsEncrypted)
            {
                continue;
            }

            foreach (var page in model.Pages)
            {
                var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);

                foreach (var text in page.TextObjects)
                {
                    if (text.Quad.IsDegenerate)
                    {
                        continue;
                    }

                    checkedObjects++;
                    var (cx, cy) = QuadCentrePt(text);
                    var (px, py) = geometry.ToPixels(cx, cy);
                    var hit = TextObjectHitTester.HitTest(page, geometry, px, py);

                    if (hit is null || !string.Equals(hit.Id, text.Id, StringComparison.Ordinal))
                    {
                        problems.Add($"{Path.GetFileName(path)} {text.Id} -> {hit?.Id ?? "null"}");
                    }
                }
            }
        }

        Assert.Empty(problems);

        // Guarda de vacuidade: sem isto, um corpus vazio ou todo degenerado
        // passaria sem exercitar nada.
        Assert.True(checkedObjects >= 60, $"so {checkedObjects} quadrilateros conferidos");
    }

    // ============================ armadilha nº 1 ============================
    // Nenhuma formula de coordenada fora de PageGeometry.

    /// <summary>
    /// <see cref="TextObjectHitTester.DisplayGeometry"/> tem que usar rotacao
    /// <b>zero</b> sobre o tamanho <b>exibido</b>.
    /// </summary>
    /// <remarks>
    /// Os quadrilateros do <see cref="TextObject"/> ja vem no espaco exibido (a
    /// rotacao foi aplicada pelo extrator), e o bitmap do PDFium esta no mesmo
    /// espaco. Passar <c>page.Rotation</c> aqui giraria duas vezes: o tamanho em
    /// pixels viraria 595x842 no lugar de 842x595, e todo canto cairia fora da
    /// pagina. As duas ultimas assercoes medem exatamente esse estrago.
    /// </remarks>
    [Fact]
    public void DisplayGeometry_UsaRotacaoZeroSobreOTamanhoExibido()
    {
        var page = AnalysisTestSupport.Analyze("sample-03-rotacionado-90.pdf").Pages[0];
        Assert.Equal(90, page.Rotation);

        var correct = TextObjectHitTester.DisplayGeometry(page, 1.0);

        Assert.Equal(0, correct.Rotation);
        Assert.Equal(page.WidthPt, correct.PixelWidth);
        Assert.Equal(page.HeightPt, correct.PixelHeight);

        // O que aconteceria se alguem passasse page.Rotation: a pagina sairia
        // girada de novo, com a largura e a altura trocadas.
        var wrong = new PageGeometry(page.WidthPt, page.HeightPt, page.Rotation, 1.0);
        Assert.Equal(90, wrong.Rotation);
        Assert.NotEqual(correct.PixelWidth, wrong.PixelWidth);
        Assert.Equal(page.HeightPt, wrong.PixelWidth);
    }

    /// <summary>
    /// <b>O elo que faltava da armadilha nº 1:</b> o retangulo em que o overlay e
    /// desenhado tem que ser o mesmo retangulo que o bitmap preenche.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A cadeia completa, do arquivo ate o pixel, e:
    /// </para>
    /// <list type="bullet">
    /// <item><c>Image.Width</c> = <c>PageLayout.GetPageWidth(i)</c> =
    /// <c>PDFium.GetPageSize(i).Width * zoom</c>;</item>
    /// <item><c>Polygon.Points</c> =
    /// <c>DeviceCorners(DisplayGeometry(model, zoom), quad)</c>, ou seja
    /// <c>quad * (PageModel.WidthPt * zoom)</c>.</item>
    /// </list>
    /// <para>
    /// Sao <b>duas fontes diferentes</b> para "o tamanho da pagina": o PDFium
    /// dimensiona o bitmap, e o <see cref="PageModel"/> (derivado do PdfPig)
    /// dimensiona o overlay. Se os dois numeros divergirem, a caixa sai
    /// <b>escalada</b> em relacao ao texto que deveria conter — e o erro cresce
    /// com a distancia ate a origem, que e exatamente o sintoma de "caixa
    /// deslocada" numa captura de tela. Enquanto esse elo nao estivesse medido,
    /// uma caixa torta na tela ficaria sem diagnostico.
    /// </para>
    /// <para>
    /// A tolerancia e apertada de proposito (0,5 pt = meio ponto PDF, bem abaixo
    /// do limiar de 2 px do DoD a 100%). A assercao tambem confere a
    /// <b>contagem de paginas</b>: se um provedor listasse menos paginas que o
    /// outro, o teste compararia indices trocados e passaria por acidente.
    /// </para>
    /// </remarks>
    [Fact]
    public void TamanhoDaPagina_PdfiumEOAnalisador_ConcordamNoCorpusInteiro()
    {
        var problems = new List<string>();
        var checkedPages = 0;
        var worst = 0.0;
        var worstWhere = "(nenhum)";

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var name = Path.GetFileName(path);
            var model = AnalysisTestSupport.Analyze(name);
            if (model.IsEncrypted)
            {
                continue;
            }

            using var document = new PdfiumDocumentService().Open(path);

            // Sem isto, indices trocados passariam despercebidos.
            Assert.Equal(model.Pages.Count, document.PageCount);

            foreach (var page in model.Pages)
            {
                var size = document.GetPageSize(page.PageIndex);
                checkedPages++;

                var dw = Math.Abs(size.Width - page.WidthPt);
                var dh = Math.Abs(size.Height - page.HeightPt);

                if (Math.Max(dw, dh) > worst)
                {
                    worst = Math.Max(dw, dh);
                    worstWhere = $"{name} p{page.PageIndex}";
                }

                if (dw > 0.5 || dh > 0.5)
                {
                    problems.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{name} p{page.PageIndex}: PDFium {size.Width:0.###}x{size.Height:0.###} " +
                        $"vs modelo {page.WidthPt:0.###}x{page.HeightPt:0.###}"));
                }
            }
        }

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{checkedPages} paginas conferidas; maior divergencia {worst:0.####} pt em {worstWhere}"));

        Assert.Empty(problems);
        Assert.True(checkedPages >= 15, $"so {checkedPages} paginas conferidas");
    }

    /// <summary>
    /// <b>O teste que pega a armadilha nº 1 de verdade.</b> Desenhar os cantos com
    /// uma geometria e medir o clique com outra faz o clique cair no vazio — e e
    /// esse o bug real, nao "a formula de rotacao esta errada".
    /// </summary>
    /// <remarks>
    /// Um controle que "parece" testar isto seria usar a mesma geometria errada
    /// para desenhar e para medir: <see cref="PageGeometry.ToPixels"/> e
    /// <see cref="PageGeometry.ToPoints"/> sao inversas, entao o erro se cancela e
    /// o teste passa mesmo com a geometria errada. Foi assim que a primeira
    /// tentativa desta sonda se enganou. Aqui as duas geometrias sao diferentes
    /// de proposito.
    /// </remarks>
    [Fact]
    public void CantosDesenhadosComGeometriaErrada_NaoAcertamOHitTest()
    {
        foreach (var name in new[] { "sample-03-rotacionado-90.pdf", "hard-10-rotacionado-misto.pdf" })
        {
            var page = AnalysisTestSupport.Analyze(name).Pages[0];
            var correct = TextObjectHitTester.DisplayGeometry(page, 1.0);
            var wrong = new PageGeometry(page.WidthPt, page.HeightPt, page.Rotation, 1.0);
            var text = page.TextObjects[0];

            var drawnWrong = TextObjectHitTester.DeviceCorners(wrong, text.Quad);
            var hitWithWrongCorners = TextObjectHitTester.HitTest(
                page,
                correct,
                drawnWrong.Average(c => c.X),
                drawnWrong.Average(c => c.Y));

            _output.WriteLine($"{name}: centro dos cantos errados -> {hitWithWrongCorners?.Id ?? "null"}");

            Assert.NotEqual(text.Id, hitWithWrongCorners?.Id);

            var drawnRight = TextObjectHitTester.DeviceCorners(correct, text.Quad);
            var hitWithRightCorners = TextObjectHitTester.HitTest(
                page,
                correct,
                drawnRight.Average(c => c.X),
                drawnRight.Average(c => c.Y));

            Assert.Equal(text.Id, hitWithRightCorners?.Id);
        }
    }

    /// <summary>
    /// Em pagina <c>/Rotate 90</c> a caixa do texto tem que sair <b>alta e
    /// estreita</b> (acompanhando o texto na vertical), nao "deitada".
    /// </summary>
    /// <remarks>
    /// Uma caixa deitada aqui seria a assinatura de rotacao aplicada duas vezes —
    /// o que o DoD chama de "overlay correto com rotacao de pagina".
    /// </remarks>
    [Fact]
    public void PaginaRotacionada90_CaixaAcompanhaOTextoNaVertical()
    {
        var page = AnalysisTestSupport.Analyze("sample-03-rotacionado-90.pdf").Pages[0];

        foreach (var text in page.TextObjects)
        {
            Assert.True(
                text.BoundingBox.Height > text.BoundingBox.Width * 3,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{text.Id}: caixa {text.BoundingBox.Width:0.##}x{text.BoundingBox.Height:0.##} nao esta na vertical"));
        }
    }

    // ================== bordas da caixa em 0/90/180/270 ====================
    // A armadilha do AABB aparece exatamente na diagonal: nestes quatro angulos
    // o quadrilatero E o AABB, e por isso o clique na borda nao pode depender de
    // qual dos dois foi usado.

    /// <summary>
    /// Em 0/90/180/270 o quadrilatero girado coincide com o proprio AABB, e o
    /// clique na borda acerta exatamente os mesmos pontos do caso sem rotacao.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nao ha amostra no corpus com <c>/Rotate</c> 180 ou 270 (medido: so
    /// <c>sample-03</c> e <c>hard-10</c> tem rotacao, e ambas sao 90). Por isso a
    /// rotacao aqui e analitica, sobre um retangulo de tamanho conhecido: e
    /// geometria pura de <see cref="ModelQuad"/>, sem depender de arquivo.
    /// <c>sen</c>/<c>cos</c> arredondados dao 0 e ±1 exatos, sem erro de ponto
    /// flutuante.
    /// </para>
    /// <para>
    /// <b>Atencao ao AABB esperado.</b> Girar em torno do centro <b>troca</b>
    /// largura e altura em 90°/270°: o AABB de um retangulo 120x40 girado 90° e
    /// 40x120, centrado no mesmo ponto. Comparar com o retangulo original so vale
    /// em 0°/180°.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void BordasDaCaixa_EmMultiplosDe90_QuadrilateroCoincideComOAabb(int rotation)
    {
        var bounds = ModelBounds.FromEdges(100, 200, 220, 240);
        var quad = RotateRect(bounds, rotation);

        // Area preservada pela rotacao.
        Assert.Equal(bounds.Width * bounds.Height, quad.Area, 6);

        // AABB esperado: em 90°/270° a largura e a altura se trocam.
        var transposed = rotation is 90 or 270;
        var expectedWidth = transposed ? bounds.Height : bounds.Width;
        var expectedHeight = transposed ? bounds.Width : bounds.Height;
        var cx = (bounds.Left + bounds.Right) / 2;
        var cy = (bounds.Bottom + bounds.Top) / 2;

        var aabb = quad.Bounds;
        Assert.Equal(cx - (expectedWidth / 2), aabb.Left, 6);
        Assert.Equal(cx + (expectedWidth / 2), aabb.Right, 6);
        Assert.Equal(cy - (expectedHeight / 2), aabb.Bottom, 6);
        Assert.Equal(cy + (expectedHeight / 2), aabb.Top, 6);

        // O ponto que importa: o AABB do quadrilatero e o proprio quadrilatero
        // (razao 1,0). E por isso que nestes angulos nao existe armadilha do AABB
        // — o clique na borda da caixa e o clique na borda dos glifos sao o mesmo.
        Assert.Equal(quad.Area, aabb.Width * aabb.Height, 6);

        // 0,5 pt para dentro de cada aresta do AABB: dentro.
        Assert.True(quad.Contains(aabb.Left + 0.5, cy), $"{rotation}°: borda esquerda por dentro");
        Assert.True(quad.Contains(aabb.Right - 0.5, cy), $"{rotation}°: borda direita por dentro");
        Assert.True(quad.Contains(cx, aabb.Bottom + 0.5), $"{rotation}°: borda inferior por dentro");
        Assert.True(quad.Contains(cx, aabb.Top - 0.5), $"{rotation}°: borda superior por dentro");

        // 0,5 pt para fora: fora.
        Assert.False(quad.Contains(aabb.Left - 0.5, cy), $"{rotation}°: fora da esquerda");
        Assert.False(quad.Contains(aabb.Right + 0.5, cy), $"{rotation}°: fora da direita");
        Assert.False(quad.Contains(cx, aabb.Bottom - 0.5), $"{rotation}°: abaixo");
        Assert.False(quad.Contains(cx, aabb.Top + 0.5), $"{rotation}°: acima");
    }

    /// <summary>
    /// O mesmo teste de borda, mas sobre um PDF de verdade com <c>/Rotate 90</c>:
    /// clicar 1 pt dentro da caixa acerta, 1 pt fora nao acerta.
    /// </summary>
    [Fact]
    public void BordasDaCaixa_PaginaRotacionada90_Real()
    {
        var page = AnalysisTestSupport.Analyze("hard-10-rotacionado-misto.pdf").Pages[0];
        var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);

        foreach (var text in page.TextObjects)
        {
            var quad = text.Quad;
            var aabb = quad.Bounds;

            // Nestes angulos o AABB e o quadrilatero: se divergissem, a borda
            // testada nao seria a borda real.
            Assert.Equal(quad.Area, aabb.Width * aabb.Height, 6);

            var (cx, cy) = QuadCentrePt(text);

            var inside = new ModelPoint(aabb.Left + 1, cy);
            var (ipx, ipy) = geometry.ToPixels(inside.X, inside.Y);
            Assert.Equal(text.Id, TextObjectHitTester.HitTest(page, geometry, ipx, ipy)?.Id);

            var outside = new ModelPoint(aabb.Left - 1, cy);
            var (opx, opy) = geometry.ToPixels(outside.X, outside.Y);
            Assert.NotEqual(text.Id, TextObjectHitTester.HitTest(page, geometry, opx, opy)?.Id);

            _output.WriteLine($"{text.Id}: caixa {aabb.Width:0.##}x{aabb.Height:0.##}");
        }
    }

    // ================== armadilha nº 3: erro em pixel ======================

    /// <summary>
    /// <b>DoD: "caixas alinhadas com o texto (erro &lt; 2 px em 100%)".</b>
    /// Medido em <b>pixels de dispositivo a 100%</b>, como a sessao exige.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A medida e: transformar o quadrilatero para pixels, achar a caixa da tinta
    /// dentro dele e conferir duas coisas — (1) a tinta <b>esta contida</b> na
    /// caixa, com tolerancia de 1 px para o arredondamento do pixel; (2) <b>no
    /// eixo em que o texto corre</b>, a caixa nao passa mais de <b>2 px</b> do fim
    /// da tinta.
    /// </para>
    /// <para>
    /// <b>Por que nao medir so a distancia da borda ate a tinta.</b> O eixo
    /// perpendicular ao texto carrega ascendente e descendente: ali a caixa passa
    /// legitimamente da tinta (medido: 3 a 5 px). Reprovar por isso seria um
    /// achado falso — a mesma armadilha que ja custou uma sessao neste projeto. O
    /// eixo do texto, esse sim, tem que estar justo.
    /// </para>
    /// <para>
    /// <b>Por que a folga e medida por projecao e nao por AABB.</b> A primeira
    /// versao desta medida usava a diferenca entre a borda do <b>AABB</b> e a
    /// caixa da tinta, no lado maior. Isso so vale quando o texto corre paralelo a
    /// um eixo da tela. Em <c>hard-16 p0/t1</c> — texto a <b>30 graus</b>, medido
    /// pela direcao <c>P0-&gt;P1</c> do proprio quadrilatero — a borda do AABB
    /// mistura as duas direcoes: a extensao do texto no AABB e
    /// <c>182,2 * cos 30 = 157,8 px</c> <b>mais</b> <c>24,4 * sen 30 = 12,2 px</c>
    /// da altura da caixa. O resultado era uma "folga" de 3,38 px que <b>nao</b> e
    /// erro de alinhamento: e a altura da caixa entrando pela lateral. Projetar
    /// tinta e caixa no eixo do proprio texto separa as duas componentes e da a
    /// medida certa em qualquer angulo.
    /// </para>
    /// <para>
    /// Limiar de tinta: qualquer pixel que nao seja quase branco (R, G ou B abaixo
    /// de 245). Inclui a borda suavizada do glifo, que e o que se ve.
    /// </para>
    /// </remarks>
    [Fact]
    public void ErroDeAlinhamento_EmPixelsDeDispositivo_A100PorCento()
    {
        var problems = new List<string>();
        var measured = new List<string>();
        var checkedObjects = 0;
        var worstAlong = 0.0;
        var worstWhere = "(nenhum)";

        foreach (var name in new[]
        {
            "sample-01-texto-1pagina.pdf",
            "hard-06-tabela-tj-kerning.pdf",
            "hard-10-rotacionado-misto.pdf",
            "sample-03-rotacionado-90.pdf",
            "hard-16-texto-diagonal.pdf",
        })
        {
            var page = AnalysisTestSupport.Analyze(name).Pages[0];
            using var bitmap = AnalysisTestSupport.RenderFirstPage(name);
            var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);

            foreach (var text in page.TextObjects)
            {
                var corners = TextObjectHitTester.DeviceCorners(geometry, text.Quad);
                var left = corners.Min(c => c.X);
                var right = corners.Max(c => c.X);
                var top = corners.Min(c => c.Y);
                var bottom = corners.Max(c => c.Y);

                var ink = InkBox(bitmap, left, top, right, bottom);
                if (ink.Left < 0)
                {
                    problems.Add($"{name} {text.Id}: nenhuma tinta dentro da caixa");
                    continue;
                }

                checkedObjects++;

                // (1) Contencao: a tinta tem que caber na caixa (1 px de folga
                //     pelo arredondamento do pixel inteiro).
                if (ink.Left < left - 1 || ink.Top < top - 1
                    || ink.Right + 1 > right + 1 || ink.Bottom + 1 > bottom + 1)
                {
                    problems.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{name} {text.Id}: tinta ({ink.Left},{ink.Top},{ink.Right},{ink.Bottom}) fora da caixa ({left:0.##},{top:0.##},{right:0.##},{bottom:0.##})"));
                }

                // (2) Justeza no eixo do texto, por projecao nesse eixo.
                var slack = InkSlackAlongTextAxis(bitmap, corners);

                measured.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{name} {text.Id}: eixo do texto {QuadAngleDegrees(text.Quad):0.#}° folga={slack.Along:0.##} px (perpendicular={slack.Perpendicular:0.##} px)"));

                if (slack.Along > worstAlong)
                {
                    worstAlong = slack.Along;
                    worstWhere = $"{name} {text.Id}";
                }

                if (slack.Along > 2)
                {
                    problems.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{name} {text.Id}: folga de {slack.Along:0.##} px no eixo do texto (limite 2)"));
                }
            }
        }

        foreach (var line in measured)
        {
            _output.WriteLine(line);
        }

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"pior folga no eixo do texto: {worstAlong:0.##} px em {worstWhere}"));

        Assert.Empty(problems);
        Assert.True(checkedObjects >= 15, $"so {checkedObjects} objetos medidos");
    }

    // ================== armadilha nº 4: ordem de leitura ===================

    /// <summary>
    /// <b>DoD: "navegar entre objetos com Tab".</b> A ordem do <c>Tab</c> e a de
    /// leitura, nao a do content stream.
    /// </summary>
    /// <remarks>
    /// Em <c>hard-10</c> o texto dentro do Form XObject e desenhado <b>primeiro</b>
    /// (e o <c>t1</c> do stream), mas aparece no meio da folha. Medido: stream
    /// <c>t1 t2 t3</c>, leitura <c>t3 t1 t2</c>. Navegar na ordem do stream daria
    /// um salto visivel para o usuario.
    /// </remarks>
    [Fact]
    public void OrdemDeLeitura_NaoEhAOrdemDoContentStream()
    {
        var page = AnalysisTestSupport.Analyze("hard-10-rotacionado-misto.pdf").Pages[0];

        var stream = page.TextObjects.Select(t => t.Id).ToArray();
        var reading = TextObjectHitTester.ReadingOrder(page).Select(t => t.Id).ToArray();

        _output.WriteLine($"stream : {string.Join(' ', stream)}");
        _output.WriteLine($"leitura: {string.Join(' ', reading)}");

        Assert.Equal(["p0/t1", "p0/t2", "p0/t3"], stream);
        Assert.Equal(["p0/t3", "p0/t1", "p0/t2"], reading);
        Assert.NotEqual(stream, reading);

        // E a ordem e "topo para base": o topo tem que ser decrescente.
        var tops = TextObjectHitTester.ReadingOrder(page).Select(t => t.BoundingBox.Top).ToArray();
        for (var i = 1; i < tops.Length; i++)
        {
            Assert.True(tops[i] <= tops[i - 1], $"topo {tops[i]:0.##} > anterior {tops[i - 1]:0.##}");
        }
    }

    /// <summary>
    /// Numa grade 3x3 a leitura tem que ser linha a linha, da esquerda para a
    /// direita — e nao por coluna.
    /// </summary>
    [Fact]
    public void OrdemDeLeitura_Grade3x3_EhLinhaALinha()
    {
        var page = AnalysisTestSupport.Analyze("hard-14-tabela-grade.pdf").Pages[0];
        var reading = TextObjectHitTester.ReadingOrder(page);

        Assert.Equal(9, reading.Count);

        // A grade foi gerada em ordem de leitura: se o algoritmo ordenasse por
        // coluna, esta lista sairia embaralhada.
        var expected = page.TextObjects.Select(t => t.Id).ToArray();
        Assert.Equal(expected, reading.Select(t => t.Id).ToArray());

        // Conferencia independente: dentro de cada linha o X cresce.
        foreach (var line in reading.GroupBy(t => Math.Round(t.BoundingBox.Top, 0)))
        {
            var xs = line.Select(t => t.BoundingBox.Left).ToArray();
            for (var i = 1; i < xs.Length; i++)
            {
                Assert.True(xs[i] > xs[i - 1], $"X fora de ordem na linha {line.Key}");
            }
        }
    }

    // ================== armadilha nº 6: virtualizacao ======================

    /// <summary>
    /// <b>DoD: "500 paginas: overlay nao degrada a rolagem".</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// O custo do overlay e o numero de elementos WPF criados. A armadilha nº 6
    /// e criar um por objeto de <b>todas</b> as paginas: 500 x 200 = 100 000
    /// elementos. O overlay so existe nas paginas <b>realizadas</b>, e a fonte da
    /// verdade e a mesma que dispara o render (<see cref="PageLayout.GetVisibleRange"/>).
    /// </para>
    /// <para>
    /// Medido nesta maquina: com viewport de 900 px e margem de 2 paginas, uma
    /// pagina de 842 pt ocupa 850 px, entao a faixa visivel tem no maximo 6
    /// paginas — independentemente de o documento ter 50 ou 500. O tempo de
    /// montar os quadrilateros dessa faixa e registrado abaixo.
    /// </para>
    /// </remarks>
    [Fact]
    public void QuinhentasPaginas_OverlaySoNasPaginasRealizadas()
    {
        const int objectsPerPage = 200;
        const int margin = 2;   // PdfViewerViewModel.DefaultPreRenderMargin
        const double viewportHeight = 900;

        var small = new PageLayout(RepeatSizes(50), 1.0);
        var large = new PageLayout(RepeatSizes(500), 1.0);

        var smallRange = small.GetVisibleRange(0, viewportHeight, margin);
        var largeRange = large.GetVisibleRange(0, viewportHeight, margin);

        // A faixa realizada nao cresce com o documento.
        Assert.Equal(smallRange.Count, largeRange.Count);
        Assert.InRange(largeRange.Count, 1, 8);

        var realizedObjects = largeRange.Count * objectsPerPage;
        var naiveObjects = 500 * objectsPerPage;

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"faixa realizada={largeRange.Count} paginas -> {realizedObjects} objetos; sem virtualizacao seriam {naiveObjects}"));

        Assert.True(
            realizedObjects * 20 < naiveObjects,
            $"overlay criaria {realizedObjects} elementos, perto dos {naiveObjects} sem virtualizacao");

        // Custo medido de montar os quadrilateros da faixa realizada.
        var page = AnalysisTestSupport.Analyze("hard-14-tabela-grade.pdf").Pages[0];
        var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var built = 0;
        for (var round = 0; round < 10; round++)
        {
            for (var i = 0; i < realizedObjects; i++)
            {
                foreach (var text in page.TextObjects)
                {
                    _ = TextObjectHitTester.DeviceCorners(geometry, text.Quad);
                    built++;
                }
            }
        }

        sw.Stop();
        var perObject = sw.Elapsed.TotalMilliseconds / built;

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{built} quadrilateros em {sw.Elapsed.TotalMilliseconds:0.##} ms ({perObject * 1000:0.##} us por objeto)"));

        // Limite generoso de proposito: e uma medicao para o relatorio, nao um
        // teste de desempenho. O que importa e que montar a faixa realizada nao
        // custa centenas de milissegundos.
        Assert.True(sw.Elapsed.TotalMilliseconds < 1000, $"montagem da faixa levou {sw.Elapsed.TotalMilliseconds:0.##} ms");
    }

    /// <summary>
    /// Selecao e hover sao comparados por <b>id</b>, nao por referencia: a
    /// virtualizacao recicla o controle da pagina, e uma referencia antiga
    /// apontaria para o objeto errado (armadilha nº 5).
    /// </summary>
    [Fact]
    public void IdentidadeDoObjeto_EhEstavelEntreAnalises()
    {
        var first = AnalysisTestSupport.Analyze("hard-14-tabela-grade.pdf");
        var second = new PdfAnalyzer().Analyze(
            AnalysisTestSupport.CorpusPath("hard-14-tabela-grade.pdf"));

        var firstIds = first.Pages[0].TextObjects.Select(t => t.Id).ToArray();
        var secondIds = second.Pages[0].TextObjects.Select(t => t.Id).ToArray();

        // Os ids tem que ser iguais entre duas analises independentes: e o que
        // permite guardar a selecao por id sem que ela se perca ao rolar.
        Assert.Equal(firstIds, secondIds);
        Assert.Equal(firstIds.Length, firstIds.Distinct(StringComparer.Ordinal).Count());
    }

    // ------------------------------------------------------------- apoio ----

    private static PdfSize[] RepeatSizes(int count) =>
        [.. Enumerable.Repeat(new PdfSize(595, 842), count)];

    private static bool InBounds(ModelBounds bounds, ModelPoint point) =>
        point.X >= bounds.Left && point.X <= bounds.Right
        && point.Y >= bounds.Bottom && point.Y <= bounds.Top;

    private static (double X, double Y) QuadCentrePt(TextObject text) =>
        ((text.BoundingBox.Left + text.BoundingBox.Right) / 2,
         (text.BoundingBox.Bottom + text.BoundingBox.Top) / 2);

    /// <summary>
    /// Gira um retangulo em torno do proprio centro. <c>sen</c>/<c>cos</c>
    /// arredondados dao 0 e ±1 exatos em multiplos de 90°, sem erro de ponto
    /// flutuante.
    /// </summary>
    private static ModelQuad RotateRect(ModelBounds bounds, int rotation)
    {
        var cx = (bounds.Left + bounds.Right) / 2;
        var cy = (bounds.Bottom + bounds.Top) / 2;
        var angle = rotation * Math.PI / 180.0;
        var cos = Math.Round(Math.Cos(angle));
        var sin = Math.Round(Math.Sin(angle));

        var corners = new[]
        {
            new ModelPoint(bounds.Left, bounds.Bottom),
            new ModelPoint(bounds.Right, bounds.Bottom),
            new ModelPoint(bounds.Right, bounds.Top),
            new ModelPoint(bounds.Left, bounds.Top),
        };

        var rotated = corners
            .Select(p => new ModelPoint(
                cx + ((p.X - cx) * cos) - ((p.Y - cy) * sin),
                cy + ((p.X - cx) * sin) + ((p.Y - cy) * cos)))
            .ToArray();

        return new ModelQuad(rotated[0], rotated[1], rotated[2], rotated[3]);
    }

    /// <summary>Caixa dos pixels nao-quase-brancos dentro da regiao, em pixel inteiro.</summary>
    private static (int Left, int Top, int Right, int Bottom) InkBox(
        SKBitmap bitmap, double left, double top, double right, double bottom)
    {
        var x0 = Math.Max(0, (int)Math.Floor(left));
        var y0 = Math.Max(0, (int)Math.Floor(top));
        var x1 = Math.Min(bitmap.Width, (int)Math.Ceiling(right));
        var y1 = Math.Min(bitmap.Height, (int)Math.Ceiling(bottom));

        var pixels = bitmap.GetPixels(out _);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;

        for (var y = y0; y < y1; y++)
        {
            var rowStart = y * bitmap.RowBytes;
            for (var x = x0; x < x1; x++)
            {
                var offset = rowStart + (x * 4);
                var b = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset);
                var g = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 1);
                var r = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 2);

                if (r < 245 || g < 245 || b < 245)
                {
                    if (x < minX) { minX = x; }
                    if (x > maxX) { maxX = x; }
                    if (y < minY) { minY = y; }
                    if (y > maxY) { maxY = y; }
                }
            }
        }

        return maxX < 0 ? (-1, -1, -1, -1) : (minX, minY, maxX, maxY);
    }

    /// <summary>
    /// Folga da caixa em relacao a tinta, <b>medida no eixo do proprio texto</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// O eixo do texto e <c>P0-&gt;P1</c> do quadrilatero, em pixels de
    /// dispositivo; o perpendicular e esse vetor girado 90°. Tinta e caixa sao
    /// projetados nos dois eixos, e a folga e a maior distancia de uma borda da
    /// caixa ate a tinta <b>naquele</b> eixo.
    /// </para>
    /// <para>
    /// Isto e o que torna a medida valida em qualquer angulo. Tirar a diferenca
    /// entre a borda do AABB e a caixa da tinta so funciona quando o texto corre
    /// paralelo a um eixo da tela — em texto inclinado as duas componentes entram
    /// somadas, como esta documentado no teste que usa este metodo.
    /// </para>
    /// <para>
    /// O pixel e projetado pelo <b>centro</b> (<c>x + 0,5</c>, <c>y + 0,5</c>):
    /// usar o canto introduziria meio pixel de erro sistematico em cada ponta.
    /// </para>
    /// </remarks>
    private static (double Along, double Perpendicular) InkSlackAlongTextAxis(
        SKBitmap bitmap, PdfPoint[] corners)
    {
        var ux = corners[1].X - corners[0].X;
        var uy = corners[1].Y - corners[0].Y;
        var length = Math.Sqrt((ux * ux) + (uy * uy));

        if (length < 1e-9)
        {
            return (double.NaN, double.NaN);
        }

        ux /= length;
        uy /= length;
        var (vx, vy) = (-uy, ux);

        var minU = corners.Min(c => (c.X * ux) + (c.Y * uy));
        var maxU = corners.Max(c => (c.X * ux) + (c.Y * uy));
        var minV = corners.Min(c => (c.X * vx) + (c.Y * vy));
        var maxV = corners.Max(c => (c.X * vx) + (c.Y * vy));

        // Regiao de varredura: o AABB dos cantos, com 1 px de folga.
        var x0 = Math.Max(0, (int)Math.Floor(corners.Min(c => c.X)) - 1);
        var y0 = Math.Max(0, (int)Math.Floor(corners.Min(c => c.Y)) - 1);
        var x1 = Math.Min(bitmap.Width, (int)Math.Ceiling(corners.Max(c => c.X)) + 1);
        var y1 = Math.Min(bitmap.Height, (int)Math.Ceiling(corners.Max(c => c.Y)) + 1);

        var pixels = bitmap.GetPixels(out _);
        double inkMinU = double.MaxValue, inkMaxU = double.MinValue;
        double inkMinV = double.MaxValue, inkMaxV = double.MinValue;

        for (var y = y0; y < y1; y++)
        {
            var rowStart = y * bitmap.RowBytes;
            for (var x = x0; x < x1; x++)
            {
                var offset = rowStart + (x * 4);
                var b = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset);
                var g = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 1);
                var r = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 2);

                if (r >= 245 && g >= 245 && b >= 245)
                {
                    continue;
                }

                var px = x + 0.5;
                var py = y + 0.5;
                var pu = (px * ux) + (py * uy);
                var pv = (px * vx) + (py * vy);

                if (pu < inkMinU) { inkMinU = pu; }
                if (pu > inkMaxU) { inkMaxU = pu; }
                if (pv < inkMinV) { inkMinV = pv; }
                if (pv > inkMaxV) { inkMaxV = pv; }
            }
        }

        if (inkMaxU < inkMinU)
        {
            return (double.NaN, double.NaN);
        }

        return (Math.Max(inkMinU - minU, maxU - inkMaxU),
                Math.Max(inkMinV - minV, maxV - inkMaxV));
    }

    /// <summary>Angulo do eixo do texto em graus, medido de <c>P0</c> para <c>P1</c>.</summary>
    private static double QuadAngleDegrees(ModelQuad quad)
    {
        var dx = quad.P1.X - quad.P0.X;
        var dy = quad.P1.Y - quad.P0.Y;
        var angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        return angle < 0 ? angle + 360 : angle;
    }
}
