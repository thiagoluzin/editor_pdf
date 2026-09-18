using PDFStudio.Compression;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;
using Xunit;

namespace PDFStudio.Tests.Unit.Compression;

/// <summary>
/// S24 — leitura dos pixels de uma imagem do PDF, em arquivo real do corpus.
/// </summary>
/// <remarks>
/// <b>Guarda de vacuidade:</b> todo teste confere <c>CanRead</c> antes de olhar
/// os bytes. Um leitor que devolvesse um array do tamanho certo e todo zerado
/// passaria num teste que só medisse <c>Rgb.Length</c> — por isso o teste de
/// cores afirma os canais, não o comprimento.
/// </remarks>
public sealed class S24PixelReaderTests
{
    private readonly ImagePixelReader _reader = new();

    [Theory]
    [InlineData("hard-08-imagens-inline-xobject.pdf", 2, 2)]
    [InlineData("hard-15-misto-imagem-texto.pdf", 4, 4)]
    public void Le_no_tamanho_nativo_declarado_no_modelo(string file, int width, int height)
    {
        var pixels = _reader.Read(AnalysisTestSupport.CorpusPath(file), PrimeiraImagem(file));

        Assert.True(pixels.CanRead, pixels.Reason);
        Assert.Equal(width, pixels.Width);
        Assert.Equal(height, pixels.Height);
        Assert.Equal(width * height * 3, pixels.Rgb!.Length);
    }

    [Fact]
    public void Os_pixels_sao_os_da_imagem_e_nao_um_array_zerado()
    {
        // hard-08: XObject RGB 2x2 — linha 0 = vermelho, verde; linha 1 = azul,
        // branco. É o mesmo stream que o ImageExtractionTests usa para provar
        // que o PNG extraído não está em branco.
        const string file = "hard-08-imagens-inline-xobject.pdf";

        var pixels = _reader.Read(AnalysisTestSupport.CorpusPath(file), PrimeiraImagem(file));

        Assert.True(pixels.CanRead, pixels.Reason);
        var rgb = pixels.Rgb!;

        AssertPixel(rgb, 0, 0, 2, 255, 0, 0);    // vermelho
        AssertPixel(rgb, 1, 0, 2, 0, 255, 0);    // verde
        AssertPixel(rgb, 0, 1, 2, 0, 0, 255);    // azul
        AssertPixel(rgb, 1, 1, 2, 255, 255, 255);// branco
    }

    [Fact]
    public void Bloco_novo_e_recusado_antes_de_ler_pixels()
    {
        // A guarda vem antes de qualquer acesso ao arquivo: um bloco inserido
        // não está no PDF, e o ImageIndex dele vale 0 (a PRIMEIRA imagem da
        // página) — ler "os pixels" devolveria os de outra imagem.
        var inserido = new ImageObject
        {
            Id = "p0/img1",
            PageIndex = 0,
            IsInserted = true,
            WidthInSamples = 4,
            HeightInSamples = 4,
        };

        var pixels = _reader.Read(
            AnalysisTestSupport.CorpusPath("hard-15-misto-imagem-texto.pdf"),
            inserido);

        Assert.False(pixels.CanRead);
        Assert.Contains("ainda não está no arquivo", pixels.Reason);
    }

    [Fact]
    public void Imagem_que_nao_existe_na_pagina_e_recusada()
    {
        var foraDaFaixa = new ImageObject
        {
            Id = "p0/i99",
            PageIndex = 0,
            WidthInSamples = 4,
            HeightInSamples = 4,
            ImageIndex = 99,
        };

        var pixels = _reader.Read(
            AnalysisTestSupport.CorpusPath("hard-15-misto-imagem-texto.pdf"),
            foraDaFaixa);

        Assert.False(pixels.CanRead);
        Assert.Contains("não foi encontrada na página", pixels.Reason);
    }

    [Fact]
    public void Os_pixels_lidos_alimentam_o_reamostrador_sem_erro()
    {
        // O encadeamento que a compressão precisa: ler do arquivo e reduzir.
        // Sem este teste, leitor e reamostrador poderiam divergir em contrato
        // (por exemplo, um produzir RGBA e o outro esperar RGB) e nenhum dos
        // dois falharia sozinho.
        const string file = "hard-15-misto-imagem-texto.pdf";
        var pixels = _reader.Read(AnalysisTestSupport.CorpusPath(file), PrimeiraImagem(file));
        Assert.True(pixels.CanRead, pixels.Reason);

        var resampler = new ImageResampler();
        var reduzido = resampler.ResampleToRgb(pixels.Rgb!, pixels.Width, pixels.Height, 2, 2);

        Assert.Equal(2 * 2 * 3, reduzido.Length);
    }

    // ------------------------------------------------------------------ apoio

    private static void AssertPixel(
        byte[] rgb,
        int x,
        int y,
        int width,
        byte r,
        byte g,
        byte b)
    {
        var i = ((y * width) + x) * 3;
        Assert.Equal(r, rgb[i + 0]);
        Assert.Equal(g, rgb[i + 1]);
        Assert.Equal(b, rgb[i + 2]);
    }

    private static ImageObject PrimeiraImagem(string file) =>
        AnalysisTestSupport.Analyze(file).Pages[0].ImageObjects[0];
}
