using PDFStudio.Core.Pdf;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Core;

/// <summary>Testes do PageGeometry — a unica camada de coordenadas do codigo.</summary>
public sealed class PageGeometryTests
{
    private readonly ITestOutputHelper _output;

    public PageGeometryTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Rotacao_Normalizada(int rotation)
    {
        var g = new PageGeometry(595.276, 841.89, rotation, 1.0);
        Assert.Equal(rotation, g.Rotation);
    }

    [Theory]
    [InlineData(45, 91)]
    [InlineData(-1, 359)]
    [InlineData(360, 0)]
    public void Rotacao_ForaDoConjunto_DeveLancar(int inputRotation, int expected)
    {
        // 90 / 180 / 270 sao aceitos; 0 e 360 sao equivalentes.
        if (expected is 0)
        {
            var g = new PageGeometry(100, 200, inputRotation, 1.0);
            Assert.Equal(expected, g.Rotation);
            return;
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new PageGeometry(100, 200, inputRotation, 1.0));
    }

    [Theory]
    [InlineData(595.276, 841.89, 0, 1.0)]
    [InlineData(595.276, 841.89, 90, 1.0)]
    [InlineData(595.276, 841.89, 180, 1.0)]
    [InlineData(595.276, 841.89, 270, 1.0)]
    [InlineData(595.276, 841.89, 0, 1.5)]
    [InlineData(595.276, 841.89, 90, 0.5)]
    public void Idempotencia_Forward_Then_Inverse(double w, double h, int rotation, double scale)
    {
        var g = new PageGeometry(w, h, rotation, scale);

        // Alguns pontos representativos em pontos PDF (origem inferior-esquerdo).
        var samples = new[]
        {
            new PdfPoint(0, 0),
            new PdfPoint(w, h),
            new PdfPoint(0, h),
            new PdfPoint(w, 0),
            new PdfPoint(w / 3, h * 0.75),
        };

        foreach (var sample in samples)
        {
            var pixels = g.ToPixels(sample.X, sample.Y);
            var back = g.ToPoints(pixels.X, pixels.Y);

            Assert.InRange(back.X, sample.X - 1e-6, sample.X + 1e-6);
            Assert.InRange(back.Y, sample.Y - 1e-6, sample.Y + 1e-6);
        }
    }

    [Theory]
    [InlineData(595.276, 841.89, 0)]
    [InlineData(595.276, 841.89, 90)]
    [InlineData(595.276, 841.89, 180)]
    [InlineData(595.276, 841.89, 270)]
    public void PixelWidthHeight_DevemConferirComORender(double w, double h, int rotation)
    {
        // O que o PageGeometry promete vs o que o PDFium produz em escala 1.
        // Para a A4 retrato: 595x842 sem rotacao, 842x595 rotacionada 90/270.
        var g = new PageGeometry(w, h, rotation, 1.0);

        if (rotation is 90 or 270)
        {
            Assert.Equal((int)Math.Round(h), (int)Math.Round(g.PixelWidth));
            Assert.Equal((int)Math.Round(w), (int)Math.Round(g.PixelHeight));
        }
        else
        {
            Assert.Equal((int)Math.Round(w), (int)Math.Round(g.PixelWidth));
            Assert.Equal((int)Math.Round(h), (int)Math.Round(g.PixelHeight));
        }
    }

    /// <summary>
    /// Canto inferior-esquerdo da pagina (x=0, y=0) tem que cair na quina
    /// correta do bitmap sob cada rotacao. PDFium (e Skia) renderizam a
    /// pagina rotacionada, e o destaque tem que casar.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 0, 90)]
    [InlineData(0, 0, 180)]
    [InlineData(0, 0, 270)]
    public void CantoInferiorEsquerdo_DeveMapearComoEsperado(double xPt, double yPt, int rotation)
    {
        var g = new PageGeometry(595.276, 841.89, rotation, 1.0);
        var pixel = g.ToPixels(xPt, yPt);

        // PDFium (cw rotation): canto inferior-esquerdo (PDF) e onde o conteudo
        // comeca. Sob r=0 vai para o canto inferior-esquerdo do bitmap.
        // Sob r=90cw vai para o canto superior-esquerdo.
        // Sob r=180 vai para o canto superior-direito.
        // Sob r=270 vai para o canto inferior-direito.
        var w = g.PixelWidth;
        var h = g.PixelHeight;

        switch (rotation)
        {
            case 0:
                Assert.Equal(0, pixel.X, 3);
                Assert.Equal(h, pixel.Y, 3);
                break;
            case 90:
                Assert.Equal(0, pixel.X, 3);
                Assert.Equal(0, pixel.Y, 3);
                break;
            case 180:
                Assert.Equal(w, pixel.X, 3);
                Assert.Equal(0, pixel.Y, 3);
                break;
            case 270:
                Assert.Equal(w, pixel.X, 3);
                Assert.Equal(h, pixel.Y, 3);
                break;
        }
    }
}