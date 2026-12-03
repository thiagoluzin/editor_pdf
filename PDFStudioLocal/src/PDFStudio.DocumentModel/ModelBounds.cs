using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Retangulo em <b>pontos PDF nativos</b>: origem no canto inferior-esquerdo,
/// eixo Y para cima.
/// </summary>
/// <remarks>
/// <para>
/// Por que existe um retangulo proprio aqui, se <c>PDFStudio.Core.Pdf.PdfRect</c>
/// ja faz retangulo: aquele vive em Core, e Core <b>referencia</b> este projeto
/// (Core -&gt; DocumentModel). Este projeto tem que continuar sem dependencia
/// externa (ver o comentario do csproj), entao nao pode usar o tipo de Core.
/// </para>
/// <para>
/// As convencoes tambem sao diferentes de proposito e isso esta documentado
/// para nao virar bug: <c>PdfRect</c> e (X, Y, Width, Height) com <b>Y para
/// baixo</b> (espaco de dispositivo/bitmap); <c>ModelBounds</c> e (Left, Bottom,
/// Width, Height) com <b>Y para cima</b> (espaco PDF). Unificar os dois e
/// assunto da S08/S09 — registrado em <c>SESSOES/PENDENCIAS.md</c>.
/// </para>
/// </remarks>
public readonly record struct ModelBounds(double Left, double Bottom, double Width, double Height)
{
    public ModelBounds WithHeightFromTop(double height) => this with { Bottom = Top - height, Height = height };
    /// <summary>Retangulo degenerado (sem area).</summary>
    public static ModelBounds Empty => new(0, 0, 0, 0);

    public double Right => Left + Width;

    public double Top => Bottom + Height;

    public double CenterX => Left + (Width / 2);

    public double CenterY => Bottom + (Height / 2);

    /// <summary>Verdadeiro quando nao ha area (largura ou altura nao positiva).</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Monta o retangulo a partir de duas quinas, em qualquer ordem.</summary>
    public static ModelBounds FromEdges(double x0, double y0, double x1, double y1) =>
        new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));

    /// <summary>Menor retangulo que contem todos os pontos informados.</summary>
    public static ModelBounds FromPoints(IEnumerable<(double X, double Y)> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        var left = double.MaxValue;
        var bottom = double.MaxValue;
        var right = double.MinValue;
        var top = double.MinValue;
        var any = false;

        foreach (var (x, y) in points)
        {
            any = true;
            left = Math.Min(left, x);
            bottom = Math.Min(bottom, y);
            right = Math.Max(right, x);
            top = Math.Max(top, y);
        }

        return any ? FromEdges(left, bottom, right, top) : Empty;
    }

    /// <summary>
    /// Uniao com outro retangulo. Retangulo vazio e neutro (nao "puxa" a uniao
    /// para a origem) — e o que permite somar caixas de letras em sequencia.
    /// </summary>
    public ModelBounds Union(ModelBounds other)
    {
        if (other.IsEmpty)
        {
            return IsEmpty ? Empty : this;
        }

        if (IsEmpty)
        {
            return other;
        }

        return FromEdges(
            Math.Min(Left, other.Left),
            Math.Min(Bottom, other.Bottom),
            Math.Max(Right, other.Right),
            Math.Max(Top, other.Top));
    }

    public ModelBounds Offset(double dx, double dy) => new(Left + dx, Bottom + dy, Width, Height);

    public ModelBounds VisibleCrop(ModelBounds? crop)
    {
        if (crop is not { IsEmpty: false } box) return this;
        if (IsEmpty) return box;
        double left = Math.Max(Left, box.Left), bottom = Math.Max(Bottom, box.Bottom);
        double right = Math.Min(Right, box.Right), top = Math.Min(Top, box.Top);
        return left < right && bottom < top ? FromEdges(left, bottom, right, top) : this;
    }

    public ModelBounds Scale(double factor) => new(Left * factor, Bottom * factor, Width * factor, Height * factor);

    public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Bottom && y <= Top;

    public bool IntersectsWith(ModelBounds other) =>
        Left < other.Right && Right > other.Left && Bottom < other.Top && Top > other.Bottom;

    /// <summary>
    /// Texto sempre em cultura invariante: estes numeros vao para JSON e para
    /// golden files, e um separador decimal dependente de cultura quebraria a
    /// comparacao entre maquinas.
    /// </summary>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"({Left:0.###}, {Bottom:0.###}) {Width:0.###}x{Height:0.###}");
}
