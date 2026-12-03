using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Caixa de edicao no lugar: onde ela fica, que fonte usa e o que o motor
/// decidiu sobre o texto.
/// </summary>
/// <remarks>
/// <b>Nao conhece WPF.</b> E um registro de numeros, para o calculo poder ser
/// testado sem subir uma janela. O objeto WPF que consome isto e o
/// <c>InlineTextEdit</c>, na <c>PDFStudio.UI</c>.
/// </remarks>
/// <param name="ObjectId">Id do objeto em edicao.</param>
/// <param name="PageIndex">Pagina do objeto.</param>
/// <param name="X">Esquerda da caixa, em pixels de dispositivo.</param>
/// <param name="Y">Topo da caixa, em pixels de dispositivo.</param>
/// <param name="Width">Largura da caixa, em pixels de dispositivo.</param>
/// <param name="Height">Altura da caixa, em pixels de dispositivo.</param>
/// <param name="RotationDegrees">Rotacao no espaco exibido (Y para cima).</param>
/// <param name="FontFamily">Familia instalada que aproxima a fonte do PDF.</param>
/// <param name="FontSizePx">Corpo da fonte em pixels (pontos x escala).</param>
/// <param name="IsBold">Peso a partir de 600.</param>
/// <param name="IsItalic">Italico ou obliquo.</param>
/// <param name="FillColor">Cor de preenchimento do texto.</param>
/// <param name="Text">Texto em edicao.</param>
/// <param name="Level">Nivel calculado pelo motor.</param>
/// <param name="CanApply">
/// Veredito do motor para o texto <b>atual</b>. Falso significa que o objeto
/// nao deve nem abrir a caixa: o <see cref="Warning"/> explica por que, e a
/// mensagem vem pronta — a UI nao tem permissao para decidir editabilidade
/// por conta propria (armadilha nº 8 da S09).
/// </param>
/// <param name="Warning">Aviso do motor, quando houver.</param>
public sealed record InlineEditBox(
    string ObjectId,
    int PageIndex,
    double X,
    double Y,
    double Width,
    double Height,
    double RotationDegrees,
    string FontFamily,
    double FontSizePx,
    bool IsBold,
    bool IsItalic,
    DocumentModel.ModelColor FillColor,
    string Text,
    TextEditLevel Level,
    bool CanApply,
    string? Warning);

/// <summary>
/// Calcula a caixa de edicao no lugar a partir do objeto e dos cantos ja
/// convertidos para pixels de dispositivo (S11, tarefa 3).
/// </summary>
/// <remarks>
/// <para>
/// <b>Os cantos entram prontos.</b> A conversao ponto → pixel mora em
/// <see cref="PageGeometry.ToPixels"/>, que e a unica formula de coordenada do
/// projeto. Quem chama (o viewer) obtem os cantos por
/// <c>TextObjectHitTester.DeviceCorners</c> — exatamente os mesmos que desenham
/// o poligono do objeto. Passar os cantos em vez do objeto mantem este calculo
/// testavel sem WPF e sem PdfPig.
/// </para>
/// </remarks>
public static class InlineEditLayout
{
    /// <summary>Margem ao redor do quadrilatero, em pixels.</summary>
    public const double PaddingPx = 3;

    /// <summary>
    /// Menor largura da caixa. Um glifo unico daria uma caixa de poucos pixels,
    /// onde nao ha nem onde clicar.
    /// </summary>
    public const double MinimumWidthPx = 48;

    /// <summary>Menor corpo de fonte legivel na caixa, em pixels.</summary>
    public const double MinimumFontPx = 8;

    /// <summary>
    /// Margem vertical da caixa em relacao ao corpo da fonte. O texto tem
    /// ascendente e descendente que o AABB da tinta nao mostra inteiros.
    /// </summary>
    public const double HeightToFontSizeRatio = 1.2;

    public static InlineEditBox Build(
        DocumentModel.TextObject obj,
        IReadOnlyList<PdfPoint> deviceCorners,
        double scale,
        ITextEngine engine, TextEditPlan? currentPlan = null)
    {
        ArgumentNullException.ThrowIfNull(obj);
        ArgumentNullException.ThrowIfNull(engine);

        if (deviceCorners.Count == 0)
        {
            throw new ArgumentException(
                "Os cantos do objeto sao obrigatorios: sem eles a caixa nao tem onde ficar.",
                nameof(deviceCorners));
        }

        var plan = currentPlan ?? (obj.IsInserted ? engine.PlanInsertion(EditPlanBuilder.InsertionRequestOf(obj))
            : engine.Edit(obj, obj.CurrentText));

        var left = deviceCorners.Min(c => c.X);
        var top = deviceCorners.Min(c => c.Y);
        var right = deviceCorners.Max(c => c.X);
        var bottom = deviceCorners.Max(c => c.Y);

        var fontSizePx = plan.State.FontSize * scale;
        var state = plan.State;

        return new InlineEditBox(
            ObjectId: obj.Id,
            PageIndex: obj.PageIndex,
            X: left - PaddingPx,
            Y: top - PaddingPx,
            // A caixa e um pouco maior que a tinta: o caret precisa de espaco e
            // o texto novo pode ser um pouco mais largo que o original, dentro
            // da tolerancia do motor.
            Width: Math.Max(right - left + (PaddingPx * 2), MinimumWidthPx),
            Height: Math.Max(
                bottom - top + (PaddingPx * 2),
                Math.Max(fontSizePx, MinimumFontPx) * HeightToFontSizeRatio),
            RotationDegrees: state.RotationDegrees,
            FontFamily: TextEngine.FamilyOf(obj),
            FontSizePx: Math.Max(fontSizePx, MinimumFontPx),
            IsBold: state.FontWeight >= 600,
            IsItalic: state.FontIsItalic,
            FillColor: state.FillColor,
            Text: obj.CurrentText,
            Level: plan.Level,
            CanApply: plan.CanApply,
            Warning: plan.Warning);
    }
}
