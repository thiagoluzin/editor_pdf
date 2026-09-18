using OpenCvSharp;

namespace PDFStudio.Imaging;

/// <summary>Como a máscara dos caracteres antigos é construída (S20).</summary>
/// <param name="InkThreshold">
/// Quanto um pixel tem de se afastar do fundo local para contar como tinta.
/// Baixo demais marca a textura do papel; alto demais deixa fantasma.
/// </param>
/// <param name="Padding">
/// Quantos pixels a máscara cresce além da tinta detectada. É o que cobre o
/// <b>antialiasing</b>: sem ele sobra um halo cinza em volta de cada letra — o
/// "borrão" que a Definição de pronto proíbe a 200% de zoom.
/// </param>
/// <param name="RuleRunFraction">
/// Fração da largura da região que um traço tem de cobrir, <b>sem interrupção</b>,
/// para a linha ser tratada como pauta e <b>preservada</b>.
/// </param>
public sealed record TextMaskOptions(
    double InkThreshold = 40.0,
    int Padding = 2,
    double RuleRunFraction = 0.8)
{
    public static TextMaskOptions Default { get; } = new();
}

/// <summary>O que a máscara encontrou (S20).</summary>
/// <param name="InkPixels">Pixels marcados como tinta a apagar.</param>
/// <param name="PreservedRuleRows">Linhas de pauta poupadas, por região.</param>
/// <param name="Regions">Quantas regiões foram processadas.</param>
public sealed record TextMaskReport(int InkPixels, int PreservedRuleRows, int Regions);

/// <summary>
/// Constrói a máscara dos <b>caracteres antigos</b> a partir das caixas do OCR.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a caixa do OCR não basta.</b> A caixa é um retângulo em volta da
/// linha inteira: pintá-la de fundo apagaria também o que está <i>atrás</i> do
/// texto — a pauta do papel, a sombra da foto, o carimbo. A máscara refina a
/// caixa por <b>cor</b>: dentro da região, só vira máscara o pixel que se afasta
/// do fundo local (tinta), e não a caixa toda.
/// </para>
/// <para>
/// <b>O fundo local sai de um fechamento morfológico</b>, não de uma cor única.
/// O fechamento (dilatar e erodir) apaga traços escuros <i>finos</i> e mantém a
/// variação larga — que é exatamente a diferença entre letra e sombra de foto.
/// Uma cor média única falharia na foto com sombra, onde o fundo atravessa a
/// região mudando de tom.
/// </para>
/// <para>
/// <b>A pauta é poupada de propósito.</b> Num papel pautado a linha horizontal
/// atravessa a caixa inteira; tratá-la como tinta faria a reconstrução apagá-la
/// e o resultado teria um <b>buraco na pauta</b> — um defeito tão visível quanto
/// o fantasma que a sessão quer evitar. A pauta é reconhecida por geometria
/// (traço contínuo cobrindo quase toda a largura da região), o que a separa de
/// texto: entre letras há vãos.
/// </para>
/// <para>
/// <b>Limitação conhecida:</b> um texto <i>sublinhado</i> tem exatamente essa
/// geometria e é tratado como pauta — o sublinhado sobrevive à edição. Está
/// registrado em <c>SESSOES/PENDENCIAS.md</c>.
/// </para>
/// </remarks>
public static class TextMaskBuilder
{
    /// <summary>
    /// Constrói a máscara (<c>CV_8UC1</c>, 255 = apagar) das regiões dadas.
    /// </summary>
    /// <param name="page">Página em BGR ou tons de cinza.</param>
    /// <param name="regions">
    /// Regiões dos caracteres antigos, em <b>pixels do bitmap</b> (mesmo espaço das
    /// caixas do OCR). Aceita polígono para o texto inclinado.
    /// </param>
    /// <param name="options">Limiares; ver <see cref="TextMaskOptions"/>.</param>
    /// <param name="ct">Cancelamento.</param>
    public static Mat Build(
        Mat page,
        IReadOnlyList<Point[]> regions,
        TextMaskOptions? options = null,
        CancellationToken ct = default)
    {
        var (mask, _) = BuildWithReport(page, regions, options, ct);
        return mask;
    }

    /// <summary>
    /// Igual a <see cref="Build"/>, devolvendo também o relatório.
    /// </summary>
    /// <remarks>
    /// Existe para o teste poder medir <b>quantos</b> pixels entraram na máscara e
    /// <b>quantas</b> linhas de pauta foram poupadas. Sem número, "a máscara está
    /// certa" não é verificável — e máscara errada não estoura, só deixa fantasma.
    /// </remarks>
    public static (Mat Mask, TextMaskReport Report) BuildWithReport(
        Mat page,
        IReadOnlyList<Point[]> regions,
        TextMaskOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(regions);
        ImageStats.RequireNotEmpty(page, nameof(page));

        var opt = options ?? TextMaskOptions.Default;

        using var gray = ImageStats.EnsureGray(page);
        using var ink = InkMap(gray, opt.InkThreshold);

        var mask = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
        var retangulos = new List<Rect>(regions.Count);

        foreach (var region in regions)
        {
            ct.ThrowIfCancellationRequested();

            if (region is null || region.Length < 3)
            {
                throw new ArgumentException(
                    "Cada regiao precisa de pelo menos 3 pontos.", nameof(regions));
            }

            using var dentro = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.FillPoly(dentro, [region], Scalar.All(255));

            // Só a tinta que está DENTRO da região entra: o resto do documento
            // tem tinta em todo lugar e não pode ser tocado.
            using var recorte = new Mat();
            Cv2.BitwiseAnd(ink, dentro, recorte);

            Cv2.BitwiseOr(mask, recorte, mask);
            retangulos.Add(Cv2.BoundingRect(region));
        }

        if (opt.Padding > 0)
        {
            using var kernel = Cv2.GetStructuringElement(
                MorphShapes.Rect, new Size((2 * opt.Padding) + 1, (2 * opt.Padding) + 1));
            Cv2.Dilate(mask, mask, kernel);
        }

        // A pauta sai DEPOIS da dilatação, e a ordem não é detalhe: dilatar uma
        // linha de pauta já limpa a traria de volta, porque o texto encosta nela
        // (descendentes) e o kernel de 5x5 alcança duas linhas. Limpar depois
        // devolve a pauta intacta — e a pauta com um buraco é tão visível quanto
        // o fantasma que a sessão existe para evitar.
        var preservedRows = 0;
        foreach (var rect in retangulos)
        {
            ct.ThrowIfCancellationRequested();
            preservedRows += ClearRuleRows(mask, rect, opt);
        }

        var tinta = Cv2.CountNonZero(mask);
        return (mask, new TextMaskReport(tinta, preservedRows, regions.Count));
    }

    /// <summary>
    /// Mapa de tinta: 255 onde o pixel se afasta do fundo local.
    /// </summary>
    /// <remarks>
    /// O valor absoluto da diferença é de propósito: texto claro sobre fundo
    /// escuro (foto de lousa, etiqueta invertida) também é texto, e o que a
    /// sessão precisa é apagar o que <b>não é fundo</b> — não o que é escuro.
    /// </remarks>
    private static Mat InkMap(Mat gray, double threshold)
    {
        // Kernel 9x9: apaga traço de letra (2 a 6 px nesta resolução) e preserva a
        // variação larga (sombra, gradiente de foto, mancha de papel).
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(9, 9));
        using var fundo = new Mat();
        Cv2.MorphologyEx(gray, fundo, MorphTypes.Close, kernel);

        using var diff = new Mat();
        Cv2.Absdiff(gray, fundo, diff);

        var ink = new Mat();
        Cv2.Threshold(diff, ink, threshold, 255, ThresholdTypes.Binary);
        return ink;
    }

    /// <summary>
    /// Tira da máscara as linhas de pauta dentro de <paramref name="rect"/>.
    /// </summary>
    /// <returns>Quantas linhas foram poupadas.</returns>
    /// <remarks>
    /// <para>
    /// <b>A pauta é reconhecida pela máscara, não por um limiar de cinza.</b> A
    /// pergunta "esta linha é uma pauta?" é respondida com o mesmo critério que
    /// decidiu o que é tinta: o maior traço <b>contínuo</b> da linha cobre quase
    /// toda a largura da região? Um limiar de cinza separado ("escuro o bastante")
    /// erra nos dois sentidos — pauta clara de caderno ficaria de fora e seria
    /// apagada, e uma linha de texto em negrito poderia entrar e ser poupada.
    /// </para>
    /// <para>
    /// <b>O critério é o maior traço, e não a contagem de pixels.</b> Uma linha de
    /// texto densa tem muitos pixels de tinta e nenhum traço longo: entre letra e
    /// letra há vão. Contar pixels apagaria a máscara de uma linha de texto
    /// inteira — e o texto antigo sobreviveria inteiro, que é o pior resultado
    /// possível.
    /// </para>
    /// </remarks>
    private static int ClearRuleRows(Mat mask, Rect rect, TextMaskOptions opt)
    {
        var minimo = (int)Math.Ceiling(rect.Width * opt.RuleRunFraction);
        if (minimo < 4)
        {
            return 0;
        }

        var poupadas = 0;
        for (var y = rect.Top; y < rect.Bottom && y < mask.Rows; y++)
        {
            if (LongestInkRun(mask, y, rect) < minimo)
            {
                continue;
            }

            // Apaga a linha e as vizinhas: a pauta tem antialiasing em cima e
            // embaixo, e deixar 1 px de cada lado produziria um fio claro
            // atravessando a região — visível a 200%, exatamente o que o DoD
            // proíbe.
            for (var dy = -1; dy <= 1; dy++)
            {
                var linha = y + dy;
                if (linha >= rect.Top && linha < rect.Bottom && linha < mask.Rows)
                {
                    mask.Row(linha).SetTo(Scalar.All(0));
                }
            }

            poupadas++;
        }

        return poupadas;
    }

    /// <summary>Maior sequência contínua de pixels marcados na linha.</summary>
    private static int LongestInkRun(Mat mask, int y, Rect rect)
    {
        var melhor = 0;
        var atual = 0;
        for (var x = rect.Left; x < rect.Right && x < mask.Cols; x++)
        {
            if (mask.At<byte>(y, x) != 0)
            {
                atual++;
                if (atual > melhor)
                {
                    melhor = atual;
                }
            }
            else
            {
                atual = 0;
            }
        }

        return melhor;
    }
}
