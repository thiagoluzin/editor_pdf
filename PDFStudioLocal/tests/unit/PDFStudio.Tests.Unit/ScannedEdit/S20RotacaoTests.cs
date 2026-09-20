using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.OCR;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20a — a página com <c>/Rotate</c> tem de ser <b>recusada</b> pelo planejador.
/// </summary>
/// <remarks>
/// <para>
/// <b>O defeito que estes testes fecham (medido na revisão da S20).</b> A S20
/// assume que "o bitmap renderizado na resolução da imagem <i>é</i> a grade de
/// amostras do XObject" e verifica isso <b>por dimensão</b>. Dimensão é condição
/// necessária e não suficiente: não diz nada sobre orientação. O bitmap do PDFium
/// é a <b>vista exibida</b> (rotação aplicada) e o XObject está no espaço do
/// <b>conteúdo</b>; numa página com <c>/Rotate 180</c> as dimensões coincidem, o
/// portão antigo aceitava, a máscara caía espelhada e a gravação escrevia a
/// fotografia inteira girada — com o prefixo do arquivo byte-idêntico, ou seja,
/// corrompendo o arquivo do usuário sem nenhum erro.
/// </para>
/// <para>
/// <b>Por que recusar e não converter.</b> Converter é <i>feature</i> (aceitar uma
/// classe de documento que hoje é recusada) e depende de a camada pesquisável da
/// S19 saber representar texto girado, o que o record dela não sabe. O que esta
/// sessão não podia deixar como estava é o meio-termo: aceitar e corromper.
/// </para>
/// <para>
/// <b>Os quatro valores, não só o do achado.</b> A revisão mediu o <c>180</c>
/// (dimensões coincidem) e o <c>90</c> de imagem quadrada (dimensões também
/// coincidem — 600×600 não muda de tamanho ao girar). O <c>90</c>/<c>270</c> de
/// imagem retangular era recusado <i>por acidente</i> de dimensão, com a mensagem
/// errada; o teste cobre os três para que o motivo seja sempre o certo.
/// </para>
/// </remarks>
public sealed class S20RotacaoTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("s20-rotacao-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Temporario preso por handle de leitor: nao invalida o teste.
        }
    }

    // -------------------------------------------------------------------
    //  O portao
    // -------------------------------------------------------------------

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Planejador_RecusaPaginaComRotate(int rotacao)
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);

        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            S20Support.Pagina(LinhaOcrDoValor(scan)),
            [S20Support.Imagem()],
            rotacao);

        Assert.False(plano.SupportsRegionEditing);
        Assert.Empty(plano.Regions);

        // O numero tem de estar na mensagem: "esta pagina esta girada" nao ajuda
        // quem tem dez paginas e precisa saber qual. E o mesmo cuidado das outras
        // recusas da sessao, que listam as duas dimensoes em vez de dizer "a
        // resolucao nao bate".
        Assert.Contains($"/Rotate {rotacao}", plano.Reason, StringComparison.Ordinal);

        // E o motivo tem de ser o da rotacao, nao o da resolucao: com /Rotate 90
        // de imagem retangular a comparacao de dimensao TAMBEM recusa, e a
        // mensagem dela manda renderizar na resolucao da imagem — conselho que
        // nao resolve, porque a resolucao ja estava certa.
        Assert.DoesNotContain("resolucao", plano.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Planejador_RecusaPaginaQuadradaComRotate90()
    {
        // O caso mais perigoso, e o que o portao antigo deixava passar inteiro:
        // numa pagina quadrada com /Rotate 90 o bitmap exibido tem 600x600 e a
        // imagem tambem — a comparacao de dimensao ACEITA, e o arquivo sai girado
        // 90 graus. Sem o portao da rotacao, este teste fica vermelho.
        using var scan = S20Support.Desenhar([LinhaValor()]);

        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            S20Support.Pagina(S20Support.Largura, S20Support.Largura, LinhaOcrDoValor(scan)),
            [S20Support.Imagem(S20Support.Largura, S20Support.Largura)],
            pageRotation: 90);

        Assert.False(plano.SupportsRegionEditing);
        Assert.Contains("/Rotate 90", plano.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Planejador_AceitaPaginaSemRotate()
    {
        // O controle. Sem ele, "recusar sempre" passaria por todos os testes
        // acima — e a edicao de pagina escaneada deixaria de existir.
        using var scan = S20Support.Desenhar([LinhaValor()]);

        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Scanned),
            S20Support.Pagina(LinhaOcrDoValor(scan)),
            [S20Support.Imagem()],
            pageRotation: 0);

        Assert.True(plano.SupportsRegionEditing, plano.Reason);
        Assert.NotEmpty(plano.Regions);
    }

    [Fact]
    public void Planejador_RecusaPaginaDigitalAntesDaRotacao()
    {
        // A ordem dos portoes. Numa pagina DIGITAL e girada, o motivo util e "o
        // texto e vetorial" — a rotacao e um detalhe de como ela e exibida. Se a
        // rotacao viesse primeiro, o usuario de uma pagina digital receberia
        // conselho sobre imagem.
        using var scan = S20Support.Desenhar([LinhaValor()]);

        var plano = ScannedEditPlanner.Plan(
            S20Support.Classificacao(PageKind.Digital),
            S20Support.Pagina(LinhaOcrDoValor(scan)),
            [S20Support.Imagem()],
            pageRotation: 180);

        Assert.False(plano.SupportsRegionEditing);
        Assert.Contains("Digital", plano.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("/Rotate", plano.Reason, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------
    //  Evidencia em arquivo real: a rotacao do arquivo chega ao planejador
    // -------------------------------------------------------------------

    [Fact]
    public void Evidencia_ArquivoRealComRotate180_AnalisadorVeEPlanejadorRecusa()
    {
        // O corpus nao tem NENHUM arquivo com imagem e /Rotate (gap registrado
        // pela S14c), entao a pagina e construida — mas e um PDF de verdade, e a
        // rotacao vem do arquivo, nao do teste. E o unico jeito de provar que o
        // valor que o analisador le e o mesmo que o planejador recusa: um teste
        // que passasse `180` na mao provaria o portao e nao a fiacao.
        using var scan = S20Support.Desenhar([LinhaValor()]);

        var origem = Path.Combine(_dir, "nota-rotacionada.pdf");
        S20Support.EscreverPdf(scan, origem, rotacao: 180);

        var modelo = new PdfAnalyzer().Analyze(origem);
        var pagina = modelo.Pages[0];

        // 1. O analisador le a rotacao do arquivo.
        Assert.Equal(180, pagina.Rotation);

        // 2. A imagem do arquivo continua com as amostras do bitmap: as dimensoes
        //    conferem, e e por isso que o portao antigo aceitava este caso.
        Assert.Single(pagina.ImageObjects);
        var imagem = pagina.ImageObjects[0];
        Assert.Equal(S20Support.Largura, imagem.WidthInSamples);        Assert.Equal(S20Support.Altura, imagem.HeightInSamples);

        var servico = new PdfiumDocumentService();
        using var doc = servico.Open(origem);
        using var render = doc.RenderPage(0, 2.0);
        Assert.Equal(imagem.WidthInSamples, render.Width);
        Assert.Equal(imagem.HeightInSamples, render.Height);

        // 3. O OCR rodou nessa resolucao (e a unica coisa que a S20 exige).
        var ocr = S20Support.Pagina(render.Width, render.Height, LinhaOcrDoValor(scan));

        // 4. ...e mesmo assim o planejador recusa, com o numero na mao.
        var plano = ScannedEditPlanner.Plan(
            new PageClassifier().Classify(pagina), ocr, pagina.ImageObjects, pagina.Rotation);

        Assert.False(plano.SupportsRegionEditing);
        Assert.Contains("/Rotate 180", plano.Reason, StringComparison.Ordinal);

        // 5. O controle no MESMO teste: o mesmo scan sem /Rotate passa. Sem isto,
        //    uma recusa por qualquer outro motivo (imagem inline, XObject
        //    compartilhado, classificacao errada) faria o teste passar dizendo que
        //    mediu a rotacao.
        var semRotacao = Path.Combine(_dir, "nota-normal.pdf");
        S20Support.EscreverPdf(scan, semRotacao);

        var paginaNormal = new PdfAnalyzer().Analyze(semRotacao).Pages[0];
        Assert.Equal(0, paginaNormal.Rotation);

        var planoNormal = ScannedEditPlanner.Plan(
            new PageClassifier().Classify(paginaNormal),
            S20Support.Pagina(render.Width, render.Height, LinhaOcrDoValor(scan)),
            paginaNormal.ImageObjects,
            paginaNormal.Rotation);

        Assert.True(planoNormal.SupportsRegionEditing, planoNormal.Reason);
        Assert.NotEmpty(planoNormal.Regions);
    }

    // -------------------------------------------------------------------
    //  A medicao que sustenta o portao (era sonda descartavel, virou teste)
    // -------------------------------------------------------------------

    [Fact]
    public void Medicao_NaPaginaComRotate180_AGradeExibidaVoltaGirada()
    {
        // <b>Este teste fixa um DEFEITO, nao um comportamento desejado.</b> Ele e
        // a medicao que justifica a recusa, versionada: a revisao da S20 fez esta
        // conta com uma sonda descartavel em %TEMP% e registrou que o achado tinha
        // de virar teste na correcao (PENDENCIAS.md), e nao uma sonda paralela.
        //
        // O metodo: grava a PROPRIA grade exibida de volta como XObject, sem
        // editar nada — que e exatamente o que o caminho sem portao faz. Se o
        // resultado renderizado fosse o original, a grade exibida seria a grade de
        // amostras; sendo o GIRO de 180, nao e. Com o portao, esta gravacao nunca
        // acontece: e por isso que ele existe.
        //
        // <b>Quando este teste ficar vermelho, nao conserte ele: troque-o.</b> No
        // dia em que alguem implementar o tratamento da pagina girada (girar as
        // amostras na gravacao, `Tm` na camada), a gravacao da grade exibida deixa
        // de ser o caminho e o teste de identidade por rotacao descrito em
        // PENDENCIAS.md toma o lugar deste.
        using var scan = PadraoAssimetrico();
        var origem = Path.Combine(_dir, "medicao-rot180.pdf");
        S20Support.EscreverPdf(scan, origem, rotacao: 180);

        var servico = new PdfiumDocumentService();
        SKBitmap exibida;
        using (var doc = servico.Open(origem))
        {
            exibida = doc.RenderPage(0, 2.0);
        }

        using (exibida)
        {
            var imagem = new PdfAnalyzer().Analyze(origem).Pages[0].ImageObjects[0];

            var grade = ImageStreamBuilder.BuildFromRgb(
                SkiaBitmapBridge.ToRgb(exibida), exibida.Width, exibida.Height);
            Assert.True(grade.CanApply, grade.Warning);

            var saida = Path.Combine(_dir, "medicao-rot180-gravado.pdf");
            new IncrementalPatchWriter().ApplyScannedEdit(
                origem,
                saida,
                [new ScannedEditPatch(0, [new ScannedImageReplacement(imagem, grade)], Layer: null)]);

            // O prefixo continua byte-identico: nao e o gravador incremental, e o
            // espaco de coordenadas. E a mesma prova que separou as duas causas na
            // revisao.
            var original = S20Support.Bytes(origem);
            var salvo = S20Support.Bytes(saida);
            Assert.True(
                salvo.Take(original.Length).SequenceEqual(original),
                "O gravador reescreveu o prefixo do arquivo: a diferenca nao e (so) de espaco.");

            SKBitmap depois;
            using (var docDepois = servico.Open(saida))
            {
                depois = docDepois.RenderPage(0, 2.0);
            }

            using (depois)
            {
                Assert.Equal(exibida.Width, depois.Width);
                Assert.Equal(exibida.Height, depois.Height);

                var total = exibida.Width * exibida.Height;
                var igualAoGiro = 0;
                var igualAoOriginal = 0;

                for (var y = 0; y < exibida.Height; y++)
                {
                    for (var x = 0; x < exibida.Width; x++)
                    {
                        var cor = depois.GetPixel(x, y);

                        if (cor == exibida.GetPixel(exibida.Width - 1 - x, exibida.Height - 1 - y))
                        {
                            igualAoGiro++;
                        }

                        if (cor == exibida.GetPixel(x, y))
                        {
                            igualAoOriginal++;
                        }
                    }
                }

                // Medido nesta fixtura: 100,0000 % (exato, pixel a pixel, os
                // 480 000) igual ao giro e 65,0000 % igual ao original. A
                // assercao do giro e EXATA porque o caminho e sem perda (PNG ->
                // Flate com os mesmos bytes de amostra, render 1:1); a do
                // original e uma folga, porque o que ela precisa dizer e que a
                // parte padronizada da pagina saiu do lugar — e ela ocupa 35 %.
                Assert.Equal(total, igualAoGiro);

                // Pendencia da S20a fechada: os numeros medidos saem da
                // EXECUCAO, nao so do comentario — a diferenca entre "medido"
                // e "afirmado num comentario" ja custou caro ao projeto.
                output.WriteLine(
                    $"igual ao giro: {100.0 * igualAoGiro / total:0.0000}% ({igualAoGiro}/{total}); " +
                    $"igual ao original: {100.0 * igualAoOriginal / total:0.0000}% ({igualAoOriginal}/{total})");

                Assert.True(
                    total - igualAoOriginal >= total / 4,
                    $"A gravacao devolveu a propria pagina: so " +
                    $"{100.0 * (total - igualAoOriginal) / total:0.00}% dos pixels mudaram.");
            }
        }
    }

    // -------------------------------------------------------------------

    /// <summary>
    /// Página de padrão <b>assimétrico</b> nos dois eixos, para a orientação ser
    /// medível.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que não a página das outras classes de teste.</b> A da S20 é papel
    /// branco com uma linha de texto — quase toda branca. Girar 180° uma página
    /// branca dá outra página branca: medido, **99,42 %** dos pixels continuam
    /// iguais ao original, e as duas asserções deste teste passavam <i>sem medir
    /// nada</i>. Foi o que a primeira versão deste teste fez. Um teste que compara
    /// orientação precisa de uma imagem que mude quando é girada.
    /// </para>
    /// <para>
    /// <b>O padrão é o da sonda da revisão</b> (blocos em cantos opostos e uma
    /// barra atravessando o topo), de propósito: os números medidos aqui ficam
    /// comparáveis com os do <c>REVISAO_S20.md</c>.
    /// </para>
    /// </remarks>
    private static SKBitmap PadraoAssimetrico()
    {
        var bitmap = new SKBitmap(
            S20Support.Largura, S20Support.Altura, SKColorType.Bgra8888, SKAlphaType.Opaque);

        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        // Barra no topo: gira para a base.
        using var escuro = new SKPaint { Color = new SKColor(30, 30, 30) };
        canvas.DrawRect(new SKRect(0, 0, S20Support.Largura, 60), escuro);

        // Bloco no canto superior esquerdo: gira para o inferior direito.
        using var azul = new SKPaint { Color = new SKColor(40, 60, 160) };
        canvas.DrawRect(new SKRect(20, 120, 220, 300), azul);

        // Bloco no canto inferior direito: gira para o superior esquerdo.
        using var amarelo = new SKPaint { Color = new SKColor(200, 180, 40) };
        canvas.DrawRect(new SKRect(380, 620, 580, 780), amarelo);

        canvas.Flush();
        return bitmap;
    }

    private static TestPageFactory.Linha LinhaValor() =>
        new("R$ 500,00", 60f, 330f, S20Support.Corpo);

    private static OCRObject LinhaOcrDoValor(SKBitmap scan) =>
        S20Support.Linha("p0/o0", "R$ 500,00", S20Support.Tinta(scan), baseline: 330, corpo: S20Support.Corpo);
}
