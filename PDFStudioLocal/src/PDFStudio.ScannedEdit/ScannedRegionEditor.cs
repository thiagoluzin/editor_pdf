using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using OpenCvSharp;
using SkiaSharp;

namespace PDFStudio.ScannedEdit;

/// <summary>O que a edição de uma região fez, em números (S20).</summary>
/// <param name="MaskPixels">Pixels de texto antigo que a máscara marcou.</param>
/// <param name="BackgroundFill">Como o fundo foi refeito (cor dominante ou inpaint).</param>
/// <param name="BorderStdDev">
/// Desvio padrão da moldura ao redor da região — a <b>medida</b> que decidiu o
/// caminho da reconstrução.
/// </param>
/// <param name="DominantColor">Cor usada no preenchimento, quando o fundo era liso.</param>
/// <param name="FontSizePx">Corpo usado no desenho, em pixels.</param>
/// <param name="Family">Grupo tipográfico usado.</param>
/// <param name="Bold">Peso usado.</param>
/// <param name="Color">Cor usada.</param>
/// <param name="HorizontalScale">Escala horizontal aplicada (1,0 = sem compressão).</param>
/// <param name="AngleDegrees">Inclinação usada no desenho.</param>
/// <param name="Warnings">Tudo que pode não ter ficado perfeito, em texto legível.</param>
public sealed record ScannedRegionReport(
    int MaskPixels,
    BackgroundFill BackgroundFill,
    double BorderStdDev,
    (byte B, byte G, byte R)? DominantColor,
    double FontSizePx,
    string Family,
    bool Bold,
    ModelColor Color,
    double HorizontalScale,
    double AngleDegrees,
    IReadOnlyList<string> Warnings);

/// <summary>Resultado da edição de uma região (S20).</summary>
/// <param name="Image">Página inteira com a região refeita; o resto, intacto.</param>
/// <param name="PreviewBefore">Recorte da região antes, a 400%.</param>
/// <param name="PreviewAfter">Recorte da região depois, a 400%.</param>
/// <param name="PreviewComparison">Os dois lado a lado.</param>
/// <param name="UpdatedText">A linha do OCR já com o texto novo, para a camada pesquisável.</param>
/// <param name="Report">O que foi feito e o que pode não ficar perfeito.</param>
/// <remarks>
/// <b>Descartável porque é dono de quatro bitmaps.</b> Um scan de 2500×3300 são
/// ~33 MB por bitmap; quatro deles por edição, sem liberar, esgotam a memória do
/// processo em poucos cliques. Quem chama descarta (ou guarda o que precisar
/// antes de descartar).
/// </remarks>
public sealed record ScannedRegionEdit(
    SKBitmap Image,
    SKBitmap PreviewBefore,
    SKBitmap PreviewAfter,
    SKBitmap PreviewComparison,
    OCRObject UpdatedText,
    ScannedRegionReport Report) : IDisposable
{
    /// <summary>Libera os quatro bitmaps.</summary>
    public void Dispose()
    {
        Image.Dispose();
        PreviewBefore.Dispose();
        PreviewAfter.Dispose();
        PreviewComparison.Dispose();
    }
}

/// <summary>
/// Edita o texto <b>dentro da fotografia</b> de uma página escaneada (S20).
/// </summary>
/// <remarks>
/// <para>
/// <b>A ordem dos passos é a garantia do resultado, não uma sequência qualquer.</b>
/// Apagar e depois redesenhar no mesmo bitmap é o que impede o texto novo de
/// nascer por baixo do antigo: a reconstrução do fundo <b>apaga a tinta</b> e o
/// desenho acontece sobre o fundo já limpo. Invertido (desenhar e depois
/// reconstruir) o fundo passaria por cima do texto novo.
/// </para>
/// <para>
/// <b>O bitmap de entrada nunca é alterado.</b> A máscara e a reconstrução
/// trabalham sobre cópias; a saída é um bitmap novo. Isso é o que permite provar
/// "o resto da imagem intacto" comparando os dois lado a lado — e é o que deixa a
/// interface desenhar o preview antes de aplicar sem sujar o documento.
/// </para>
/// <para>
/// <b>Só a região é reconstruída.</b> A máscara é construída a partir do polígono
/// de <b>uma</b> região e a reconstrução só escreve dentro do retângulo dela. A
/// Definição de pronto proíbe "aplicar em página inteira de uma vez", e a
/// proibição é estrutural aqui: não existe caminho de código que receba a página
/// toda como região.
/// </para>
/// </remarks>
public static class ScannedRegionEditor
{
    /// <summary>
    /// Troca o texto de uma região por <paramref name="newText"/>.
    /// </summary>
    /// <param name="page">
    /// Página renderizada <b>na resolução da imagem</b> (mesmas dimensões em
    /// pixels do XObject). É o bitmap sobre o qual o OCR rodou.
    /// </param>
    /// <param name="region">Região editada (vinda do <see cref="ScannedEditPlanner"/>).</param>
    /// <param name="newText">Texto novo; vazio apaga sem redesenhar.</param>
    /// <param name="options">Ajustes manuais (fonte, corpo, cor, posição) e limites.</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">
    /// Região não editável, ou bitmap com dimensão diferente da imagem do documento.
    /// </exception>
    public static ScannedRegionEdit Edit(
        SKBitmap page,
        ScannedEditRegion region,
        string newText,
        ScannedEditOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(region);

        var opt = options ?? ScannedEditOptions.Default;

        if (!region.IsEditable)
        {
            throw new ArgumentException(
                $"A regiao {region.Text.Id} nao e editavel (capacidade {region.Capability}).",
                nameof(region));
        }

        RequireSameResolution(page, region.Image);
        bool moved = opt.OffsetX != 0 || opt.OffsetY != 0;
        if (moved && (!double.IsFinite(opt.OffsetX) || !double.IsFinite(opt.OffsetY) ||
            region.Bounds.Left + opt.OffsetX < 0 || region.Bounds.Top + opt.OffsetY < 0 ||
            region.Bounds.Right + opt.OffsetX > page.Width || region.Bounds.Bottom + opt.OffsetY > page.Height))
            throw new ArgumentOutOfRangeException(nameof(options), "O deslocamento colocaria a linha fora da página.");

        var avisos = new List<string>();
        if (region.Warning is not null)
        {
            avisos.Add(region.Warning);
        }

        ct.ThrowIfCancellationRequested();

        // 1 e 2. Mascara do texto antigo + fundo reconstruido, sobre uma copia.
        using var paginaBgr = SkiaBitmapBridge.ToMat(page);
        var (mask, mascara) = TextMaskBuilder.BuildWithReport(
            paginaBgr, [region.Polygon], opt.Mask, ct);
        using (mask)
        {
            var (fundo, relatorioFundo) = BackgroundReconstructor.Reconstruct(
                paginaBgr, mask, opt.Background, ct);

            using (fundo)
            {
                if (relatorioFundo.Fill == BackgroundFill.Inpaint && relatorioFundo.BorderStdDev > 0)
                {
                    // Nao e defeito: e o caminho certo para fundo com estrutura.
                    // Vai no relatorio para o revisor ver POR QUE o inpaint foi
                    // escolhido, em vez de achar que a cor dominante falhou.
                    avisos.Add(
                        $"o fundo da regiao nao e liso (desvio {Num(relatorioFundo.BorderStdDev)}): " +
                        "a reconstrucao usou inpainting, que propaga a textura da volta para dentro.");
                }

                // 3. Estilo (fonte, corpo, cor) e 4. redesenho do texto novo.
                var estilo = ScannedTextStyle.FromOcr(region.Text).With(opt);
                bool moveInk = moved && newText == region.CurrentText && opt.FontFamily == null &&
                    opt.FontSize == null && opt.Color == null;
                if (moveInk) MoveInk(paginaBgr, fundo, mask, opt.OffsetX, opt.OffsetY);
                var imagem = SkiaBitmapBridge.ToBitmap(fundo);
                var desenho = moveInk
                    ? new ScannedRenderReport(region.Text.Width, region.Text.Width, 1, region.Text.Baseline - region.Text.Y, region.Text.Angle, null)
                    : ScannedTextRenderer.Draw(imagem, region, newText, estilo, opt);

                if (desenho.Warning is not null)
                {
                    avisos.Add(desenho.Warning);
                }

                var antes = ScannedTextRenderer.CropZoom(page, region.Bounds);
                int Pan(double delta) => (int)Math.Round(delta - Math.Clamp(delta,
                    -ScannedTextRenderer.PreviewMargin, ScannedTextRenderer.PreviewMargin));
                var destination = new Rect(region.Bounds.X + Pan(opt.OffsetX),
                    region.Bounds.Y + Pan(opt.OffsetY), region.Bounds.Width, region.Bounds.Height);
                var depois = ScannedTextRenderer.CropZoom(imagem, destination);
                var comparacao = ScannedTextRenderer.CompareCrops(antes, depois);

                var relatorio = new ScannedRegionReport(
                    mascara.InkPixels,
                    relatorioFundo.Fill,
                    relatorioFundo.BorderStdDev,
                    relatorioFundo.DominantColor,
                    estilo.FontSizePx,
                    estilo.Family,
                    estilo.Bold,
                    estilo.Color,
                    desenho.HorizontalScale,
                    desenho.AngleDegrees,
                    avisos);

                return new ScannedRegionEdit(
                    imagem,
                    antes,
                    depois,
                    comparacao,
                    UpdatedText(region, newText, desenho, estilo, opt),
                    relatorio);
            }
        }
    }

    // Transfere a diferença de cor entre a tinta e o fundo reconstruído. O
    // recorte é independente do destino, inclusive em movimentos sobrepostos.
    private static void MoveInk(Mat original, Mat background, Mat mask, double dx, double dy)
    {
        var bounds = Cv2.BoundingRect(mask);
        if (bounds.Width == 0 || bounds.Height == 0) return;
        using var source = new Mat(original, bounds);
        using var clean = new Mat(background, bounds);
        using var ink = new Mat();
        Cv2.Subtract(source, clean, ink, dtype: MatType.CV_16S);
        int x = (int)Math.Floor(bounds.X + dx), y = (int)Math.Floor(bounds.Y + dy);
        var target = new Rect(Math.Max(0, x), Math.Max(0, y),
            Math.Min(background.Width, x + bounds.Width + 1) - Math.Max(0, x),
            Math.Min(background.Height, y + bounds.Height + 1) - Math.Max(0, y));
        using var transform = Mat.Eye(2, 3, MatType.CV_64F).ToMat();
        transform.Set(0, 2, bounds.X + dx - target.X);
        transform.Set(1, 2, bounds.Y + dy - target.Y);
        using var shifted = new Mat();
        Cv2.WarpAffine(ink, shifted, transform, target.Size);
        using var destination = new Mat(background, target);
        Cv2.Add(destination, shifted, destination, dtype: MatType.CV_8U);
    }

    /// <summary>A linha pesquisável acompanha a posição e a largura desenhadas.</summary>
    private static OCRObject UpdatedText(ScannedEditRegion region, string newText, ScannedRenderReport draw,
        ScannedTextStyle estilo, ScannedEditOptions options)
    {
        var text = region.Text;
        OcrPoint Shift(OcrPoint p) => new(p.X + options.OffsetX, p.Y + options.OffsetY);
        var q = text.Quad;
        var quad = draw.DrawnQuad ?? (q == OcrQuad.Empty ? q :
            new OcrQuad(Shift(q.TopLeft), Shift(q.TopRight), Shift(q.BottomRight), Shift(q.BottomLeft)));
        (double X, double Y, double Width, double Height) bounds = draw.DrawnQuad?.Bounds ??
            (text.X + options.OffsetX, text.Y + options.OffsetY, text.Width, text.Height);
        double baseline = draw.DrawnQuad.HasValue ? bounds.Y + draw.BaselineFraction * bounds.Height : text.Baseline + options.OffsetY;
        return new()
        {
            Id = region.Text.Id,
            PageIndex = region.Text.PageIndex,
            Text = newText,
            Confidence = 1.0,
            X = bounds.X,
            Y = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height,
            Angle = region.Text.Angle,
            Baseline = baseline,
            Quad = quad,
            FontEstimate = DescreverFamilia(estilo),
            FontSizeEstimate = estilo.FontSizePx,
            Color = estilo.Color,
            BackgroundColor = region.Text.BackgroundColor,
            Line = region.Text.Line,
            Paragraph = region.Text.Paragraph,
            TableCell = region.Text.TableCell,
        };
    }

    /// <summary>Família e peso no vocabulário de <see cref="OCRObject.FontEstimate"/>.</summary>
    private static string DescreverFamilia(ScannedTextStyle estilo) =>
        estilo.Bold ? estilo.Family + " bold" : estilo.Family;

    /// <summary>
    /// Recusa bitmap que não está na resolução da imagem do documento.
    /// </summary>
    /// <remarks>
    /// A checagem também está no planejador; aqui ela é a última linha de defesa.
    /// Uma região montada à mão (teste, integração) com bitmap de outra resolução
    /// produziria máscara deslocada — o defeito silencioso que esta sessão existe
    /// para evitar. Silencioso, não: sobra um pedaço da letra antiga e o texto novo
    /// sai do lugar, sem exceção nenhuma.
    /// </remarks>
    private static void RequireSameResolution(SKBitmap page, ImageObject image)
    {
        var largura = Math.Abs(page.Width - image.WidthInSamples);
        var altura = Math.Abs(page.Height - image.HeightInSamples);

        if (largura > ScannedEditPlanner.TolerancePx || altura > ScannedEditPlanner.TolerancePx)
        {
            throw new ArgumentException(
                $"O bitmap tem {page.Width}x{page.Height} px e a imagem {image.Id} tem " +
                $"{image.WidthInSamples}x{image.HeightInSamples} amostras. A edicao por regiao exige " +
                "as duas na mesma resolucao: com escalas diferentes a mascara erra o alvo e sobra " +
                "texto antigo na imagem.",
                nameof(page));
        }
    }

    private static string Num(double valor) =>
        valor.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}
