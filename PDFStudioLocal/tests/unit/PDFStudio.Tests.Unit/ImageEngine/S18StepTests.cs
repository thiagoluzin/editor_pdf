using OpenCvSharp;
using PDFStudio.Imaging;

namespace PDFStudio.Tests.Unit.Imaging;

public class S18StepTests
{
    // --- ToGrayscale ---------------------------------------------------------

    [Fact]
    public void Grayscale_converte_cor_para_1_canal()
    {
        using var doc = TestImageFactory.MakeDocument();
        using var gray = GrayscaleStep.ToGrayscale(doc);

        Assert.Equal(1, gray.Channels());
        Assert.Equal(doc.Width, gray.Width);
        Assert.Equal(doc.Height, gray.Height);
    }

    [Fact]
    public void Grayscale_em_imagem_cinza_e_idempotente()
    {
        using var doc = TestImageFactory.MakeDocument();
        using var gray1 = GrayscaleStep.ToGrayscale(doc);
        using var gray2 = GrayscaleStep.ToGrayscale(gray1);

        Assert.True(MatEqual(gray1, gray2));
    }

    // --- Skew / Deskew -------------------------------------------------------

    [Theory]
    [InlineData(5.0)]
    [InlineData(6.5)]
    [InlineData(-7.0)]
    public void EstimateSkew_recupera_inclinacao_conhecida(double skew)
    {
        using var doc = TestImageFactory.MakeDocument();
        using var g = TestImageFactory.ToGray(doc);
        using var skewed = TestImageFactory.MakeSkewed(g, skew);

        double estimated = SkewStep.EstimateSkew(skewed);

        // EstimateSkew devolve o ângulo de CORREÇÃO (girar a página torta por
        // esse valor a nivela). Para uma página torta de +skew, a correção é
        // -skew. Tolerância de 2° (a varredura é em passos de 0,5°).
        Assert.Equal(-skew, estimated, 2);
    }

    [Fact]
    public void Deskew_alinha_pagina_torta()
    {
        using var doc = TestImageFactory.MakeDocument();
        using var g = TestImageFactory.ToGray(doc);
        using var skewed = TestImageFactory.MakeSkewed(g, 6.0);

        double angle = SkewStep.EstimateSkew(skewed);
        using var level = SkewStep.Deskew(skewed, angle);

        double residual = SkewStep.EstimateSkew(level);
        Assert.Equal(0.0, residual, 2);
    }

    [Fact]
    public void EstimateSkew_em_imagem_sem_texto_retorna_zero()
    {
        using var blank = new Mat(new Size(200, 200), MatType.CV_8UC1, Scalar.All(255));
        double angle = SkewStep.EstimateSkew(blank);
        Assert.Equal(0.0, angle, 5);
    }

    // --- Denoise -------------------------------------------------------------

    [Fact]
    public void Denoise_reduz_erro_de_ruido()
    {
        // Fundo cinza uniforme: o ground-truth é "tudo 128", então qualquer
        // erro medido é ruído de verdade (não estrutura da página).
        using var flat = new Mat(new Size(256, 256), MatType.CV_8UC1, Scalar.All(128));
        using var noisy = TestImageFactory.MakeNoisy(flat, 25.0);

        double noisyError = PixelError(flat, noisy);
        // h (força do filtro) tem que ser da ordem do sigma do ruído: com
        // h = 12 para sigma = 25 o NL-means mal mexe (medido: 11% de redução).
        using var denoised = DenoiseStep.Denoise(noisy, strength: 25.0);
        double denoisedError = PixelError(flat, denoised);

        Assert.True(denoisedError < noisyError * 0.6,
            $"denoisedError={denoisedError} >= noisyError*0.6={noisyError * 0.6}");
    }

    // --- Binarize ------------------------------------------------------------

    [Theory]
    [InlineData(BinarizeMethod.Otsu)]
    [InlineData(BinarizeMethod.Adaptive)]
    public void Binarize_so_deixa_pixels_0_ou_255_com_ambas_as_classes(BinarizeMethod method)
    {
        using var bimodal = TestImageFactory.MakeBimodal();

        using var bin = BinarizeStep.Binarize(bimodal, method);

        var (min, max, nonZero, total) = IntStats(bin);
        Assert.Equal(0.0, min);
        Assert.Equal(255.0, max);
        Assert.True(nonZero > 0, "nenhum pixel claro");
        Assert.True(total - nonZero > 0, "nenhum pixel escuro");
    }

    [Fact]
    public void Binarize_None_nao_aplica_limiar()
    {
        // Meio-tom puro: qualquer limiar jogaria 128 para 0 ou 255. None = identidade.
        using var midtone = new Mat(new Size(200, 200), MatType.CV_8UC1, Scalar.All(128));
        using var gray = BinarizeStep.Binarize(midtone, BinarizeMethod.None);

        Assert.True(MatEqual(midtone, gray));
    }

    // --- Contrast (CLAHE) ----------------------------------------------------

    [Fact]
    public void NormalizeContrast_corrige_desequilibrio_de_sombra()
    {
        using var doc = TestImageFactory.MakeDocument();
        using var g = TestImageFactory.ToGray(doc);
        using var shadowed = TestImageFactory.MakeShadowed(g);

        double before = ShadowImbalance(shadowed);
        using var enhanced = ContrastStep.NormalizeContrast(shadowed);
        double after = ShadowImbalance(enhanced);

        // CLAHE equaliza por bloco: o lado escuro volta a ter a mesma faixa do
        // claro. O desvio-padrão GLOBAL poderia até cair (o degradê some), por
        // isso a métrica aqui é o desequilíbrio entre as metades.
        Assert.True(after < before * 0.6,
            $"sombra não melhorou: before={before}, after={after}");
    }

    // --- Orientation ---------------------------------------------------------

    [Theory]
    [InlineData(Orientation.Rotate0)]
    [InlineData(Orientation.Rotate90)]
    [InlineData(Orientation.Rotate180)]
    [InlineData(Orientation.Rotate270)]
    public void DetectOrientation_identifica_as_4_orientacoes(Orientation expected)
    {
        using var doc = TestImageFactory.MakeDocument();
        using var g = TestImageFactory.ToGray(doc);
        using var oriented = TestImageFactory.MakeOriented(g, expected);

        OrientationResult result = OrientationStep.DetectOrientation(oriented);

        Assert.Equal(expected, result.Orientation);
        Assert.True(result.Confidence > 0.0);
    }

    // --- Perspective (opcional) ---------------------------------------------

    [Fact]
    public void Correct_em_imagem_sem_folha_clara_devolve_clone()
    {
        using var plain = new Mat(new Size(300, 300), MatType.CV_8UC1, Scalar.All(128));
        var (image, corrected) = PerspectiveStep.Correct(plain);

        using (image)
        {
            Assert.False(corrected);
            Assert.True(MatEqual(plain, image));
        }
    }

    [Fact]
    public void Correct_devolve_mat_do_mesmo_tamanho()
    {
        using var doc = TestImageFactory.MakeDocument();
        var (image, corrected) = PerspectiveStep.Correct(doc);
        using (image)
        {
            Assert.Equal(doc.Width, image.Width);
            Assert.Equal(doc.Height, image.Height);
        }
    }

    // --- Helpers -------------------------------------------------------------

    private static bool MatEqual(Mat a, Mat b)
    {
        if (a.Size() != b.Size() || a.Type() != b.Type())
            return false;
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        Cv2.MinMaxLoc(diff, out _, out double maxVal);
        return maxVal == 0;
    }

    private static double PixelError(Mat clean, Mat other)
    {
        using var diff = new Mat();
        Cv2.Absdiff(clean, other, diff);
        using var abs8 = new Mat();
        diff.ConvertTo(abs8, MatType.CV_8UC1);
        var mean = Cv2.Mean(abs8);
        return mean.Val0;
    }

    /// <summary>Diferença de brilho entre as metades — mede o degradê de sombra.</summary>
    private static double ShadowImbalance(Mat gray)
    {
        int half = gray.Width / 2;
        using var left = new Mat(gray, new Rect(0, 0, half, gray.Height));
        using var right = new Mat(gray, new Rect(half, 0, gray.Width - half, gray.Height));
        return Math.Abs(Cv2.Mean(left).Val0 - Cv2.Mean(right).Val0);
    }

    /// <summary>
    /// Fixa o significado das duas projeções (já estiveram trocadas e isso
    /// deslocava a orientação em 90°): horizontal = por linha, vertical = por coluna.
    /// </summary>
    [Fact]
    public void Projecao_horizontal_e_por_linha_vertical_por_coluna()
    {
        // Barra horizontal ocupando a largura inteira: por linha a projeção
        // varia (faixa cheia x resto zero); por coluna é constante.
        using var bar = new Mat(new Size(200, 200), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(bar, new Rect(0, 90, 200, 20), Scalar.All(255), -1);

        double h = ImageStats.HorizontalProjectionVariance(bar);
        double v = ImageStats.VerticalProjectionVariance(bar);

        Assert.True(h > 0, "a projeção por linha deveria variar");
        Assert.Equal(0.0, v, 3);
    }

    private static (double min, double max, long nonZero, long total) IntStats(Mat m)
    {
        Cv2.MinMaxLoc(m, out double minVal, out double maxVal);
        long nonZero = Cv2.CountNonZero(m);
        return (minVal, maxVal, nonZero, (long)m.Width * m.Height);
    }
}
