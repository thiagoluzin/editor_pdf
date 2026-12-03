using PDFStudio.DocumentModel;

namespace PDFStudio.ScannedEdit;

/// <summary>
/// Estilo estimado do texto original (S20), no vocabulário da S19.
/// </summary>
/// <param name="Family">
/// O OCR estima o grupo da fonte pela imagem. Quando o usuário escolhe uma
/// fonte instalada ao editar a linha, as próximas edições usam essa família.
/// </param>
/// <param name="Bold">Traço grosso para a altura da caixa.</param>
/// <param name="FontSizePx">Corpo em pixels do bitmap.</param>
/// <param name="Color">Cor da tinta.</param>
/// <param name="SlantDegrees">Inclinação da linha, em graus (positivo = sobe para a direita).</param>
/// <remarks>
/// <para>
/// <b>O que esta sessão NÃO estima de novo.</b> Cor da tinta, espessura de traço,
/// família e corpo já saíram do <c>OcrStyleEstimator</c> da S19, medidos sobre o
/// mesmo recorte que o OCR reconheceu. Reestimar aqui seria criar uma segunda
/// verdade sobre a mesma imagem — e as duas divergiriam. Esta sessão <b>consome</b>
/// a estimativa e a traduz para o desenho.
/// </para>
/// <para>
/// <b>O corpo é a altura da caixa.</b> Foi medido na S19: a caixa do DBNet mede
/// 30 a 38 px para texto desenhado com 33 px, ou seja, a caixa <b>é</b> o corpo
/// (não 1,4× como se supõe de métricas tipográficas).
/// </para>
/// </remarks>
public sealed record ScannedTextStyle(
    string Family,
    bool Bold,
    double FontSizePx,
    ModelColor Color,
    double SlantDegrees)
{
    /// <summary>Corpo mínimo aceito: corpo zero não desenha nada e esconde o defeito.</summary>
    public const double MinimumFontSize = 1.0;

    /// <summary>Traduz a estimativa do OCR para o estilo de desenho.</summary>
    public static ScannedTextStyle FromOcr(OCRObject text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var estimativa = text.FontEstimate ?? string.Empty;
        var name = estimativa.EndsWith(" bold", StringComparison.OrdinalIgnoreCase) ? estimativa[..^5] : estimativa;
        var familia = estimativa.Contains("monospace", StringComparison.OrdinalIgnoreCase)
            ? "monospace"
            : estimativa.Contains("serif", StringComparison.OrdinalIgnoreCase)
                && !estimativa.Contains("sans-serif", StringComparison.OrdinalIgnoreCase)
                ? "serif"
                : "sans-serif";

        return new ScannedTextStyle(
            name is not ("" or "sans-serif" or "serif" or "monospace") && PDFStudio.Core.Editing.TextEngine.IsFamilyInstalled(name) ? name : familia,
            estimativa.Contains("bold", StringComparison.OrdinalIgnoreCase),
            Math.Max(MinimumFontSize, text.FontSizeEstimate),
            text.Color,
            text.Angle);
    }

    /// <summary>Aplica os ajustes manuais por cima do estimado.</summary>
    public ScannedTextStyle With(ScannedEditOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var familia = string.IsNullOrWhiteSpace(options.FontFamily) ? Family : options.FontFamily!;

        return this with
        {
            Family = familia,
            FontSizePx = Math.Max(MinimumFontSize, options.FontSize ?? FontSizePx),
            Color = options.Color ?? Color,
        };
    }
}
