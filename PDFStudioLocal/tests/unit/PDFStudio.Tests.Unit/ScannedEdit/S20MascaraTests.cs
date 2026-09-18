using OpenCvSharp;
using PDFStudio.Imaging;
using PDFStudio.ScannedEdit;
using PDFStudio.Tests.Unit.OCR;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.ScannedEdit;

/// <summary>
/// S20 — os dois passos puros de imagem: a máscara do texto antigo e a
/// reconstrução do fundo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que estes testes existem separados dos de edição.</b> Máscara errada e
/// fundo errado <b>não estouram</b>: deixam fantasma e mancha, que só aparecem a
/// 200% de zoom. Medir cada passo com número (pixels na máscara, desvio da
/// moldura, tinta restante) é o que transforma "ficou bom" em verificação.
/// </para>
/// <para>
/// <b>A conta do limiar de fantasma.</b> O mapa de tinta marca o pixel que se
/// afasta do fundo local em mais de <c>InkThreshold = 40</c>. Num papel branco
/// (255), isso é <c>gray &lt; 215</c>. Então "não sobrou fantasma" é exatamente
/// "não há pixel com cinza abaixo de 215 dentro da região" — e é isso que o
/// teste mede, em vez de um "escuro o bastante" arbitrário.
/// </para>
/// </remarks>
public sealed class S20MascaraTests
{
    /// <summary>Limiar de tinta+halo num papel branco, derivado de InkThreshold.</summary>
    private const int LimiarFantasma = 215;

    [Fact]
    public void Mascara_CobreATintaToda_E_NaoOPapelInteiro()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var regiao = RegiaoDoValor(scan);

        using var pagina = SkiaBitmapBridge.ToMat(scan);
        var (mask, relatorio) = TextMaskBuilder.BuildWithReport(pagina, [regiao.Polygon]);

        Assert.Equal(1, relatorio.Regions);
        Assert.True(relatorio.InkPixels > 0, "A mascara saiu vazia.");

        // A mascara e a tinta, nao a caixa: se fosse a caixa, o numero seria
        // ~caixa inteira (260x44 = 11.440).
        var areaCaixa = regiao.Bounds.Width * regiao.Bounds.Height;
        Assert.True(
            relatorio.InkPixels < areaCaixa * 0.75,
            $"A mascara marcou {relatorio.InkPixels} de {areaCaixa} pixels da caixa: parece a caixa inteira.");

        // E cobre a tinta TODA: nenhum pixel de letra pode ficar de fora, senao
        // ele sobrevive a reconstrucao e vira fantasma.
        var fora = 0;
        for (var y = regiao.Bounds.Y; y < regiao.Bounds.Y + regiao.Bounds.Height; y++)
        {
            for (var x = regiao.Bounds.X; x < regiao.Bounds.X + regiao.Bounds.Width; x++)
            {
                var cor = scan.GetPixel(x, y);
                if (cor.Red < 128 && mask.At<byte>(y, x) == 0)
                {
                    fora++;
                }
            }
        }

        Assert.Equal(0, fora);
    }

    [Fact]
    public void Reconstrucao_ZeraATintaDentroDaRegiao()
    {
        // A prova direta de "sem fantasma": depois de reconstruir, nao pode
        // existir dentro da regiao NENHUM pixel que o mapa de tinta marcaria.
        // Se a mascara deixou uma borda de fora, ela aparece aqui como contagem.
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var regiao = RegiaoDoValor(scan);

        using var pagina = SkiaBitmapBridge.ToMat(scan);
        using var mask = TextMaskBuilder.Build(pagina, [regiao.Polygon]);
        var (fundo, relatorio) = BackgroundReconstructor.Reconstruct(pagina, mask);

        using (fundo)
        {
            using var bitmap = SkiaBitmapBridge.ToBitmap(fundo);
            var area = (
                regiao.Bounds.X, regiao.Bounds.Y, regiao.Bounds.Width, regiao.Bounds.Height);

            Assert.Equal(0, S20Support.PixelsEscuros(bitmap, area, LimiarFantasma));
            Assert.True(relatorio.FilledPixels > 0);
        }
    }

    [Fact]
    public void PapelPautado_MascaraPoupaAPauta()
    {
        using var scan = S20Support.Desenhar([LinhaValor()], pauta: true);
        var regiao = RegiaoDoValor(scan);

        using var pagina = SkiaBitmapBridge.ToMat(scan);
        var (mask, relatorio) = TextMaskBuilder.BuildWithReport(pagina, [regiao.Polygon]);

        Assert.True(
            relatorio.PreservedRuleRows > 0,
            "Nenhuma linha de pauta foi poupada: a reconstrucao abriria um buraco na pauta.");

        var area = (regiao.Bounds.X, regiao.Bounds.Y, regiao.Bounds.Width, regiao.Bounds.Height);
        var pauta = S20Support.EncontrarPauta(scan, area);
        Assert.True(pauta >= 0, "O teste nao achou a pauta na imagem.");

        var marcados = 0;
        for (var x = regiao.Bounds.X; x < regiao.Bounds.X + regiao.Bounds.Width; x++)
        {
            if (mask.At<byte>(pauta, x) != 0)
            {
                marcados++;
            }
        }

        Assert.Equal(0, marcados);
    }

    [Fact]
    public void TextoEscritoSobreAPauta_MascaraPoupaARegua()
    {
        // Caso de papel pautado real: escreve-se EM CIMA da linha e os
        // descendentes cruzam a régua (a vírgula de "500,00" desce abaixo da
        // linha de base, que está na própria pauta).
        //
        // Este é o único teste em que a ORDEM dos dois passos da máscara decide
        // o resultado. Limpar a régua e dilatar DEPOIS re-marca a linha onde o
        // texto a encosta (o kernel de 5x5 alcança duas linhas) e a
        // reconstrução apaga justamente o pedaço de régua sob as letras — a
        // pauta sai com um buraco. Limpar depois da dilatação devolve a régua
        // inteira.
        using var scan = S20Support.Desenhar(
            [new TestPageFactory.Linha("R$ 500,00", 60f, 340f, S20Support.Corpo)], pauta: true);

        // A faixa, e não a página inteira: a região tem de ser a da linha, senão
        // o texto nunca chega a 2 px da régua e o teste não mede a interação.
        var regiao = S20Support.Regiao(S20Support.Linha(
            "p0/o0",
            "R$ 500,00",
            S20Support.TintaNaFaixa(scan, 300, 400),
            baseline: 340,
            corpo: S20Support.Corpo));

        var area = (regiao.Bounds.X, regiao.Bounds.Y, regiao.Bounds.Width, regiao.Bounds.Height);
        var pauta = S20Support.EncontrarPauta(scan, area);
        Assert.True(pauta >= 0, "O teste nao achou a pauta dentro da regiao: nao prova nada.");

        using var pagina = SkiaBitmapBridge.ToMat(scan);
        var (mask, relatorio) = TextMaskBuilder.BuildWithReport(pagina, [regiao.Polygon]);

        Assert.True(
            relatorio.PreservedRuleRows > 0,
            "Nenhuma linha de pauta foi poupada: a reconstrucao abriria um buraco na pauta.");

        var marcados = 0;
        for (var x = regiao.Bounds.X; x < regiao.Bounds.X + regiao.Bounds.Width; x++)
        {
            if (mask.At<byte>(pauta, x) != 0)
            {
                marcados++;
            }
        }

        Assert.Equal(0, marcados);
    }

    [Fact]
    public void Reconstrucao_NaoEscreveForaDaMascara()
    {
        using var scan = S20Support.Desenhar([LinhaValor()], FundoScan.Sombra);
        var regiao = RegiaoDoValor(scan);

        using var pagina = SkiaBitmapBridge.ToMat(scan);
        using var mask = TextMaskBuilder.Build(pagina, [regiao.Polygon]);
        var (fundo, _) = BackgroundReconstructor.Reconstruct(pagina, mask);

        using (fundo)
        {
            // Só os pixels da máscara podem ter mudado. É a garantia de que o
            // inpainting não "vaza" para o resto da foto — a diferença entre um
            // remendo e uma mancha.
            var fora = 0;
            for (var y = 0; y < pagina.Rows; y++)
            {
                for (var x = 0; x < pagina.Cols; x++)
                {
                    if (mask.At<byte>(y, x) != 0)
                    {
                        continue;
                    }

                    if (pagina.At<Vec3b>(y, x) != fundo.At<Vec3b>(y, x))
                    {
                        fora++;
                    }
                }
            }

            Assert.Equal(0, fora);
        }
    }

    [Fact]
    public void FundoLiso_EscolheCorDominante_PelaMedida()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        var regiao = RegiaoDoValor(scan);

        using var pagina = SkiaBitmapBridge.ToMat(scan);
        using var mask = TextMaskBuilder.Build(pagina, [regiao.Polygon]);
        var (fundo, relatorio) = BackgroundReconstructor.Reconstruct(pagina, mask);

        using (fundo)
        {
            Assert.Equal(BackgroundFill.DominantColor, relatorio.Fill);
            Assert.NotNull(relatorio.DominantColor);
            Assert.Equal(255, relatorio.DominantColor!.Value.R);
            Assert.True(
                relatorio.BorderStdDev <= BackgroundOptions.Default.FlatnessThreshold,
                $"Desvio {relatorio.BorderStdDev:0.##} acima do limiar de fundo liso.");
        }
    }

    [Fact]
    public void FotoComSombra_EscolheInpaint_PelaMedida()
    {
        using var scan = S20Support.Desenhar([LinhaValor()], FundoScan.Sombra);
        var regiao = RegiaoDoValor(scan);

        using var pagina = SkiaBitmapBridge.ToMat(scan);
        using var mask = TextMaskBuilder.Build(pagina, [regiao.Polygon]);
        var (fundo, relatorio) = BackgroundReconstructor.Reconstruct(pagina, mask);

        using (fundo)
        {
            Assert.Equal(BackgroundFill.Inpaint, relatorio.Fill);
            Assert.Null(relatorio.DominantColor);
            Assert.True(
                relatorio.BorderStdDev > BackgroundOptions.Default.FlatnessThreshold,
                $"Desvio {relatorio.BorderStdDev:0.##} abaixo do limiar: nao havia estrutura para preservar.");
        }
    }

    [Fact]
    public void MascaraVazia_DevolveAImagemIntacta()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        using var pagina = SkiaBitmapBridge.ToMat(scan);
        using var vazia = new Mat(pagina.Size(), MatType.CV_8UC1, Scalar.All(0));

        var (fundo, relatorio) = BackgroundReconstructor.Reconstruct(pagina, vazia);

        using (fundo)
        {
            // "Nada a apagar" e o resultado certo, e nao um erro: um fundo
            // "reconstruido" sem mascara inventaria pixels.
            Assert.Equal(0, relatorio.FilledPixels);
            Assert.Equal(0, Cv2.Norm(pagina, fundo, NormTypes.L1));
        }
    }

    [Fact]
    public void Reconstrucao_RecusaMascaraDeOutroTamanho()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        using var pagina = SkiaBitmapBridge.ToMat(scan);
        using var menor = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(255));

        var erro = Assert.Throws<ArgumentException>(
            () => BackgroundReconstructor.Reconstruct(pagina, menor));

        Assert.Contains("nao tem o tamanho da imagem", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mascara_RecusaRegiaoComMenosDeTresPontos()
    {
        using var scan = S20Support.Desenhar([LinhaValor()]);
        using var pagina = SkiaBitmapBridge.ToMat(scan);

        var erro = Assert.Throws<ArgumentException>(
            () => TextMaskBuilder.Build(pagina, [[new Point(10, 10), new Point(20, 20)]]));

        Assert.Contains("3 pontos", erro.Message, StringComparison.Ordinal);
    }

    private static TestPageFactory.Linha LinhaValor() =>
        new("R$ 500,00", 60f, 330f, S20Support.Corpo);

    private static ScannedEditRegion RegiaoDoValor(SKBitmap scan) =>
        S20Support.Regiao(
            S20Support.Linha(
                "p0/o0", "R$ 500,00", S20Support.Tinta(scan), baseline: 330, corpo: S20Support.Corpo));
}
