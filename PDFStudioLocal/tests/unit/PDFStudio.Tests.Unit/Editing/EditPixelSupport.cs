using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using SkiaSharp;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// Render e comparacao por pixel compartilhados pelos testes de edicao.
/// </summary>
/// <remarks>
/// <para>
/// <b>Extraido da S13 para a S11b.</b> A S13 provou que "nao quebrar nada" so se
/// demonstra comparando pixels do mesmo PDF antes e depois, com DPI e origem
/// fixos. A S11b tem a mesma promessa (DoD: "regioes nao tocadas continuam
/// identicas"), e reescrever a mesma conta em cada teste novo seria a forma mais
/// rapida de as duas versoes divergirem — a tolerancia de um teste passaria a
/// valer mais que a do outro sem ninguem notar.
/// </para>
/// <para>
/// <b>Nao substitui <c>ReflowPixelDiffTests</c>.</b> Aquele teste continua sendo
/// o da S13, com o proprio limiar e as proprias assercoes; este arquivo so
/// oferece as ferramentas.
/// </para>
/// </remarks>
internal static class EditPixelSupport
{
    /// <summary>144 DPI (72 x 2). O diff so faz sentido com DPI e origem iguais.</summary>
    public const double Scale = 2.0;

    /// <summary>Diferenca minima por canal para contar o pixel como mudado.</summary>
    public const int ChannelThreshold = 8;

    public static SKBitmap Render(string path, int pageIndex = 0)
    {
        using var document = new PdfiumDocumentService().Open(path);
        return document.RenderPage(pageIndex, Scale);
    }

    /// <summary>Retangulo de pixels, com Y para baixo.</summary>
    public readonly record struct PixelRect(int X0, int Y0, int X1, int Y1)
    {
        public bool Contains(int x, int y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;
    }

    /// <summary>Converte uma caixa em pontos PDF (Y para cima) para pixels (Y para baixo).</summary>
    public static PixelRect ToPixels(ModelBounds box, int bitmapHeight) =>
        ToPixels(box, bitmapHeight, Scale);

    public static PixelRect ToPixels(ModelBounds box, int bitmapHeight, double scale)
    {
        var x0 = (int)Math.Floor(box.Left * scale);
        var x1 = (int)Math.Ceiling(box.Right * scale);
        var yTop = (int)Math.Floor(bitmapHeight - (box.Top * scale));
        var yBottom = (int)Math.Ceiling(bitmapHeight - (box.Bottom * scale));

        return new PixelRect(Math.Max(0, x0), Math.Max(0, yTop), x1, Math.Max(0, yBottom));
    }

    /// <summary>Fracao de pixels diferentes em toda a imagem, opcionalmente fora de uma regiao.</summary>
    public static double DiffRatio(SKBitmap a, SKBitmap b, PixelRect? exclude)
    {
        var width = Math.Min(a.Width, b.Width);
        var height = Math.Min(a.Height, b.Height);

        var bytesA = CopyPixels(a);
        var bytesB = CopyPixels(b);

        long diff = 0;
        long total = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (exclude.HasValue && exclude.Value.Contains(x, y))
                {
                    continue;
                }

                total++;
                if (Differs(bytesA, bytesB, a.RowBytes, b.RowBytes, x, y))
                {
                    diff++;
                }
            }
        }

        return total == 0 ? 0 : (double)diff / total;
    }

    /// <summary>Fracao de pixels diferentes <b>dentro</b> da regiao.</summary>
    public static double DiffRatioInside(SKBitmap a, SKBitmap b, PixelRect region)
    {
        var bytesA = CopyPixels(a);
        var bytesB = CopyPixels(b);

        var x1 = Math.Min(region.X1, Math.Min(a.Width, b.Width));
        var y1 = Math.Min(region.Y1, Math.Min(a.Height, b.Height));

        long diff = 0;
        long total = 0;

        for (var y = Math.Max(0, region.Y0); y < y1; y++)
        {
            for (var x = Math.Max(0, region.X0); x < x1; x++)
            {
                total++;
                if (Differs(bytesA, bytesB, a.RowBytes, b.RowBytes, x, y))
                {
                    diff++;
                }
            }
        }

        return total == 0 ? 0 : (double)diff / total;
    }

    /// <summary>
    /// Cor media dos pixels de tinta (nao-brancos) dentro de uma caixa.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Media so da tinta, nao da caixa.</b> A caixa inclui fundo; a media de
    /// tudo daria um tom lavado que muda pouco entre preto e azul. Filtrar o que
    /// e claramente fundo e o que faz a diferenca entre "a cor mudou" e "quase
    /// mudou".
    /// </para>
    /// <para>
    /// <b>A ordem dos canais e B, G, R — nao R, G, B.</b> O render usa
    /// <c>SKColorType.Bgra8888</c> (<c>PdfiumDocument.RenderPage</c>), e o buffer
    /// cru do Skia segue a ordem do tipo. Ler o byte 0 como vermelho troca
    /// vermelho e azul <b>em silencio</b>: um texto vermelho mediria azul e a
    /// prova "a cor mudou" passaria (ou falharia) pelo motivo errado. O
    /// <c>Differs</c> deste mesmo arquivo nao sofre disso porque compara os tres
    /// canais entre si.
    /// </para>
    /// </remarks>
    public static (double R, double G, double B, int Count) InkColor(SKBitmap bitmap, ModelBounds box)
    {
        var rect = ToPixels(box, bitmap.Height);
        var bytes = CopyPixels(bitmap);

        double r = 0, g = 0, b = 0;
        var count = 0;

        for (var y = Math.Max(0, rect.Y0); y < Math.Min(rect.Y1, bitmap.Height); y++)
        {
            for (var x = Math.Max(0, rect.X0); x < Math.Min(rect.X1, bitmap.Width); x++)
            {
                var i = (y * bitmap.RowBytes) + (x * 4);
                var (pr, pg, pb) = (bytes[i + 2], bytes[i + 1], bytes[i]);

                if (pr > 240 && pg > 240 && pb > 240)
                {
                    continue;
                }

                r += pr;
                g += pg;
                b += pb;
                count++;
            }
        }

        return count == 0 ? (0, 0, 0, 0) : (r / count, g / count, b / count, count);
    }

    /// <summary>Quantos pixels da caixa satisfazem o predicado (na ordem R, G, B).</summary>
    /// <remarks>
    /// <b>Contar, nao tirar media.</b> Quando o fundo da pagina tem cor (as
    /// amostras do corpus tem fundo azul claro), a media da caixa e dominada
    /// pelo fundo: 15% de tinta vermelha sobre azul claro da um tom que ainda
    /// parece azul. Contar os pixels que sao inequivocamente da cor pedida mede
    /// o que interessa e nao depende de quanto fundo caiu dentro da sonda.
    /// </remarks>
    public static int CountWhere(
        SKBitmap bitmap, ModelBounds box, Func<int, int, int, bool> predicate)
    {
        var rect = ToPixels(box, bitmap.Height);
        var bytes = CopyPixels(bitmap);
        var count = 0;

        for (var y = Math.Max(0, rect.Y0); y < Math.Min(rect.Y1, bitmap.Height); y++)
        {
            for (var x = Math.Max(0, rect.X0); x < Math.Min(rect.X1, bitmap.Width); x++)
            {
                var i = (y * bitmap.RowBytes) + (x * 4);
                if (predicate(bytes[i + 2], bytes[i + 1], bytes[i]))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>Pixels claramente vermelhos: R domina G e B por <paramref name="minDelta"/>.</summary>
    public static int RedDominantCount(SKBitmap bitmap, ModelBounds box, int minDelta = 50) =>
        CountWhere(bitmap, box, (r, g, b) => r >= 100 && r - Math.Max(g, b) >= minDelta);

    /// <summary>Pixels claramente azuis: B domina R e G por <paramref name="minDelta"/>.</summary>
    /// <remarks>
    /// <b>Existe porque a S14b precisa de uma cor que o editor nao produz.</b> Os
    /// testes de transformacao montam uma imagem <i>azul</i> e editam ate ela
    /// ficar <i>vermelha</i>: se as duas fossem da mesma cor, "sumiu o azul,
    /// apareceu o vermelho" passaria sem a edicao ter acontecido. E ler o canal
    /// certo importa — o buffer do Skia e B,G,R,A, entao o azul e o <b>byte 0</b>
    /// e o vermelho o <b>byte 2</b>.
    /// </remarks>
    public static int BlueDominantCount(SKBitmap bitmap, ModelBounds box, int minDelta = 50) =>
        CountWhere(bitmap, box, (r, g, b) => b >= 100 && b - Math.Max(r, g) >= minDelta);

    /// <summary>Pixels escuros (os tres canais abaixo de <paramref name="threshold"/>).</summary>
    public static int DarkCount(SKBitmap bitmap, ModelBounds box, int threshold = 150) =>
        CountWhere(bitmap, box, (r, g, b) => r < threshold && g < threshold && b < threshold);

    private static bool Differs(byte[] a, byte[] b, int strideA, int strideB, int x, int y)
    {
        var ia = (y * strideA) + (x * 4);
        var ib = (y * strideB) + (x * 4);

        for (var k = 0; k < 3; k++)
        {
            if (Math.Abs(a[ia + k] - b[ib + k]) > ChannelThreshold)
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] CopyPixels(SKBitmap bitmap)
    {
        var bytes = new byte[bitmap.RowBytes * bitmap.Height];
        System.Runtime.InteropServices.Marshal.Copy(
            bitmap.GetPixels(), bytes, 0, bytes.Length);
        return bytes;
    }
}
