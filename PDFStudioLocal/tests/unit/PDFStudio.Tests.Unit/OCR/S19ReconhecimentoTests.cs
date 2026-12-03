using PDFStudio.DocumentModel;
using PDFStudio.OCR;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// Definicao de pronto da S19 que depende do motor inteiro.
/// </summary>
/// <remarks>
/// <para>
/// <b>Estes testes precisam dos modelos em disco</b> (<c>models/ocr/</c>), que
/// nao vao no git. Sem eles o teste <b>falha com instrucao de download</b>, e
/// nao passa: silenciar a ausencia transformaria "OCR nao instalado" em "OCR
/// funcionando".
/// </para>
/// </remarks>
/// <summary>
/// Roda o OCR <b>uma vez</b> na pagina de portugues e reparte o resultado.
/// </summary>
/// <remarks>
/// <b>Por que uma fixture de classe.</b> Cada passada custa alguns segundos de
/// CPU, e tres testes sobre a mesma pagina custariam tres passadas. Alem do
/// tempo, isso disputa CPU com o teste de orcamento da S06, que roda em
/// paralelo. A fixture nao esconde nada: os tres testes continuam independentes
/// nas assercoes, so compartilham a entrada.
/// </remarks>
public sealed class PaginaPortuguesFixture : IDisposable
{
    public PaginaPortuguesFixture()
    {
        using var pagina = TestPageFactory.PaginaPortugues(escala: 2);
        Resultado = OcrTestSupport.MotorPadrao.Recognize(pagina, pageIndex: 0);
    }

    public OcrPage Resultado { get; }

    public void Dispose()
    {
    }
}

[Collection(OcrCollection.Name)]
[CollectionDefinition("Tempo de OCR por página", DisableParallelization = true)]
public sealed class OcrTimingCollection { }

[Collection("Tempo de OCR por página")]
public sealed class S19ReconhecimentoTests : IClassFixture<PaginaPortuguesFixture>
{
    private readonly OcrPage _pagina;

    public S19ReconhecimentoTests(PaginaPortuguesFixture fixture) => _pagina = fixture.Resultado;

    [Fact]
    public void PaginaPortugues_ConfiancaMediaAcimaDe90PorCento()
    {
        var resultado = _pagina;

        Assert.True(resultado.HasText, "Nenhuma linha foi reconhecida.");
        Assert.True(
            resultado.MeanConfidence > 0.90,
            $"Confianca media {resultado.MeanConfidence:F4} abaixo de 0,90. " +
            $"Linhas: {string.Join(" | ", resultado.Objects.Select(o => $"{o.Text} ({o.Confidence:F2})"))}");
    }

    [Fact]
    public void PaginaPortugues_TextoBateComOQueFoiDesenhado()
    {
        var resultado = _pagina;

        var esperadas = new[]
        {
            "RELATORIO DE AUDITORIA INTERNA",
            "O presente documento descreve os procedimentos",
            "adotados na verificacao das demonstracoes",
            "financeiras do exercicio encerrado em 2025.",
            "Foram analisados contratos, notas fiscais e",
            "relatorios de conformidade emitidos pelas areas",
            "de controladoria e de gestao de riscos.",
            "Conclusao: os controles avaliados sao",
            "satisfatorios e estao documentados.",
        };

        Assert.Equal(esperadas.Length, resultado.Objects.Count);
        Assert.Equal(esperadas, resultado.Objects.Select(o => o.Text).ToArray());
    }

    [Fact]
    public void PaginaPortugues_RegistraTempoPorPagina()
    {
        // O DoD pede o tempo por pagina registrado. Medido nesta maquina
        // (CPU only, ONNX Runtime, pagina sintetica de 9 linhas):
        //   1190x1684 (~144 dpi)  -> ~4,7 s   confianca 0,998
        //   1785x2526 (~216 dpi)  -> ~8,4 s   confianca 0,993
        //   2380x3368 (~288 dpi)  -> ~11,9 s  confianca 0,992
        // O numero nao muda com o numero de threads do ONNX (medido 8,4 s tanto
        // com 1 thread quanto com o default): o gargalo e o reconhecedor sobre
        // recortes pequenos, nao o detector.
        //
        // O teto de 30 s NAO e um orcamento: e a guarda contra uma regressao de
        // ordem de grandeza (ex.: o detector passar a rodar na resolucao cheia).
        Assert.True(
            _pagina.Elapsed < TimeSpan.FromSeconds(30),
            $"Pagina de {_pagina.BitmapWidth}x{_pagina.BitmapHeight} levou " +
            $"{_pagina.Elapsed.TotalSeconds:F1} s (referencia medida: ~4,7 s nesta resolucao).");
    }

    [Fact]
    public void LinhaNoCantoMantemCoordenadasNaPaginaBranca()
    {
        const string caption = "Folha local";
        using var bitmap = TestPageFactory.Renderizar(1280, 960, [new(caption, 890, 810, 32)]);
        var ink = TestPageFactory.CaixaDaTinta(bitmap);
        var found = Assert.Single(OcrTestSupport.MotorPadrao.Recognize(bitmap).Objects);
        Assert.Equal(caption, found.Text);
        Assert.InRange(Math.Abs(found.X + found.Width / 2 - ink.X - ink.Width / 2.0), 0, 4);
        Assert.InRange(Math.Abs(found.Y + found.Height / 2 - ink.Y - ink.Height / 2.0), 0, 4);
    }

    [Fact]
    public void CorDoOcrEmCinzaEBgraMantemOsValoresDosCanais()
    {
        using var gray = new OpenCvSharp.Mat(20, 50, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(235));
        OpenCvSharp.Cv2.Rectangle(gray, new OpenCvSharp.Rect(10, 4, 16, 12), OpenCvSharp.Scalar.All(27), -1);
        var style = OcrStyleEstimator.Estimate(gray);
        Assert.Equal(new ModelColor(255, 27, 27, 27), style.Ink);
        Assert.Equal(new ModelColor(255, 235, 235, 235), style.Background);
        using var bgra = new OpenCvSharp.Mat(20, 50, OpenCvSharp.MatType.CV_8UC4, new OpenCvSharp.Scalar(231, 235, 239, 255));
        OpenCvSharp.Cv2.Rectangle(bgra, new OpenCvSharp.Rect(10, 4, 16, 12), new OpenCvSharp.Scalar(45, 32, 27, 255), -1);
        var colored = OcrStyleEstimator.Estimate(bgra);
        Assert.Equal(new ModelColor(255, 27, 32, 45), colored.Ink);
        Assert.Equal(new ModelColor(255, 239, 235, 231), colored.Background);
    }

    [Fact]
    public void UmaLinha_CaixaFicaCentradaNaTinta()
    {
        const string texto = "Relatorio financeiro consolidado";
        using var pagina = TestPageFactory.Renderizar(
            900,
            200,
            [new TestPageFactory.Linha(texto, 80f, 120f, 44f)]);

        var tinta = TestPageFactory.CaixaDaTinta(pagina);
        var motor = OcrTestSupport.MotorPadrao;

        var resultado = motor.Recognize(pagina, pageIndex: 0);

        var objeto = Assert.Single(resultado.Objects);
        Assert.Equal(texto, objeto.Text);

        // Centro a centro: a caixa do DBNet e expandida pelo unclip, entao nao
        // pode ser comparada em tamanho — mas tem de estar CENTRADA na tinta.
        var centroCaixaX = objeto.X + (objeto.Width / 2.0);
        var centroTintaX = tinta.X + (tinta.Width / 2.0);
        var centroCaixaY = objeto.Y + (objeto.Height / 2.0);
        var centroTintaY = tinta.Y + (tinta.Height / 2.0);

        Assert.True(
            Math.Abs(centroCaixaX - centroTintaX) < 3.0,
            $"Centro horizontal fora: caixa {centroCaixaX:F1} vs tinta {centroTintaX:F1}");
        Assert.True(
            Math.Abs(centroCaixaY - centroTintaY) < 3.0,
            $"Centro vertical fora: caixa {centroCaixaY:F1} vs tinta {centroTintaY:F1}");

        // E a caixa tem de COBRIR a tinta: o unclip expande, nunca encolhe.
        Assert.True(
            objeto.X <= tinta.X + 3 && objeto.Y <= tinta.Y + 3 &&
            objeto.X + objeto.Width >= tinta.X + tinta.Width - 3 &&
            objeto.Y + objeto.Height >= tinta.Y + tinta.Height - 3,
            $"Caixa ({objeto.X:F0},{objeto.Y:F0},{objeto.Width:F0}x{objeto.Height:F0}) " +
            $"nao cobre a tinta ({tinta.X:F0},{tinta.Y:F0},{tinta.Width:F0}x{tinta.Height:F0})");
    }

    [Fact]
    public void PaginaEmBranco_NaoFalhaEDevolveNada()
    {
        using var pagina = TestPageFactory.Renderizar(600, 800, []);
        var motor = OcrTestSupport.MotorPadrao;

        var resultado = motor.Recognize(pagina, pageIndex: 3);

        Assert.False(resultado.HasText);
        Assert.Empty(resultado.Objects);
        Assert.Equal(0, resultado.MeanConfidence);
        Assert.Equal(3, resultado.PageIndex);
    }

    [Fact]
    public void PaginaPortugues_AgrupaQuatroParagrafos()
    {
        var resultado = _pagina;

        // Titulo (1) + bloco de 3 + bloco de 3 + bloco de 2.
        var grupos = resultado.Objects.GroupBy(o => o.Paragraph).ToArray();
        var obtido = grupos.Select(g => g.Count()).ToArray();
        var alturas = string.Join(",", resultado.Objects.Select(o => o.Height.ToString("F1")));
        Assert.True(
            string.Join(",", obtido) == "1,3,3,2",
            $"Paragrafos obtidos: {string.Join(",", obtido)} (alturas: {alturas})");

        // Dentro de cada paragrafo o indice de linha comeca em zero.
        foreach (var grupo in grupos)
        {
            Assert.Equal([.. Enumerable.Range(0, grupo.Count())], grupo.Select(o => o.Line).ToArray());
        }
    }

    [Fact]
    public void CancelamentoJaPedido_LancaAntesDeCarregarModelo()
    {
        using var pagina = TestPageFactory.PaginaPortugues(escala: 1);
        var motor = OcrTestSupport.MotorPadrao;
        using var cancelado = new CancellationTokenSource();
        cancelado.Cancel();

        Assert.Throws<OperationCanceledException>(() => motor.Recognize(pagina, 0, null, cancelado.Token));
    }
}
