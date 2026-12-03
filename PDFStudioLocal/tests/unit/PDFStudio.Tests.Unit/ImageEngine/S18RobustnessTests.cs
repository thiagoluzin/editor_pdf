using OpenCvSharp;
using PDFStudio.Imaging;

namespace PDFStudio.Tests.Unit.Imaging;

/// <summary>
/// Robustez do motor (endurecimento da S18): o que acontece quando a entrada é
/// inválida, quando o usuário cancela, e quem é o dono do <see cref="Mat"/>.
/// </summary>
public class S18RobustnessTests
{
    private static PreprocessOptions Scanner => PreprocessOptions.FromProfile(PreprocessProfile.Scanner);

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void HaloCleanupPreservesSixteenBitPaperInkAndAlpha(int channels)
    {
        using var image = new Mat(40, 80, MatType.CV_16UC(channels), new Scalar(46001, 45002, 44003, 32775));
        using (var halo = new Mat(image, new Rect(15, 15, 50, 11))) halo.SetTo(new Scalar(57000, 56000, 55000, 32775));
        using (var ink = new Mat(image, new Rect(15, 18, 50, 5))) ink.SetTo(new Scalar(4501, 3502, 2503, 32775));
        using var result = ImagePreprocessor.Process(image, PreprocessOptions.FromProfile(PreprocessProfile.TextHalos));
        Assert.Equal(image.Type(), result.Type());
        for (int c = 0; c < channels; c++)
        {
            using var before = image.ExtractChannel(c);
            using var after = result.ExtractChannel(c);
            foreach (int row in new[] { 6, 20, 34 })
                Assert.Equal(before.At<ushort>(row, 40), after.At<ushort>(row, 40));
            if (c == 3) Assert.Equal(0d, Cv2.Norm(before, after));
            else
            {
                Assert.True(before.At<ushort>(16, 40) > before.At<ushort>(6, 40) + 10000);
                Assert.InRange(Math.Abs(after.At<ushort>(16, 40) - before.At<ushort>(6, 40)), 0, 129);
            }
        }
    }

    [Fact]
    public void Imagem_vazia_e_recusada_com_erro_claro_em_toda_etapa()
    {
        // Sem a guarda, um Mat 0x0 chega ao OpenCV e estoura com assertion
        // (-215) e OpenCvSharpException — erro que não diz nada ao chamador.
        using var empty = new Mat();

        Assert.Throws<ArgumentException>(() => GrayscaleStep.ToGrayscale(empty));
        Assert.Throws<ArgumentException>(() => SkewStep.EstimateSkew(empty));
        Assert.Throws<ArgumentException>(() => SkewStep.Deskew(empty, 0));
        Assert.Throws<ArgumentException>(() => DenoiseStep.Denoise(empty));
        Assert.Throws<ArgumentException>(() => BinarizeStep.Binarize(empty, BinarizeMethod.Otsu));
        Assert.Throws<ArgumentException>(() => ContrastStep.NormalizeContrast(empty));
        Assert.Throws<ArgumentException>(() => OrientationStep.DetectOrientation(empty));
        Assert.Throws<ArgumentException>(() => OrientationStep.RotateToUpright(empty, Orientation.Rotate0));
        Assert.Throws<ArgumentException>(() => { _ = PerspectiveStep.Correct(empty); });
        Assert.Throws<ArgumentException>(() => { using var _ = ImagePreprocessor.Process(empty, Scanner); });
        Assert.Throws<ArgumentException>(() => { _ = PreprocessPreview.Generate(empty, Scanner); });
    }

    [Fact]
    public void Token_ja_cancelado_aborta_o_pipeline()
    {
        using var doc = TestImageFactory.MakeDocument();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => { using var _ = ImagePreprocessor.Process(doc, Scanner, cts.Token); });
    }

    [Fact]
    public void Denoise_respeita_o_cancelamento()
    {
        // Por etapa, e não só pelo pipeline: se o teste medisse apenas o
        // pipeline, outra etapa com o mesmo check absorveria a mutação e o
        // relatório diria "PEGA" sem provar nada sobre o denoise.
        using var doc = TestImageFactory.MakeDocument();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => { using var _ = DenoiseStep.Denoise(doc, ct: cts.Token); });
    }

    [Fact]
    public void Processar_nao_consome_nem_altera_a_imagem_de_origem()
    {
        using var doc = TestImageFactory.MakeDocument();
        using var snapshot = doc.Clone();

        using (var result = ImagePreprocessor.Process(doc, Scanner))
        {
            Assert.NotNull(result);
        }

        // O chamador continua dono do Mat dele: intacto e utilizável depois.
        Assert.Equal(snapshot.Width, doc.Width);
        Assert.Equal(snapshot.Height, doc.Height);
        Assert.True(SamePixels(snapshot, doc));

        // E continua processável (não ficou em estado zumbi).
        using var again = ImagePreprocessor.Process(doc, Scanner);
        Assert.NotNull(again);
    }

    private static bool SamePixels(Mat a, Mat b)
    {
        if (a.Size() != b.Size() || a.Type() != b.Type())
            return false;
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        Cv2.MinMaxLoc(diff, out _, out double maxVal);
        return maxVal == 0;
    }
}
