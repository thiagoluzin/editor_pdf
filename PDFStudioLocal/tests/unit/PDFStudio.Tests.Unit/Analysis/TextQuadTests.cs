using System.Globalization;
using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// O quadrilatero real do texto (S09) e o hit-test por ponto-dentro-do-poligono.
/// </summary>
/// <remarks>
/// <para>
/// Estes testes existem por causa da armadilha nº 2 da S09: a caixa guardada no
/// modelo e um <b>AABB</b>, e um hit-test por AABB seleciona o objeto errado em
/// texto de angulo quebrado. O caso so existe de verdade em <c>hard-16</c> —
/// medido: em 0/90/180/270 o AABB e o quadrilatero <b>coincidem</b> (razao
/// 1,000), entao o corpus anterior nao exercitava a armadilha.
/// </para>
/// <para>
/// O erro de alinhamento do DoD e medido em <b>pixels de dispositivo a 100%</b>,
/// como manda a armadilha nº 3, e nao como "distancia da borda da caixa ate a
/// tinta" — essa distancia e a ascendente/descendente da fonte (3-7 px) por
/// construcao e reprovaria uma sessao correta.
/// </para>
/// </remarks>
public sealed class TextQuadTests
{
    private readonly ITestOutputHelper _output;

    public TextQuadTests(ITestOutputHelper output) => _output = output;

    /// <summary>
    /// Invariante estrutural: a caixa e o AABB do proprio quadrilatero. Garante
    /// que o que se desenha e o que se clica falam do mesmo retangulo.
    /// </summary>
    [Fact]
    public void Corpus_Inteiro_Quad_BoundsBateComBoundingBox()
    {
        var failures = new List<string>();
        var measured = 0;

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var fileName = Path.GetFileName(path);
            var model = AnalysisTestSupport.Analyze(fileName);

            foreach (var page in model.Pages)
            {
                foreach (var text in page.TextObjects)
                {
                    if (text.Quad.IsDegenerate)
                    {
                        continue;
                    }

                    measured++;
                    var bounds = text.Quad.Bounds;

                    if (Math.Abs(bounds.Left - text.BoundingBox.Left) > 1e-9
                        || Math.Abs(bounds.Bottom - text.BoundingBox.Bottom) > 1e-9
                        || Math.Abs(bounds.Width - text.BoundingBox.Width) > 1e-9
                        || Math.Abs(bounds.Height - text.BoundingBox.Height) > 1e-9)
                    {
                        failures.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{fileName} {text.Id}: quad={bounds} caixa={text.BoundingBox}"));
                    }
                }
            }
        }

        _output.WriteLine($"quadrilateros medidos: {measured}");
        Assert.NotEqual(0, measured);
        Assert.Empty(failures);
    }

    /// <summary>
    /// Armadilha nº 2, medida: em texto de angulo quebrado o AABB e <b>muito</b>
    /// maior que o quadrilatero; em angulo reto os dois coincidem.
    /// </summary>
    [Fact]
    public void Hard16_Diagonal_AabbMuitoMaiorQueOQuadrilatero()
    {
        var diagonal = AnalysisTestSupport.TextContaining("hard-16-texto-diagonal.pdf", "Diagonal");
        var ratio = AreaRatio(diagonal);

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"hard-16 diagonal: quad={diagonal.Quad.Area:0.#} pt2  aabb={Area(diagonal.BoundingBox):0.#} pt2  razao={ratio:0.###}"));
        _output.WriteLine($"hard-16 diagonal quad: {diagonal.Quad}");

        // Medido: 4,29x (quad 4445,2 pt2 contra AABB 19074,5 pt2). Um piso
        // folgado (3x) prova a divergencia sem amarrar o teste ao numero exato
        // de uma geracao do corpus.
        Assert.True(ratio > 3, $"A razao AABB/quadrilatero ficou em {ratio:0.###} — o caso diagonal nao esta sendo exercitado.");
    }

    /// <summary>
    /// Controle: em texto alinhado aos eixos (mesmo com a pagina em <c>/Rotate
    /// 90</c>) o AABB <b>e</b> o quadrilatero. E o que mostra que a divergencia
    /// de <c>hard-16</c> vem do angulo, nao de um erro de medicao.
    /// </summary>
    [Fact]
    public void Hard10_Rotacionado90_QuadCoincideComAABB()
    {
        var model = AnalysisTestSupport.Analyze("hard-10-rotacionado-misto.pdf");

        foreach (var text in model.Pages[0].TextObjects)
        {
            var ratio = AreaRatio(text);
            _output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{text.Id,-8} \"{Short(text.OriginalText),-32}\" razao={ratio:0.#####}"));

            Assert.Equal(1.0, ratio, 4);
        }
    }

    /// <summary>
    /// O quadrilatero tem que cair sobre a tinta do texto, medido em pixels de
    /// dispositivo a 100% — a medicao que o DoD pede, feita do jeito certo.
    /// </summary>
    /// <remarks>
    /// "Tinta" aqui e <b>qualquer pixel diferente do branco do papel</b>, nao
    /// "pixel escuro": o corpus tem texto azul-claro e texto preenchido por
    /// padrao (<c>hard-17</c>), que sao glifos desenhados sem escurecer o pixel.
    /// Ver <see cref="InkInsidePolygon"/> para as duas medidas.
    /// </remarks>
    [Fact]
    public void Corpus_Inteiro_QuadrilateroSobreTinta_A100PorCento()
    {
        var failures = new List<string>();
        var measured = 0;

        foreach (var path in AnalysisTestSupport.CorpusFiles)
        {
            var fileName = Path.GetFileName(path);
            var model = AnalysisTestSupport.Analyze(fileName);

            if (model.IsEncrypted || model.PageCount == 0)
            {
                continue;
            }

            using var bitmap = AnalysisTestSupport.RenderFirstPage(fileName);
            var page = model.Pages[0];
            var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);

            foreach (var text in page.TextObjects)
            {
                if (text.IsInvisible || text.OriginalText.Trim().Length == 0 || text.Quad.IsDegenerate)
                {
                    continue;
                }

                measured++;
                var measuredInk = InkInsidePolygon(bitmap, TextObjectHitTester.DeviceCorners(geometry, text.Quad));
                _output.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{fileName,-44} {text.Id,-8} \"{Short(text.OriginalText),-30}\" " +
                    $"tinta={measuredInk.Ink:P2} escura={measuredInk.Dark:P2}"));

                if (measuredInk.Ink < 0.01)
                {
                    failures.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{fileName} {text.Id} \"{Short(text.OriginalText)}\" " +
                        $"tinta={measuredInk.Ink:P2} escura={measuredInk.Dark:P2} quad={text.Quad}"));
                }
            }
        }

        _output.WriteLine($"quadrilateros medidos: {measured}");
        Assert.NotEqual(0, measured);
        Assert.Empty(failures);
    }

    /// <summary>Controle do teste anterior: o ponto central do quadrilatero acha o objeto.</summary>
    [Fact]
    public void Hard16_HitTest_NoCentroDoQuadrilatero_SelecionaOObjeto()
    {
        var model = AnalysisTestSupport.Analyze("hard-16-texto-diagonal.pdf");
        var page = model.Pages[0];
        var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);
        var diagonal = AnalysisTestSupport.TextContaining("hard-16-texto-diagonal.pdf", "Diagonal");

        var hit = HitAtPagePoint(page, geometry, diagonal.Quad, 0.5, 0.5);

        Assert.NotNull(hit);
        Assert.Equal(diagonal.Id, hit.Id);
    }

    /// <summary>
    /// Armadilha nº 2, comportamento: um ponto <b>dentro do AABB</b> mas
    /// <b>fora do quadrilatero</b> nao pode selecionar o objeto diagonal.
    /// </summary>
    /// <remarks>
    /// O ponto e escolhido pelo proprio modelo (um canto do AABB que o
    /// quadrilatero nao contem), entao o teste nao depende de coordenadas
    /// escritas a mao que a regeracao do corpus invalidaria.
    /// </remarks>
    [Fact]
    public void Hard16_HitTest_DentroDoAabbForaDoQuadrilatero_NaoSelecionaODiagonal()
    {
        var model = AnalysisTestSupport.Analyze("hard-16-texto-diagonal.pdf");
        var page = model.Pages[0];
        var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);
        var diagonal = AnalysisTestSupport.TextContaining("hard-16-texto-diagonal.pdf", "Diagonal");

        var outside = FindAabbPointOutsideQuad(diagonal);
        Assert.NotNull(outside);

        var point = outside!.Value;
        Assert.True(diagonal.BoundingBox.Contains(point.X, point.Y), "O ponto tem que estar dentro do AABB.");
        Assert.False(diagonal.Quad.Contains(point.X, point.Y), "O ponto tem que estar fora do quadrilatero.");

        var device = geometry.ToPixels(point.X, point.Y);
        var hit = TextObjectHitTester.HitTest(page, geometry, device.X, device.Y);

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"ponto {point} -> dispositivo ({device.X:0.##}, {device.Y:0.##}) -> {hit?.Id ?? "(nada)"}"));

        Assert.True(
            hit is null || hit.Id != diagonal.Id,
            $"O hit-test por AABB voltou: selecionou {diagonal.Id} com o cursor fora do quadrilatero.");
    }

    /// <summary>
    /// O bloco vizinho de <c>hard-16</c> esta <b>dentro do AABB</b> do bloco
    /// diagonal, mas fora do quadrilatero dele: clicar no vizinho tem que
    /// selecionar o vizinho.
    /// </summary>
    [Fact]
    public void Hard16_HitTest_SobreOVizinho_SelecionaOVizinho()
    {
        var model = AnalysisTestSupport.Analyze("hard-16-texto-diagonal.pdf");
        var page = model.Pages[0];
        var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);

        var diagonal = AnalysisTestSupport.TextContaining("hard-16-texto-diagonal.pdf", "Diagonal");
        var neighbour = AnalysisTestSupport.TextContaining("hard-16-texto-diagonal.pdf", "Vizinho");

        // Premissa do caso: o vizinho mora dentro do AABB do diagonal.
        Assert.True(
            diagonal.BoundingBox.Contains(neighbour.BoundingBox.CenterX, neighbour.BoundingBox.CenterY),
            "O vizinho deveria estar dentro do AABB do bloco diagonal — senao o caso nao testa nada.");

        var hit = HitAtPagePoint(page, geometry, neighbour.Quad, 0.5, 0.5);

        Assert.NotNull(hit);
        Assert.Equal(neighbour.Id, hit.Id);
    }

    /// <summary>Clique no vazio devolve <c>null</c> (a UI limpa a selecao).</summary>
    [Fact]
    public void HitTest_ForaDeQualquerObjeto_DevolveNulo()
    {
        var model = AnalysisTestSupport.Analyze("hard-16-texto-diagonal.pdf");
        var page = model.Pages[0];
        var geometry = TextObjectHitTester.DisplayGeometry(page, 1.0);

        // Canto superior direito da folha: nenhum objeto de hard-16 chega la.
        var hit = TextObjectHitTester.HitTest(page, geometry, page.WidthPt - 2, 2);

        Assert.Null(hit);
    }

    /// <summary>
    /// O quadrilatero contem o interior e a <b>borda</b>, e rejeita o exterior —
    /// inclusive num quadrilatero em diagonal, onde o AABB diria "dentro".
    /// </summary>
    [Fact]
    public void Quad_ContemInteriorEBorda_RejeitaExterior()
    {
        // Quadrado 100x100 rodado 45 graus: o AABB dele e ~1,41x maior.
        var c = 50.0;
        var r = 50.0;
        var quad = new ModelQuad(
            new ModelPoint(c, c - r),
            new ModelPoint(c + r, c),
            new ModelPoint(c, c + r),
            new ModelPoint(c - r, c));

        Assert.True(quad.Contains(c, c), "Centro deveria estar dentro.");
        Assert.True(quad.Contains(c, c - r), "Vertice deveria contar como dentro (borda).");
        Assert.True(quad.Contains(c + (r / 2), c + (r / 2) - 0.001), "Ponto sobre a aresta deveria contar como dentro.");

        // Canto do AABB, fora do losango.
        Assert.True(quad.Bounds.Contains(c + r - 0.5, c + r - 0.5), "Premissa: o canto esta dentro do AABB.");
        Assert.False(quad.Contains(c + r - 0.5, c + r - 0.5), "O canto do AABB esta fora do losango.");
    }

    /// <summary>
    /// Um quadrilatero degenerado nao seleciona nada. Sem a guarda, todos os
    /// testes de lado empatariam e <see cref="ModelQuad.Contains"/> devolveria
    /// <c>true</c> para qualquer ponto.
    /// </summary>
    [Fact]
    public void Quad_Degenerado_NaoContemNada()
    {
        Assert.True(ModelQuad.Empty.IsDegenerate);
        Assert.False(ModelQuad.Empty.Contains(0, 0));
        Assert.False(ModelQuad.Empty.Contains(10, 10));
    }

    /// <summary>
    /// A ordem de leitura nao e a ordem do content stream: em <c>hard-10</c> o
    /// texto do XObject e desenhado antes do texto da pagina.
    /// </summary>
    [Fact]
    public void Hard10_OrdemDeLeitura_NaoEADoContentStream()
    {
        var model = AnalysisTestSupport.Analyze("hard-10-rotacionado-misto.pdf");
        var page = model.Pages[0];

        var streamOrder = page.TextObjects.Select(t => t.Id).ToList();
        var readingOrder = TextObjectHitTester.ReadingOrder(page).Select(t => t.Id).ToList();

        foreach (var id in streamOrder)
        {
            _output.WriteLine($"stream : {id}");
        }

        foreach (var id in readingOrder)
        {
            _output.WriteLine($"leitura: {id}");
        }

        // Premissa: as duas ordens divergem neste arquivo.
        Assert.NotEqual(streamOrder, readingOrder);
        Assert.Equal(streamOrder.Count, readingOrder.Count);
        Assert.Equal(streamOrder.OrderBy(x => x, StringComparer.Ordinal), readingOrder.OrderBy(x => x, StringComparer.Ordinal));

        // A ordem de leitura comeca pelo topo da pagina exibida.
        var top = readingOrder[0];
        var topBox = page.TextObjects.First(t => t.Id == top).BoundingBox.Top;
        Assert.Equal(page.TextObjects.Max(t => t.BoundingBox.Top), topBox, 6);
    }

    private static TextObject? HitAtPagePoint(
        PageModel page, PageGeometry geometry, ModelQuad quad, double u, double v)
    {
        // Ponto no meio de duas arestas opostas: garante que cai dentro.
        var x = Lerp(quad.P0.X, quad.P1.X, u) + (Lerp(quad.P0.X, quad.P3.X, v) - quad.P0.X);
        var y = Lerp(quad.P0.Y, quad.P1.Y, u) + (Lerp(quad.P0.Y, quad.P3.Y, v) - quad.P0.Y);
        var device = geometry.ToPixels(x, y);
        return TextObjectHitTester.HitTest(page, geometry, device.X, device.Y);
    }

    /// <summary>Canto ou meio-de-aresta do AABB que o quadrilatero nao contem.</summary>
    private static ModelPoint? FindAabbPointOutsideQuad(TextObject text)
    {
        var box = text.BoundingBox;
        var candidates = new (double X, double Y)[]
        {
            (box.Left, box.Bottom),
            (box.Right, box.Bottom),
            (box.Right, box.Top),
            (box.Left, box.Top),
            (box.CenterX, box.Bottom),
            (box.CenterX, box.Top),
            (box.Left, box.CenterY),
            (box.Right, box.CenterY),
        };

        foreach (var (x, y) in candidates)
        {
            if (!text.Quad.Contains(x, y))
            {
                return new ModelPoint(x, y);
            }
        }

        return null;
    }

    private static double AreaRatio(TextObject text) =>
        text.Quad.IsDegenerate ? 0 : Area(text.BoundingBox) / text.Quad.Area;

    private static double Area(ModelBounds bounds) => bounds.Width * bounds.Height;

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static string Short(string text) =>
        text.Length <= 30 ? text : text[..30] + "...";

    /// <summary>
    /// Fracao de pixels escuros cujo centro cai <b>dentro do poligono</b>
    /// (pixels de dispositivo). Medir sobre o AABB nao serviria em texto
    /// diagonal: o AABB inclui area que nao e texto.
    /// </summary>
    /// <summary>
    /// Mede a tinta do bitmap dentro do quadrilatero, em pixels de dispositivo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Devolve <b>duas</b> medidas porque elas respondem a perguntas diferentes:
    /// </para>
    /// <list type="bullet">
    /// <item><c>Ink</c> — pixels diferentes do branco do papel. E a medida que o
    /// teste usa: "o quadrilatero cobre os glifos".</item>
    /// <item><c>Dark</c> — pixels com R, G e B abaixo de 128. Serve so para
    /// diagnostico, e foi o que a primeira versao deste helper usava como
    /// criterio. Ela estava <b>errada</b>: texto azul-claro (<c>0.20 0.35 0.90
    /// rg</c>) e texto preenchido por padrao nao escurecem o pixel, e mesmo
    /// assim sao glifos desenhados. Medido em <c>hard-17</c>: as tres linhas de
    /// cor nao resolvida dao <c>Ink</c> de 22,7% / 29,2% / 26,1% com
    /// <c>Dark</c> de 0,00% — ou seja, o texto e renderizado, quem estava
    /// medindo errado era o criterio.
    /// </item>
    /// </list>
    /// </remarks>
    private static (double Ink, double Dark) InkInsidePolygon(SKBitmap bitmap, PdfPoint[] corners)
    {
        var left = (int)Math.Floor(corners.Min(p => p.X));
        var right = (int)Math.Ceiling(corners.Max(p => p.X));
        var top = (int)Math.Floor(corners.Min(p => p.Y));
        var bottom = (int)Math.Ceiling(corners.Max(p => p.Y));

        left = Math.Max(left, 0);
        top = Math.Max(top, 0);
        right = Math.Min(right, bitmap.Width);
        bottom = Math.Min(bottom, bitmap.Height);

        if (right <= left || bottom <= top)
        {
            return (0, 0);
        }

        var pixels = bitmap.GetPixels(out _);
        long dark = 0;
        long ink = 0;
        long total = 0;

        for (var y = top; y < bottom; y++)
        {
            var rowStart = y * bitmap.RowBytes;
            for (var x = left; x < right; x++)
            {
                if (!InsidePolygon(corners, x + 0.5, y + 0.5))
                {
                    continue;
                }

                total++;
                var offset = rowStart + (x * 4);
                var b = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset);
                var g = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 1);
                var r = System.Runtime.InteropServices.Marshal.ReadByte(pixels, offset + 2);

                if (r < 128 && g < 128 && b < 128)
                {
                    dark++;
                }

                if (r < 245 || g < 245 || b < 245)
                {
                    ink++;
                }
            }
        }

        return total == 0 ? (0, 0) : ((double)ink / total, (double)dark / total);
    }

    /// <summary>Ponto-dentro-de-poligono pelo metodo do raio.</summary>
    private static bool InsidePolygon(PdfPoint[] polygon, double x, double y)
    {
        var inside = false;

        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            var pi = polygon[i];
            var pj = polygon[j];

            if ((pi.Y > y) != (pj.Y > y)
                && x < ((pj.X - pi.X) * (y - pi.Y) / (pj.Y - pi.Y)) + pi.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
