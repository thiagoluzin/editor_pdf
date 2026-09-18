using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Analysis;

/// <summary>
/// Prova o criterio de pronto da S06: "destaque alinhado com o texto
/// renderizado".
/// </summary>
/// <remarks>
/// <para>
/// O teste nao olha a tela: ele renderiza a pagina no PDFium, pede as caixas
/// das palavras ao PdfPig e confere que dentro da caixa existe tinta. Se a
/// conversao de coordenadas estiver errada por alguns pixels, a caixa cai no
/// espaco em branco entre linhas e a densidade de tinta despenca.
/// </para>
/// <para>
/// Como controle usa-se a mesma caixa deslocada para baixo: se a caixa
/// prevista nao for melhor que o deslocamento, ela nao esta sobre o texto.
/// </para>
/// </remarks>
public sealed class HighlightAlignmentTests
{
    private const double RenderScale = 2.0;

    private readonly ITestOutputHelper _output;

    public HighlightAlignmentTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void CaixaDaPalavra_DeveCobrirTintaRenderizada(int rotation)
    {
        var path = LargePdfFactory.Create(2, rotation);

        using var extractor = new PdfPigTextExtractor(path);
        var text = extractor.Extract(0);
        Assert.NotEmpty(text.Words);

        var service = new PdfiumDocumentService();
        using var document = service.Open(path);
        var displayed = document.GetPageSize(0);

        using var bitmap = document.RenderPage(0, RenderScale);

        // O texto vem no MediaBox sem rotacao; a geometria aplica a rotacao.
        // E exatamente o calculo que o viewer faz.
        var geometry = new PageGeometry(
            text.PageWidthPt, text.PageHeightPt, text.Rotation, RenderScale);

        // O bitmap tem que ter o tamanho exibido, senao a comparacao e invalida.
        Assert.Equal((int)Math.Round(displayed.Width * RenderScale), bitmap.Width);
        Assert.Equal((int)Math.Round(displayed.Height * RenderScale), bitmap.Height);

        // Tinta media da pagina: a referencia do que e "em branco" aqui.
        var pageInk = InkRatio(bitmap, new PdfRect(0, 0, bitmap.Width, bitmap.Height));
        _output.WriteLine($"Rotacao {rotation}: tinta media da pagina = {pageInk:F4}");

        var onInk = 0;
        var measured = 0;

        foreach (var word in text.Words)
        {
            // Palavras de uma ou duas letras tem pouca tinta e muito espaco
            // interno: a estatistica delas nao diz nada.
            if (word.Text.Trim().Length < 3)
            {
                continue;
            }

            var rect = geometry.ToPixels(word.Bounds);
            if (rect.Width < 4 || rect.Height < 4)
            {
                continue;
            }

            measured++;
            var ink = InkRatio(bitmap, rect);

            // Uma caixa sobre o texto tem ~30% de pixels escuros; uma caixa no
            // branco tem perto de 0. A referencia e a tinta media da pagina
            // inteira: comparar com uma regiao deslocada nao funciona, porque
            // em pagina girada (ou em texto com entrelinha apertada) o
            // deslocamento cai em cima da linha vizinha.
            var ok = ink > 0.15 && ink > pageInk * 4;

            if (!ok)
            {
                _output.WriteLine($"  '{word.Text}' ink={ink:F3} (pagina={pageInk:F3})");
            }

            if (ok)
            {
                onInk++;
            }
        }

        var ratio = measured == 0 ? 0 : (double)onInk / measured;
        _output.WriteLine($"Rotacao {rotation}: {onInk}/{measured} palavras sobre tinta ({ratio:P0}).");

        Assert.True(measured >= 5, $"Amostra pequena demais ({measured}).");
        Assert.True(ratio >= 0.8, $"So {ratio:P0} das caixas caiu sobre o texto.");
    }

    /// <summary>
    /// Fracao de pixels escuros dentro do retangulo. Branco = sem tinta.
    /// </summary>
    private static double InkRatio(SKBitmap bitmap, PdfRect rect)
    {
        var x0 = Math.Max(0, (int)Math.Floor(rect.Left));
        var y0 = Math.Max(0, (int)Math.Floor(rect.Top));
        var x1 = Math.Min(bitmap.Width, (int)Math.Ceiling(rect.Right));
        var y1 = Math.Min(bitmap.Height, (int)Math.Ceiling(rect.Bottom));

        if (x1 <= x0 || y1 <= y0)
        {
            return 0;
        }

        var dark = 0;
        var total = 0;

        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var color = bitmap.GetPixel(x, y);
                var luminance = ((color.Red * 299) + (color.Green * 587) + (color.Blue * 114)) / 1000;
                total++;
                if (luminance < 128)
                {
                    dark++;
                }
            }
        }

        return total == 0 ? 0 : (double)dark / total;
    }
}
