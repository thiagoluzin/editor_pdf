using System.Diagnostics;
using OpenCvSharp;
using PDFStudio.Imaging;

namespace PDFStudio.Tests.Unit.Imaging;

[Collection(ImageEngineCollection.Name)]
public class S18PipelineTests
{
    // --- Perfis --------------------------------------------------------------

    [Fact]
    public void Original_nao_altera_a_imagem()
    {
        using var doc = TestImageFactory.MakeDocument();
        var options = PreprocessOptions.FromProfile(PreprocessProfile.Original);

        using var result = ImagePreprocessor.Process(doc, options);

        Assert.True(SamePixels(doc, result));
    }

    [Fact]
    public void Scanner_gera_imagem_binaria_de_1_canal()
    {
        using var doc = TestImageFactory.MakeDocument();
        var options = PreprocessOptions.FromProfile(PreprocessProfile.Scanner);

        using var result = ImagePreprocessor.Process(doc, options);

        Assert.Equal(1, result.Channels());
        var (min, max, _, _) = Stats(result);
        Assert.Equal(0.0, min);
        Assert.Equal(255.0, max);
    }

    [Fact]
    public void PhonePhoto_gera_imagem_binaria_de_1_canal()
    {
        using var doc = TestImageFactory.MakeDocument();
        var options = PreprocessOptions.FromProfile(PreprocessProfile.PhonePhoto);

        using var result = ImagePreprocessor.Process(doc, options);

        Assert.Equal(1, result.Channels());
        var (min, max, _, _) = Stats(result);
        Assert.Equal(0.0, min);
        Assert.Equal(255.0, max);
    }

    // --- DoD: skew 5-7° alinhado --------------------------------------------

    [Fact]
    public void Scanner_corrige_inclinacao_e_reporta_o_angulo()
    {
        using var doc = TestImageFactory.MakeDocument();
        using var g = TestImageFactory.ToGray(doc);
        using var skewed = TestImageFactory.MakeSkewed(g, 6.0);
        var options = PreprocessOptions.FromProfile(PreprocessProfile.Scanner);

        var (image, report) = ImagePreprocessor.ProcessWithReport(skewed, options);
        using (image)
        {
            // O relatório expõe o ângulo de CORREÇÃO (ver S18StepTests).
            Assert.Equal(-6.0, report.SkewAngle, 2);
            double residual = SkewStep.EstimateSkew(image);
            Assert.Equal(0.0, residual, 2);
        }
    }

    // --- DoD: orientação em 10 amostras -------------------------------------

    [Fact]
    public void DetectOrientation_acerta_10_amostras()
    {
        var amostras = new[]
        {
            Orientation.Rotate0, Orientation.Rotate0, Orientation.Rotate90,
            Orientation.Rotate90, Orientation.Rotate180, Orientation.Rotate180,
            Orientation.Rotate270, Orientation.Rotate270, Orientation.Rotate90,
            Orientation.Rotate180,
        };

        foreach (var expected in amostras)
        {
            using var doc = TestImageFactory.MakeDocument();
            using var g = TestImageFactory.ToGray(doc);
            using var oriented = TestImageFactory.MakeOriented(g, expected);

            OrientationResult result = OrientationStep.DetectOrientation(oriented);
            Assert.Equal(expected, result.Orientation);
        }
    }

    // --- DoD: 50 páginas sem estouro de memória ------------------------------

    [Fact]
    public void Processa_50_paginas_sem_estourar_memoria()
    {
        var options = PreprocessOptions.FromProfile(PreprocessProfile.Scanner);
        long before = ProcessWorkingSet();

        for (int i = 0; i < 50; i++)
        {
            using var doc = TestImageFactory.MakeDocument(600, 800);
            using var result = ImagePreprocessor.Process(doc, options);
            Assert.NotNull(result);
        }

        long after = ProcessWorkingSet();
        // Margem generosa: o GC pode não ter devolvido tudo, mas não pode crescer
        // dezenas de MB por página (indício de Mat vazado).
        Assert.True(after - before < 256L * 1024 * 1024,
            $"crescimento de memória = {(after - before) / (1024 * 1024)} MB");
    }

    // --- Preview antes/depois -------------------------------------------------

    [Fact]
    public void Preview_gera_antes_e_depois_diferentes()
    {
        using var doc = TestImageFactory.MakeDocument();
        var options = PreprocessOptions.FromProfile(PreprocessProfile.Scanner);

        var (before, after) = PreprocessPreview.Generate(doc, options);

        Assert.True(before.Length > 0);
        Assert.True(after.Length > 0);
        Assert.NotEqual(before.Length, after.Length);
    }

    // --- Helpers -------------------------------------------------------------

    private static bool SamePixels(Mat a, Mat b)
    {
        if (a.Size() != b.Size() || a.Type() != b.Type())
            return false;
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        Cv2.MinMaxLoc(diff, out _, out double maxVal);
        return maxVal == 0;
    }

    private static (double min, double max, long nonZero, long total) Stats(Mat m)
    {
        Cv2.MinMaxLoc(m, out double minVal, out double maxVal);
        long nonZero = Cv2.CountNonZero(m);
        return (minVal, maxVal, nonZero, (long)m.Width * m.Height);
    }

    private static long ProcessWorkingSet()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return Process.GetCurrentProcess().WorkingSet64;
    }
}
