using System.Globalization;
using OpenCvSharp;
using PDFStudio.DocumentModel;
using SkiaSharp;

namespace PDFStudio.ScannedEdit;

/// <summary>O que o desenho do texto novo decidiu e mediu (S20).</summary>
/// <param name="MeasuredWidthPx">Largura natural do texto no corpo estimado.</param>
/// <param name="TargetWidthPx">Largura que o texto tinha na imagem (aresta de cima da região).</param>
/// <param name="HorizontalScale">Escala horizontal aplicada (1,0 = sem compressão).</param>
/// <param name="BaselineOffsetPx">Distância da aresta de cima até a linha de base, no eixo do texto.</param>
/// <param name="AngleDegrees">Inclinação usada no desenho, em graus.</param>
/// <param name="Warning">O que pode não ficar perfeito, ou <c>null</c>.</param>
public sealed record ScannedRenderReport(
    double MeasuredWidthPx,
    double TargetWidthPx,
    double HorizontalScale,
    double BaselineOffsetPx,
    double AngleDegrees,
    string? Warning)
{
    internal OcrQuad? DrawnQuad { get; init; }
    internal double BaselineFraction { get; init; }
}

/// <summary>
/// Redesenha o texto novo sobre o fundo já reconstruído (S20).
/// </summary>
/// <remarks>
/// <para>
/// <b>A geometria sai do polígono, não de <c>OCRObject.Angle</c>.</b> O ângulo e a
/// largura usados aqui são os da <b>aresta de cima do polígono</b> — a mesma
/// geometria que a máscara usou para apagar o texto antigo. Pegar o ângulo do
/// campo <see cref="PDFStudio.DocumentModel.OCRObject.Angle"/> criaria uma
/// segunda verdade: o ângulo estimado e o eixo do polígono divergem em alguns
/// décimos de grau, e o texto novo sairia torto em relação ao buraco que a
/// máscara abriu — a 400% de zoom isso aparece como um degrau entre o texto e o
/// fundo. <see cref="ScannedTextStyle.SlantDegrees"/> continua existindo para o
/// relatório e para a interface, mas quem desenha é o polígono.
/// </para>
/// <para>
/// <b>Compressão horizontal em vez de estouro.</b> O texto novo raramente tem
/// exatamente a largura do antigo (<c>R$ 500,00</c> → <c>R$ 750,00</c> é mais
/// largo; <c>Relatório</c> → <c>Nota</c> é bem mais estreito). Duas alternativas
/// foram descartadas: deixar estourar invade o que está ao lado (numa nota fiscal,
/// o campo vizinho), e encolher o corpo mudaria a altura da letra — o texto
/// deixaria de bater com a linha de cima. A escala horizontal (<c>Tz</c> no PDF,
/// <c>Scale</c> no Skia) muda só a largura, que é a dimensão onde sobra ou falta
/// espaço. Os limites (60% a 140%) existem porque além deles a letra fica
/// visivelmente deformada e é mais honesto avisar do que entregar um borrão.
/// </para>
/// </remarks>
public static class ScannedTextRenderer
{
    /// <summary>
    /// Zoom do preview da região, em múltiplos de 1 (DoD: "zoom 400%").
    /// </summary>
    /// <remarks>
    /// 4× é o número que o DoD pede. É a ampliação em que o fantasma do texto
    /// antigo e o degrau do antialiasing ficam visíveis: a 100% um halo de 1 px
    /// desaparece, e o usuário só descobriria o defeito no PDF salvo.
    /// </remarks>
    public const double PreviewZoom = 4.0;

    /// <summary>Margem, em pixels, do recorte do preview ao redor da região.</summary>
    public const int PreviewMargin = 6;

    /// <summary>
    /// Desenha <paramref name="newText"/> sobre <paramref name="page"/>.
    /// </summary>
    /// <param name="page">Página <b>já com o fundo reconstruído</b>.</param>
    /// <param name="region">Região editada (polígono em pixels).</param>
    /// <param name="newText">Texto novo; vazio significa "só apagar".</param>
    /// <param name="style">Fonte, corpo, cor (já com os ajustes manuais).</param>
    /// <param name="options">Deslocamento e limites de escala.</param>
    /// <returns>O relatório do que foi desenhado.</returns>
    public static ScannedRenderReport Draw(
        SKBitmap page,
        ScannedEditRegion region,
        string newText,
        ScannedTextStyle style,
        ScannedEditOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(style);

        var opt = options ?? ScannedEditOptions.Default;
        var geometria = Geometry.Of(region);

        if (string.IsNullOrEmpty(newText))
        {
            // Apagar sem redesenhar é um pedido legítimo (tirar um carimbo, uma
            // assinatura). Nada é desenhado, e o relatório diz isso com escala 0
            // em vez de fingir que escreveu alguma coisa.
            return new ScannedRenderReport(0, geometria.Width, 0, geometria.BaselineOffset, geometria.Angle, null);
        }

        using var typeface = ResolveTypeface(style);
        using var font = new SKFont(typeface, (float)style.FontSizePx) { Subpixel = true };
        using var paint = new SKPaint
        {
            Color = new SKColor(style.Color.R, style.Color.G, style.Color.B),
            IsAntialias = true,
        };

        var medido = font.MeasureText(newText, out var ink, paint);
        var (escala, aviso) = Fit(medido, geometria.Width, opt);

        using var canvas = new SKCanvas(page);
        canvas.Save();
        canvas.Translate(
            (float)(geometria.Origin.X + opt.OffsetX),
            (float)(geometria.Origin.Y + opt.OffsetY));
        canvas.RotateDegrees((float)geometria.Angle);
        canvas.Scale((float)escala, 1f);
        canvas.DrawText(newText, 0f, (float)geometria.BaselineOffset, SKTextAlign.Left, font, paint);
        canvas.Restore();

        double angle = geometria.Angle * Math.PI / 180, c = Math.Cos(angle), s = Math.Sin(angle);
        OcrPoint PointAt(double x, double y) => new(geometria.Origin.X + opt.OffsetX + x * c - y * s,
            geometria.Origin.Y + opt.OffsetY + x * s + y * c);
        double ascent = Math.Max(1, -ink.Top), descent = Math.Max(1, ink.Bottom);
        double top = geometria.BaselineOffset - ascent, bottom = geometria.BaselineOffset + descent;
        double width = medido * escala;
        return new ScannedRenderReport(medido, geometria.Width, escala, geometria.BaselineOffset, geometria.Angle, aviso)
        {
            DrawnQuad = new(PointAt(0, top), PointAt(width, top), PointAt(width, bottom), PointAt(0, bottom)),
            BaselineFraction = ascent / (ascent + descent),
        };
    }

    /// <summary>
    /// Recorte ampliado da região, para o preview antes/depois (DoD: zoom 400%).
    /// </summary>
    /// <remarks>
    /// <b>Vizinho mais próximo, não interpolação.</b> Um preview suavizado
    /// esconderia exatamente o que ele existe para mostrar: o fantasma cinza de
    /// 1 px em volta da letra antiga. Ampliando por vizinho mais próximo, o que
    /// aparece na tela são os pixels que vão para o arquivo.
    /// </remarks>
    public static SKBitmap CropZoom(SKBitmap page, Rect region, double zoom = PreviewZoom)
    {
        ArgumentNullException.ThrowIfNull(page);
        var area = ZoomRect(page, region);
        var destino = new SKBitmap(
            Math.Max(1, (int)Math.Round(area.Width * zoom)),
            Math.Max(1, (int)Math.Round(area.Height * zoom)),
            SKColorType.Bgra8888,
            SKAlphaType.Opaque);

        using (var canvas = new SKCanvas(destino))
        {
            canvas.Clear(SKColors.White);
            var fonte = new SKRect(area.Left, area.Top, area.Right, area.Bottom);
            var alvo = new SKRect(0, 0, destino.Width, destino.Height);
            using var imagem = SKImage.FromBitmap(page);
            canvas.DrawImage(
                imagem,
                fonte,
                alvo,
                new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
        }

        return destino;
    }

    /// <summary>
    /// Recorte ampliado <b>antes</b> e <b>depois</b> lado a lado, com uma faixa
    /// branca no meio.
    /// </summary>
    /// <remarks>
    /// A comparação lado a lado, e não duas imagens soltas, porque a pergunta do
    /// DoD ("sem fantasma do texto antigo") só tem resposta na comparação: o
    /// fantasma é a <i>diferença</i> entre as duas.
    /// </remarks>
    public static SKBitmap CompareZoom(
        SKBitmap before,
        SKBitmap after,
        Rect region,
        double zoom = PreviewZoom)
    {
        using var esquerda = CropZoom(before, region, zoom);
        using var direita = CropZoom(after, region, zoom);
        return CompareCrops(esquerda, direita);
    }

    internal static SKBitmap CompareCrops(SKBitmap esquerda, SKBitmap direita)
    {
        const int divisor = 4;
        var juntos = new SKBitmap(
            esquerda.Width + direita.Width + divisor,
            Math.Max(esquerda.Height, direita.Height),
            SKColorType.Bgra8888,
            SKAlphaType.Opaque);

        using (var canvas = new SKCanvas(juntos))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(esquerda, 0, 0, SKSamplingOptions.Default);
            canvas.DrawBitmap(direita, esquerda.Width + divisor, 0, SKSamplingOptions.Default);
        }

        return juntos;
    }

    /// <summary>Retângulo do recorte, crescido pela margem e preso à imagem.</summary>
    private static Rect ZoomRect(SKBitmap page, Rect region)
    {
        var x = Math.Max(0, region.Left - PreviewMargin);
        var y = Math.Max(0, region.Top - PreviewMargin);
        var direita = Math.Min(page.Width, region.Right + PreviewMargin);
        var baixo = Math.Min(page.Height, region.Bottom + PreviewMargin);

        // Região degenerada (largura ou altura zero): devolve 1 px em vez de
        // estourar. O preview é o último lugar onde faz sentido lançar exceção —
        // quem chegou aqui já tem uma região vinda do OCR.
        return new Rect(x, y, Math.Max(1, direita - x), Math.Max(1, baixo - y));
    }

    /// <summary>
    /// Escolhe a escala horizontal que faz o texto caber no espaço do antigo.
    /// </summary>
    private static (double Scale, string? Warning) Fit(
        double measured, double target, ScannedEditOptions opt)
    {
        if (measured <= 0 || target <= 0)
        {
            return (1.0, null);
        }

        var bruta = target / measured;
        var escala = Math.Clamp(bruta, opt.MinHorizontalScale, opt.MaxHorizontalScale);

        if (Math.Abs(escala - bruta) < 0.005)
        {
            return (escala, null);
        }

        var larguraAntiga = Num(target);
        var larguraNova = Num(measured * escala);
        var limite = Num(escala * 100);

        return (escala, bruta > escala
            ? $"o texto novo nao cabe no espaco do antigo: comprimido em {limite}% " +
              $"({larguraNova} px contra {larguraAntiga} px). Encurte o texto ou ajuste o corpo."
            : $"o texto novo e bem mais estreito que o antigo: esticado em {limite}% " +
              $"({larguraNova} px contra {larguraAntiga} px). Confira se o espaco ficou parecido.");
    }

    /// <summary>
    /// Tipo gráfico do grupo estimado, com o peso pedido.
    /// </summary>
    /// <remarks>
    /// <b>Grupo, não nome de fonte.</b> A S19 estima <c>serif</c>/<c>sans-serif</c>/
    /// <c>monospace</c> — dizer "Arial" seria chute. Cada grupo tem duas
    /// candidatas, porque o nome varia por máquina: pedir só "serif" no Windows
    /// costuma cair na Times New Roman, e pedir só "Segoe UI" falha em máquina
    /// sem ela. A segunda tentativa existe para não ficar sem nenhuma fonte.
    /// </remarks>
    private static SKTypeface ResolveTypeface(ScannedTextStyle style)
    {
        var peso = style.Bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;
        var candidatas = style.Family switch
        {
            "serif" => new[] { "Times New Roman", "Georgia" },
            "monospace" => new[] { "Consolas", "Courier New" },
            "sans-serif" => ["Segoe UI", "Arial"],
            _ => [style.Family, "Segoe UI", "Arial"],
        };

        foreach (var familia in candidatas)
        {
            var tipo = SKTypeface.FromFamilyName(familia, peso, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
            if (tipo is not null)
            {
                return tipo;
            }
        }

        // Ultimo recurso: a fonte padrao do sistema. Nunca devolve nulo, entao o
        // desenho sempre acontece — um texto com a fonte errada e melhor que uma
        // regiao apagada e vazia.
        return SKTypeface.Default;
    }

    private static string Num(double valor) =>
        valor.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>
    /// Eixos e linha de base da região, derivados do polígono.
    /// </summary>
    /// <param name="Origin">Canto superior-esquerdo do polígono.</param>
    /// <param name="Width">Comprimento da aresta de cima (a largura do texto antigo).</param>
    /// <param name="Angle">Inclinação da aresta de cima, em graus (positivo = desce para a direita).</param>
    /// <param name="BaselineOffset">Distância, no eixo do texto, da aresta de cima até a linha de base.</param>
    private readonly record struct Geometry(
        (double X, double Y) Origin,
        double Width,
        double Angle,
        double BaselineOffset)
    {
        /// <summary>Deriva a geometria do polígono e da linha de base do OCR.</summary>
        /// <remarks>
        /// <b>A projeção na normal, e não a diferença de Y.</b> Numa linha
        /// inclinada, a distância vertical entre a aresta de cima e a linha de
        /// base <i>não</i> é a altura da letra: ela cresce com o ângulo (a
        /// hipotenusa é maior que o cateto). Projetar o ponto da linha de base na
        /// normal do texto devolve a distância perpendicular, que é a que o
        /// desenho usa — e é o que mantém a letra assentada na mesma linha do
        /// texto antigo.
        /// </remarks>
        public static Geometry Of(ScannedEditRegion region)
        {
            var pontos = region.Polygon;
            var p0 = pontos[0];
            var p1 = pontos.Length > 1 ? pontos[1] : pontos[0];

            var dx = p1.X - p0.X;
            var dy = p1.Y - p0.Y;
            var comprimento = Math.Sqrt((dx * dx) + (dy * dy));

            if (comprimento <= 0)
            {
                // Aresta degenerada (polígono vindo de outra fonte que só
                // preencheu a caixa): cai para a caixa envolvente, que é a mesma
                // decisão que o planejador tomou para montar o polígono.
                return new Geometry(
                    (region.Bounds.Left, region.Bounds.Top),
                    Math.Max(1, region.Bounds.Width),
                    0,
                    Math.Max(0, region.Text.Baseline - region.Bounds.Top));
            }

            var ux = dx / comprimento;
            var uy = dy / comprimento;
            var angulo = Math.Atan2(dy, dx) * 180.0 / Math.PI;

            // Normal apontando para baixo da tela (mesmo lado dos cantos
            // inferiores), para a linha de base ficar positiva.
            var nx = -uy;
            var ny = ux;

            var baseX = region.Text.X + (region.Text.Width / 2.0);
            var offset = ((baseX - p0.X) * nx) + ((region.Text.Baseline - p0.Y) * ny);
            if (region.Text.Quad.LineHeight > 0 && region.Text.Height > 0)
            {
                var fraction = Math.Clamp((region.Text.Baseline - region.Text.Y) / region.Text.Height, 0, 1);
                offset = region.Text.Quad.LineHeight * fraction;
            }

            return new Geometry((p0.X, p0.Y), comprimento, angulo, Math.Max(0, offset));
        }
    }
}
