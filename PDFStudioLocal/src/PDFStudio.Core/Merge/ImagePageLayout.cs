using System.Globalization;

namespace PDFStudio.Core.Merge;

/// <summary>Onde a imagem cai na página, e com qual DPI.</summary>
/// <param name="X">Canto esquerdo, em pontos.</param>
/// <param name="Y">Canto inferior na escrita, mas o Skia desenha de cima: já vem pronto.</param>
/// <param name="Width">Largura desenhada, em pontos.</param>
/// <param name="Height">Altura desenhada, em pontos.</param>
/// <param name="EffectiveDpi">Pixels de largura por polegada, no tamanho desenhado.</param>
/// <param name="BelowMinimum"><c>true</c> quando o DPI caiu abaixo do mínimo aceitável.</param>
/// <param name="ScaledWidth">Largura em pixels depois do downscale (nunca amplia).</param>
/// <param name="ScaledHeight">Altura em pixels depois do downscale.</param>
public sealed record ImagePlacement(
    double X,
    double Y,
    double Width,
    double Height,
    double EffectiveDpi,
    bool BelowMinimum,
    int ScaledWidth,
    int ScaledHeight);

/// <summary>
/// Conta de dimensão da imagem na página.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 10 da S16.</b> "Caber em A4" <b>não</b> é critério de
/// qualidade — DPI é. Uma foto de 12 MP cabe em A4 com folga e uma de
/// 400 px também; a diferença é que uma sai com 597 DPI e a outra com 60,
/// ilegível se for documento. Esta classe calcula as duas coisas e devolve o
/// DPI para o chamador decidir.
/// </para>
/// <para>
/// Função <b>pura</b>: não toca em arquivo nem em Skia. E o que permite
/// testar "imagem pequena demais" e "imagem gigante" sem gerar bitmap.
/// </para>
/// </remarks>
public static class ImagePageLayout
{
    /// <summary>DPI alvo. Acima dele a imagem só gastaria bytes (armadilha 15).</summary>
    public const double TargetDpi = 200.0;

    /// <summary>Abaixo disto o texto de um documento escaneado fica ilegível.</summary>
    public const double MinimumDpi = 150.0;

    /// <summary>Margem padrão da página, em pontos (~2 cm).</summary>
    public const double DefaultMarginPt = 56.0;

    /// <summary>Largura A4 em pontos (210 mm).</summary>
    public const double A4WidthPt = 595.276;

    /// <summary>Altura A4 em pontos (297 mm).</summary>
    public const double A4HeightPt = 841.89;

    /// <summary>
    /// Dimensiona a imagem para caber na página preservando a proporção e
    /// calcula o DPI resultante.
    /// </summary>
    public static ImagePlacement Compute(
        int pixelWidth,
        int pixelHeight,
        double pageWidthPt,
        double pageHeightPt,
        double marginPt = DefaultMarginPt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);

        var availableWidth = Math.Max(1.0, pageWidthPt - (2 * marginPt));
        var availableHeight = Math.Max(1.0, pageHeightPt - (2 * marginPt));

        // Escala para caber: o lado que sobra primeiro decide. SEM ampliar alem
        // da pagina — ampliar nao acrescenta informacao e ainda derruba o DPI.
        var aspect = pixelWidth / (double)pixelHeight;
        var width = availableWidth;
        var height = width / aspect;
        if (height > availableHeight)
        {
            height = availableHeight;
            width = height * aspect;
        }

        // Centraliza na area util.
        var x = marginPt + ((availableWidth - width) / 2.0);
        var y = marginPt + ((availableHeight - height) / 2.0);

        // DPI efetivo: quantos pixels de largura cabem numa polegada desenhada.
        var effectiveDpi = (pixelWidth * 72.0) / width;

        // Downscale: nao faz sentido mandar 4000 px para uma pagina que so
        // precisa de 1341 para chegar a 200 DPI. Nunca amplia.
        var needed = width * TargetDpi / 72.0;
        var scale = needed < pixelWidth ? needed / pixelWidth : 1.0;
        var scaledWidth = Math.Max(1, (int)Math.Round(pixelWidth * scale));
        var scaledHeight = Math.Max(1, (int)Math.Round(pixelHeight * scale));

        return new ImagePlacement(
            x,
            y,
            width,
            height,
            effectiveDpi,
            effectiveDpi < MinimumDpi,
            scaledWidth,
            scaledHeight);
    }

    /// <summary>
    /// Aplica a orientação EXIF às dimensões.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 11 da S16.</b> Foto de celular vem com
    /// <c>/Orientation</c> 6 ou 8: os pixels estão deitados, e o leitor gira
    /// na hora de mostrar. Sem trocar largura por altura antes de calcular o
    /// layout, a página sai deitada ou a imagem sai cortada.
    /// </remarks>
    public static (int Width, int Height) ApplyOrientation(
        int pixelWidth, int pixelHeight, int orientation)
    {
        // 5..8 giram 90°/270°: largura e altura trocam de lugar.
        // 1..4 são identidade ou espelhamento: as dimensões não mudam.
        return orientation is >= 5 and <= 8
            ? (pixelHeight, pixelWidth)
            : (pixelWidth, pixelHeight);
    }

    /// <summary>Descrição do DPI para o relatório (não é só um número: é o critério).</summary>
    public static string DescribeDpi(double effectiveDpi) =>
        string.Format(
            CultureInfo.GetCultureInfo("pt-BR"),
            "{0:F0} DPI{1}",
            effectiveDpi,
            effectiveDpi < MinimumDpi ? $" (abaixo do mínimo de {MinimumDpi:F0})" : string.Empty);
}
