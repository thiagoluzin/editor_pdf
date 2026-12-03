using SkiaSharp;

namespace PDFStudio.Tests.Unit.OCR;

/// <summary>
/// Paginas sinteticas com <b>verdade conhecida</b> para o OCR.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que desenhar e nao usar um scan real.</b> Um scan tem a verdade
/// conhecida so de olho; aqui a posicao de cada linha e o texto sao os que a
/// gente escreveu, entao o teste pode exigir <b>confianca minima</b> e
/// <b>erro de caixa em pixels</b> em vez de "parece razoavel". E a mesma
/// disciplina do <c>TestImageFactory</c> da S18.
/// </para>
/// <para>
/// <b>Por que as linhas ficam em Y conhecido.</b> O DoD "caixas alinhadas com
/// erro &lt; 3 px" so e verificavel se o teste sabe onde a linha deveria estar.
/// </para>
/// </remarks>
public static class TestPageFactory
{
    /// <summary>Uma linha a desenhar: texto, posicao da linha de base e corpo em pixels.</summary>
    public sealed record Linha(string Texto, float X, float BaselineY, float Corpo);

    public static SKBitmap Renderizar(int largura, int altura, IReadOnlyList<Linha> linhas, string? familia = null,
        SKColor? tinta = null)
    {
        var bitmap = new SKBitmap(largura, altura, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        using var tipo = string.IsNullOrWhiteSpace(familia)
            ? SKTypeface.Default
            : SKTypeface.FromFamilyName(familia) ?? SKTypeface.Default;

        // SkiaSharp 4: tamanho e tipografia moram no SKFont, nao no SKPaint.
        using var paint = new SKPaint
        {
            Color = tinta ?? SKColors.Black,
            IsAntialias = true,
        };

        foreach (var linha in linhas)
        {
            using var fonte = new SKFont(tipo, linha.Corpo) { Subpixel = true };
            canvas.DrawText(linha.Texto, linha.X, linha.BaselineY, SKTextAlign.Left, fonte, paint);
        }

        canvas.Flush();
        return bitmap;
    }

    /// <summary>
    /// Menor retangulo que contem <b>toda a tinta</b> (pixels nao brancos).
    /// </summary>
    /// <remarks>
    /// <b>Isto e a verdade de referencia para a geometria.</b> O teste nao pode
    /// comparar a caixa detectada com a posicao em que mandamos desenhar: o
    /// texto tem ascendente, descendente e antialiasing, e a "posicao do texto"
    /// de fato e a tinta. Medir a caixa contra a tinta e o que o DoD quer dizer
    /// com "alinhada com o texto na imagem".
    /// </remarks>
    public static (double X, double Y, double Width, double Height) CaixaDaTinta(SKBitmap bitmap)
    {
        var esquerda = int.MaxValue;
        var topo = int.MaxValue;
        var direita = -1;
        var base_ = -1;

        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var cor = bitmap.GetPixel(x, y);
                // Limiar frouxo: alcança o antialiasing, nao so o miolo do traco.
                if (cor.Red > 235 && cor.Green > 235 && cor.Blue > 235)
                {
                    continue;
                }

                if (x < esquerda)
                {
                    esquerda = x;
                }

                if (x > direita)
                {
                    direita = x;
                }

                if (y < topo)
                {
                    topo = y;
                }

                if (y > base_)
                {
                    base_ = y;
                }
            }
        }

        return direita < 0
            ? (0, 0, 0, 0)
            : (esquerda, topo, direita - esquerda + 1, base_ - topo + 1);
    }

    /// <summary>
    /// Uma pagina A4 proporcional com texto corrido em portugues.
    /// </summary>
    /// <param name="escala">1 = 595x842 (72 dpi); 3 ~ 216 dpi.</param>
    public static SKBitmap PaginaPortugues(int escala = 3)
    {
        var largura = 595 * escala;
        var altura = 842 * escala;
        var corpo = 11f * escala;
        var margem = 56f * escala;
        var entrelinha = corpo * 1.6f;

        var linhas = new List<Linha>();
        var y = margem + (int)corpo;
        var textos = new[]
        {
            "RELATORIO DE AUDITORIA INTERNA",
            "",
            "O presente documento descreve os procedimentos",
            "adotados na verificacao das demonstracoes",
            "financeiras do exercicio encerrado em 2025.",
            "",
            "Foram analisados contratos, notas fiscais e",
            "relatorios de conformidade emitidos pelas areas",
            "de controladoria e de gestao de riscos.",
            "",
            "Conclusao: os controles avaliados sao",
            "satisfatorios e estao documentados.",
        };

        foreach (var texto in textos)
        {
            if (texto.Length == 0)
            {
                y += entrelinha * 0.5f;
                continue;
            }

            linhas.Add(new Linha(texto, margem, y, corpo));
            y += entrelinha;
        }

        return Renderizar(largura, altura, linhas);
    }
}
