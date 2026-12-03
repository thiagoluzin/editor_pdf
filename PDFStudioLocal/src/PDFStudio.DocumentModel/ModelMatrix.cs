using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Matriz afim 2D na convencao do PDF (vetor-linha): <c>[x y 1] * M</c>.
/// </summary>
/// <remarks>
/// <para>
/// Os nomes dos campos sao os da especificacao (ISO 32000-1 §8.3.3):
/// <c>[A B 0 ; C D 0 ; E F 1]</c>. Portanto
/// <c>x' = A*x + C*y + E</c> e <c>y' = B*x + D*y + F</c>.
/// </para>
/// <para>
/// <see cref="Multiply"/> segue a ordem "aplica <c>this</c> primeiro, depois
/// <c>other</c>", que e a mesma leitura do operador <c>cm</c> na especificacao
/// (<c>CTM_nova = M_cm x CTM</c>). Escrever isso errado desloca todo texto
/// dentro de Form XObject — foi a armadilha nº 1 da S07.
/// </para>
/// </remarks>
public readonly record struct ModelMatrix(double A, double B, double C, double D, double E, double F)
{
    public static ModelMatrix Identity => new(1, 0, 0, 1, 0, 0);

    public static ModelMatrix FromValues(double a, double b, double c, double d, double e, double f) =>
        new(a, b, c, d, e, f);

    public static ModelMatrix Translation(double tx, double ty) => new(1, 0, 0, 1, tx, ty);

    public static ModelMatrix DisplayToPage(ModelBounds cropBox, int rotation) => rotation switch
    {
        90 => new(0, 1, -1, 0, cropBox.Right, cropBox.Bottom),
        180 => new(-1, 0, 0, -1, cropBox.Right, cropBox.Top),
        270 => new(0, -1, 1, 0, cropBox.Left, cropBox.Top),
        _ => Translation(cropBox.Left, cropBox.Bottom)
    };

    public static ModelMatrix Scaling(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);

    /// <summary>Rotacao em radianos, sentido anti-horario.</summary>
    public static ModelMatrix Rotation(double radians)
    {
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        return new ModelMatrix(cos, sin, -sin, cos, 0, 0);
    }

    public bool IsIdentity =>
        A == 1 && B == 0 && C == 0 && D == 1 && E == 0 && F == 0;

    /// <summary>Composicao: <c>this</c> aplicada primeiro, depois <c>other</c>.</summary>
    public ModelMatrix Multiply(ModelMatrix other) => new(
        (A * other.A) + (B * other.C),
        (A * other.B) + (B * other.D),
        (C * other.A) + (D * other.C),
        (C * other.B) + (D * other.D),
        (E * other.A) + (F * other.C) + other.E,
        (E * other.B) + (F * other.D) + other.F);

    public (double X, double Y) Transform(double x, double y) =>
        ((A * x) + (C * y) + E, (B * x) + (D * y) + F);

    /// <summary>
    /// Transforma o retangulo pelos quatro cantos (nao basta transformar duas
    /// quinas: com rotacao/espelhamento o resultado deixaria de ser o envelope).
    /// </summary>
    public ModelBounds TransformBounds(ModelBounds bounds)
    {
        if (bounds.IsEmpty)
        {
            return ModelBounds.Empty;
        }

        var (x0, y0) = Transform(bounds.Left, bounds.Bottom);
        var (x1, y1) = Transform(bounds.Right, bounds.Bottom);
        var (x2, y2) = Transform(bounds.Left, bounds.Top);
        var (x3, y3) = Transform(bounds.Right, bounds.Top);

        return ModelBounds.FromEdges(
            Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)),
            Math.Min(Math.Min(y0, y1), Math.Min(y2, y3)),
            Math.Max(Math.Max(x0, x1), Math.Max(x2, x3)),
            Math.Max(Math.Max(y0, y1), Math.Max(y2, y3)));
    }

    /// <summary>Escala media dos eixos: util para saber se a matriz gira/espelha.</summary>
    public double ScaleMagnitude => Math.Sqrt(Math.Abs((A * D) - (B * C)));

    /// <summary>
    /// Inverte a matriz. Falso quando ela e degenerada (determinante nulo).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>S14b.</b> Posicionar uma imagem em coordenadas de pagina exige passar
    /// pela inversa da CTM: os operandos do <c>cm</c> vivem no espaco da CTM, nao
    /// no da pagina. Sem a inversa, mover a imagem a deslocaria pelo valor errado
    /// — e com uma CTM que escala, pelo valor errado <i>vezes a escala</i>.
    /// </para>
    /// <para>
    /// <b>O determinante e comparado com uma tolerancia, nao com zero.</b> Uma
    /// matriz quase degenerada nao da <c>NaN</c>: da numeros enormes, e o <c>cm</c>
    /// gravado com eles manda a imagem para fora da pagina sem nenhum erro de
    /// sintaxe. Recusar perto do zero e o que mantem a recusa honesta.
    /// </para>
    /// </remarks>
    public bool TryInvert(out ModelMatrix inverse)
    {
        var determinant = (A * D) - (B * C);
        if (Math.Abs(determinant) < 1e-12 || double.IsNaN(determinant) || double.IsInfinity(determinant))
        {
            inverse = Identity;
            return false;
        }

        var inv = 1.0 / determinant;
        inverse = new ModelMatrix(
            D * inv,
            -B * inv,
            -C * inv,
            A * inv,
            ((C * F) - (D * E)) * inv,
            ((B * E) - (A * F)) * inv);
        return true;
    }

    /// <summary>
    /// Matriz que leva o quadrado unitario a uma caixa: <c>(0,0) -&gt; canto
    /// inferior-esquerdo</c> e <c>(1,1) -&gt; canto superior-direito</c>.
    /// </summary>
    /// <remarks>
    /// Uma imagem XObject e desenhada no quadrado unitario — o <c>cm</c> que a
    /// precede e o que a estica para o tamanho impresso. Esta e a forma da
    /// matriz de destino ao mover/redimensionar.
    /// </remarks>
    public static ModelMatrix FromBounds(ModelBounds bounds) =>
        new(bounds.Width, 0, 0, bounds.Height, bounds.Left, bounds.Bottom);

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"[{A:0.####} {B:0.####} {C:0.####} {D:0.####} {E:0.####} {F:0.####}]");
}
