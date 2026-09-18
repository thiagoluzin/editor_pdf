using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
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
                var imagem = SkiaBitmapBridge.ToBitmap(fundo);
                var desenho = ScannedTextRenderer.Draw(imagem, region, newText, estilo, opt);

                if (desenho.Warning is not null)
                {
                    avisos.Add(desenho.Warning);
                }

                var antes = ScannedTextRenderer.CropZoom(page, region.Bounds);
                var depois = ScannedTextRenderer.CropZoom(imagem, region.Bounds);
                var comparacao = ScannedTextRenderer.CompareZoom(page, imagem, region.Bounds);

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
                    UpdatedText(region, newText, desenho.TargetWidthPx, estilo),
                    relatorio);
            }
        }
    }

    /// <summary>
    /// A linha do OCR com o texto novo, pronta para a camada pesquisável.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O que muda e o que fica.</b> Muda o texto e o corpo (o corpo desenhado
    /// pode ter sido ajustado à mão). Ficam a posição e a <b>largura</b>: o texto
    /// novo foi comprimido para caber exatamente no espaço do antigo, então o
    /// retângulo de destaque da busca continua caindo em cima da linha da imagem.
    /// Se a largura fosse recalculada pelo corpo novo, o destaque sairia do lugar.
    /// </para>
    /// <para>
    /// <b>A confiança vai a 1,0 — e isso é informação, não otimismo.</b> O que
    /// está ali já não é reconhecimento: é o que o usuário digitou. Manter a
    /// confiança antiga faria a região continuar marcada como duvidosa para
    /// sempre, avisando sobre um texto que ninguém mais precisa conferir.
    /// </para>
    /// </remarks>
    private static OCRObject UpdatedText(
        ScannedEditRegion region, string newText, double widthPx, ScannedTextStyle estilo) =>
        new()
        {
            Id = region.Text.Id,
            PageIndex = region.Text.PageIndex,
            Text = newText,
            Confidence = 1.0,
            X = region.Text.X,
            Y = region.Text.Y,
            Width = widthPx > 0 ? widthPx : region.Text.Width,
            Height = region.Text.Height,
            Angle = region.Text.Angle,
            Baseline = region.Text.Baseline,
            Quad = region.Text.Quad,
            FontEstimate = DescreverFamilia(estilo),
            FontSizeEstimate = estilo.FontSizePx,
            Color = estilo.Color,
            BackgroundColor = region.Text.BackgroundColor,
            Line = region.Text.Line,
            Paragraph = region.Text.Paragraph,
            TableCell = region.Text.TableCell,
        };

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
