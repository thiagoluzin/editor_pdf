using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Ponto em <b>pontos PDF nativos</b>: origem no canto inferior-esquerdo, eixo
/// Y para cima.
/// </summary>
/// <remarks>
/// Mesmas convencoes de <see cref="ModelBounds"/> — inclusive a ressalva: nao e
/// o mesmo espaco de <c>PDFStudio.Core.Pdf.PdfRect</c>, que tem Y para baixo.
/// </remarks>
public readonly record struct ModelPoint(double X, double Y)
{
    public static ModelPoint Origin => new(0, 0);

    public ModelPoint Offset(double dx, double dy) => new(X + dx, Y + dy);

    /// <summary>
    /// Texto em cultura invariante: estes numeros podem ir para JSON e para
    /// comparacao entre maquinas (mesma razao de <see cref="ModelBounds"/>).
    /// </summary>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"({X:0.###}, {Y:0.###})");
}
