using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>Como o fundo da região foi reconstruído (S20).</summary>
public enum BackgroundFill
{
    /// <summary>Preenchimento pela cor dominante da moldura (fundo liso).</summary>
    DominantColor = 0,

    /// <summary>Inpainting do OpenCV (fundo com estrutura: pauta, sombra, textura).</summary>
    Inpaint = 1,
}

/// <summary>Ajustes da reconstrução (S20).</summary>
/// <param name="RingWidth">
/// Largura da moldura ao redor da região usada para medir o fundo. Precisa ser
/// maior que a espessura da tinta, senão a própria letra entra na amostra.
/// </param>
/// <param name="FlatnessThreshold">
/// Desvio padrão (0 a 255) da moldura até o qual o fundo é considerado <b>liso</b>.
/// </param>
/// <param name="InpaintRadius">Raio do inpainting, em pixels.</param>
/// <param name="Padding">
/// Margem da região incluída na reconstrução (o que o fundo recebe de volta
/// depois de reconstruído). Cobre o antialiasing que a máscara dilatou.
/// </param>
public sealed record BackgroundOptions(
    int RingWidth = 8,
    double FlatnessThreshold = 6.0,
    double InpaintRadius = 3.0,
    int Padding = 2)
{
    public static BackgroundOptions Default { get; } = new();
}

/// <summary>O que a reconstrução decidiu e mediu (S20).</summary>
/// <param name="Fill">Caminho escolhido.</param>
/// <param name="BorderStdDev">Desvio padrão medido na moldura (a prova da decisão).</param>
/// <param name="DominantColor">Cor dominante da moldura, quando o fundo é liso.</param>
/// <param name="FilledPixels">Pixels de fundo que foram escritos.</param>
public sealed record BackgroundReport(
    BackgroundFill Fill,
    double BorderStdDev,
    (byte B, byte G, byte R)? DominantColor,
    int FilledPixels);

/// <summary>
/// Reconstrói o fundo por baixo dos caracteres apagados (S20).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que duas estratégias e não só inpaint.</b> O inpainting do OpenCV
/// propaga a textura da borda para dentro do buraco. Num fundo <b>liso</b> — o
/// caso mais comum de documento escaneado — essa propagação não tem o que
/// propagar e o resultado fica com manchas e um degradezinho que aparece a 200%
/// de zoom. Preencher com a cor dominante da moldura, nesse caso, é
/// <i>melhor</i> que o inpaint: é exatamente o que o papel é. O inpaint fica
/// reservado para o fundo que <b>tem</b> estrutura a atravessar a região —
/// pauta, sombra de foto, gradiente.
/// </para>
/// <para>
/// <b>A decisão é medida, não adivinhada.</b> O critério é o desvio padrão da
/// moldura ao redor da região: fundo liso tem desvio perto de zero (ruído do
/// scanner). O número vai no relatório, então "escolheu o caminho errado" vira
/// um valor para conferir, não uma opinião.
/// </para>
/// <para>
/// <b>Só a região é escrita.</b> A imagem devolvida é um clone da original com
/// alteração <b>apenas</b> dentro do retângulo da região (mais a margem). Isso é
/// o que a Definição de pronto chama de "resto da imagem intacto": não é
/// promessa, é construção — nenhum outro pixel é tocado.
/// </para>
/// </remarks>
public static class BackgroundReconstructor
{
    /// <summary>
    /// Reconstrói o fundo onde a <paramref name="mask"/> marca.
    /// </summary>
    /// <param name="page">Página em BGR.</param>
    /// <param name="mask"><c>CV_8UC1</c>, 255 onde o texto antigo estava.</param>
    /// <param name="options">Ajustes; ver <see cref="BackgroundOptions"/>.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <returns>Imagem nova (clone com a região refeita) e o relatório.</returns>
    public static (Mat Image, BackgroundReport Report) Reconstruct(
        Mat page,
        Mat mask,
        BackgroundOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(mask);
        ImageStats.RequireNotEmpty(page, nameof(page));
        ImageStats.RequireNotEmpty(mask, nameof(mask));

        if (page.Channels() != 3)
        {
            throw new ArgumentException(
                $"A reconstrucao trabalha em BGR de 3 canais; a imagem tem {page.Channels()}.",
                nameof(page));
        }

        if (mask.Rows != page.Rows || mask.Cols != page.Cols)
        {
            throw new ArgumentException(
                $"A mascara ({mask.Cols}x{mask.Rows}) nao tem o tamanho da imagem ({page.Cols}x{page.Rows}).",
                nameof(mask));
        }

        var opt = options ?? BackgroundOptions.Default;
        var tinta = Cv2.CountNonZero(mask);
        var resultado = page.Clone();

        if (tinta == 0)
        {
            // Nada a apagar: devolver a imagem intacta é o resultado certo, e não
            // um erro. Um fundo "reconstruído" sem máscara inventaria pixels.
            return (resultado, new BackgroundReport(BackgroundFill.DominantColor, 0, null, 0));
        }

        var rect = Cv2.BoundingRect(mask);
        var medida = MeasureBorder(resultado, rect, opt.RingWidth);
        var liso = medida.StdDev <= opt.FlatnessThreshold;

        ct.ThrowIfCancellationRequested();

        if (liso)
        {
            PreencherComCorDominante(resultado, mask, rect, medida, opt);
            return (resultado, new BackgroundReport(
                BackgroundFill.DominantColor, medida.StdDev, medida.Median, tinta));
        }

        ReconstruirComInpaint(resultado, mask, rect, opt, ct);
        return (resultado, new BackgroundReport(
            BackgroundFill.Inpaint, medida.StdDev, null, tinta));
    }

    /// <summary>Mede a moldura ao redor da região: desvio padrão e cor mediana.</summary>
    /// <remarks>
    /// A mediana por canal, e não a média: uma sombra de carimbo ou um fio de
    /// pauta que encoste na moldura desloca a média e não desloca a mediana.
    /// </remarks>
    private static (double StdDev, (byte B, byte G, byte R) Median) MeasureBorder(
        Mat page, Rect rect, int ringWidth)
    {
        var esquerda = Math.Max(0, rect.Left - ringWidth);
        var topo = Math.Max(0, rect.Top - ringWidth);
        var direita = Math.Min(page.Cols, rect.Right + ringWidth);
        var baixo = Math.Min(page.Rows, rect.Bottom + ringWidth);

        var amostras = new List<(byte B, byte G, byte R)>();
        for (var y = topo; y < baixo; y++)
        {
            for (var x = esquerda; x < direita; x++)
            {
                // Só a moldura: o miolo é justamente o que está sendo apagado.
                var dentro = x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
                if (dentro)
                {
                    continue;
                }

                var pixel = page.At<Vec3b>(y, x);
                amostras.Add((pixel.Item0, pixel.Item1, pixel.Item2));
            }
        }

        if (amostras.Count == 0)
        {
            return (0, (255, 255, 255));
        }

        var b = Mediana(amostras.Select(a => a.B));
        var g = Mediana(amostras.Select(a => a.G));
        var r = Mediana(amostras.Select(a => a.R));

        // Desvio padrão da luminância, que é o que o olho lê como "fundo liso".
        var lum = amostras.Select(a => (0.114 * a.B) + (0.587 * a.G) + (0.299 * a.R)).ToArray();
        var media = lum.Average();
        var variancia = lum.Sum(v => (v - media) * (v - media)) / lum.Length;

        return (Math.Sqrt(variancia), (b, g, r));
    }

    private static byte Mediana(IEnumerable<byte> valores)
    {
        var ordenados = valores.OrderBy(v => v).ToArray();
        return ordenados[ordenados.Length / 2];
    }

    /// <summary>Preenche só os pixels da máscara com a cor da moldura.</summary>
    private static void PreencherComCorDominante(
        Mat page,
        Mat mask,
        Rect rect,
        (double StdDev, (byte B, byte G, byte R) Median) medida,
        BackgroundOptions opt)
    {
        using var area = new Mat(page, Expandir(rect, opt.Padding, page));
        using var areaMask = new Mat(mask, Expandir(rect, opt.Padding, page));
        area.SetTo(new Scalar(medida.Median.B, medida.Median.G, medida.Median.R), areaMask);
    }

    /// <summary>Inpainting do OpenCV, restrito ao retângulo da região.</summary>
    /// <remarks>
    /// O recorte não é otimização: é o que garante que o inpainting não toque em
    /// nada fora da região. Rodando na página inteira, o resultado <i>deveria</i>
    /// ser idêntico fora da máscara, mas "deveria" não é uma prova — e a
    /// Definição de pronto exige prova por pixel diff.
    /// </remarks>
    private static void ReconstruirComInpaint(
        Mat page, Mat mask, Rect rect, BackgroundOptions opt, CancellationToken ct)
    {
        var area = Expandir(rect, opt.Padding, page);
        using var recorte = new Mat(page, area);
        using var recorteMask = new Mat(mask, area);

        ct.ThrowIfCancellationRequested();

        using var corrigido = new Mat();
        Cv2.Inpaint(recorte, recorteMask, corrigido, opt.InpaintRadius, InpaintMethod.Telea);

        // Devolve só os pixels mascarados: o inpainting pode mexer na vizinhança
        // e a região reconstruída não pode "vazar" para o resto da imagem.
        corrigido.CopyTo(recorte, recorteMask);
    }

    /// <summary>Retângulo crescido por <paramref name="padding"/>, preso à imagem.</summary>
    private static Rect Expandir(Rect rect, int padding, Mat page)
    {
        var x = Math.Max(0, rect.Left - padding);
        var y = Math.Max(0, rect.Top - padding);
        var direita = Math.Min(page.Cols, rect.Right + padding);
        var baixo = Math.Min(page.Rows, rect.Bottom + padding);
        return new Rect(x, y, Math.Max(1, direita - x), Math.Max(1, baixo - y));
    }
}
