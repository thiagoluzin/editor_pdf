using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Quadrilatero convexo — tipicamente o retangulo <b>orientado</b> de um bloco de
/// texto — no espaco exibido da pagina (pontos PDF, Y para cima).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que nao basta o <see cref="ModelBounds"/>.</b> A caixa guardada em
/// <see cref="TextObject.BoundingBox"/> e o AABB do texto: e o que se desenha,
/// mas <b>nao</b> serve para decidir que objeto esta sob o cursor. Medido em
/// <c>hard-16-texto-diagonal.pdf</c> (texto a 30 graus): a area do AABB e
/// <b>4,29x</b> a do quadrilatero real (19074,5 pt² contra 4445,2 pt²) — o AABB
/// de um bloco cobre o bloco vizinho inteiro. Clicar ali com hit-test por AABB
/// seleciona o objeto errado.
/// </para>
/// <para>
/// <b>Ordem dos cantos.</b> Os quatro pontos vem em ordem de contorno (P0-&gt;P1
/// -&gt;P2-&gt;P3), podendo estar em sentido horario ou anti-horario — os dois
/// aparecem, dependendo da rotacao. <see cref="Contains"/> nao depende do
/// sentido.
/// </para>
/// </remarks>
public readonly record struct ModelQuad(ModelPoint P0, ModelPoint P1, ModelPoint P2, ModelPoint P3)
{
    /// <summary>Quadrado degenerado (os quatro cantos na origem).</summary>
    public static ModelQuad Empty => new(ModelPoint.Origin, ModelPoint.Origin, ModelPoint.Origin, ModelPoint.Origin);

    /// <summary>Abaixo disso (em pt²) o quadrilatero nao tem area util.</summary>
    public const double DegenerateAreaEpsilon = 1e-6;

    /// <summary>Area pelo metodo do cadarco.</summary>
    public double Area
    {
        get
        {
            var sum = (P0.X * P1.Y) - (P1.X * P0.Y)
                    + (P1.X * P2.Y) - (P2.X * P1.Y)
                    + (P2.X * P3.Y) - (P3.X * P2.Y)
                    + (P3.X * P0.Y) - (P0.X * P3.Y);
            return Math.Abs(sum) / 2.0;
        }
    }

    /// <summary>
    /// Verdadeiro quando nao ha area util. Um quadrilatero degenerado nao
    /// seleciona nada: sem esta guarda, <see cref="Contains"/> devolveria
    /// <c>true</c> para qualquer ponto (todos os testes de lado empatam).
    /// </summary>
    public bool IsDegenerate => Area <= DegenerateAreaEpsilon;

    /// <summary>Menor retangulo alinhado aos eixos que contem os quatro cantos.</summary>
    public ModelBounds Bounds
    {
        get
        {
            var left = Math.Min(Math.Min(P0.X, P1.X), Math.Min(P2.X, P3.X));
            var right = Math.Max(Math.Max(P0.X, P1.X), Math.Max(P2.X, P3.X));
            var bottom = Math.Min(Math.Min(P0.Y, P1.Y), Math.Min(P2.Y, P3.Y));
            var top = Math.Max(Math.Max(P0.Y, P1.Y), Math.Max(P2.Y, P3.Y));
            return ModelBounds.FromEdges(left, bottom, right, top);
        }
    }

    /// <summary>
    /// Teste ponto-dentro-do-quadrilatero (nao do AABB). Usa o sinal do produto
    /// vetorial contra cada aresta: num quadrilatero convexo, um ponto interno
    /// fica sempre do mesmo lado de todas elas.
    /// </summary>
    /// <remarks>
    /// A borda conta como dentro: o produto vetorial exatamente zero (ponto sobre
    /// a aresta) nao define lado e e ignorado, em vez de reprovar o clique.
    /// </remarks>
    public bool Contains(double x, double y)
    {
        if (IsDegenerate)
        {
            return false;
        }

        var sign = 0;
        return Side(P0, P1, x, y, ref sign)
            && Side(P1, P2, x, y, ref sign)
            && Side(P2, P3, x, y, ref sign)
            && Side(P3, P0, x, y, ref sign);
    }

    /// <summary>Retangulo alinhado aos eixos, em ordem de contorno.</summary>
    public static ModelQuad FromBounds(ModelBounds bounds) => new(
        new ModelPoint(bounds.Left, bounds.Bottom),
        new ModelPoint(bounds.Right, bounds.Bottom),
        new ModelPoint(bounds.Right, bounds.Top),
        new ModelPoint(bounds.Left, bounds.Top));

    /// <summary>
    /// Retangulo alinhado aos eixos <b>comecando pelo canto de cima-esquerda</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>E a ordem em que o overlay desenha os quadrilateros e as alcas</b> —
    /// P0 topo-esquerda, P1 topo-direita, P2 base-direita, P3 base-esquerda. O
    /// hit-test de imagem monta o quadrilatero da imagem nao ajustada pela
    /// matriz (mesma ordem), entao as duas origens do mesmo quadrilatero tem de
    /// concordar.
    /// </para>
    /// <para>
    /// <b><see cref="FromBounds"/> NAO serve para isso.</b> Ela comeca na
    /// base-esquerda (ordem de contorno generica), e trocar uma pela outra
    /// desloca os quatro nomes de alca em uma posicao — pegar a alca de cima
    /// redimensionaria pela de baixo, sem erro nenhum aparecendo. Ha teste
    /// medindo as duas ordens.
    /// </para>
    /// </remarks>
    public static ModelQuad FromBoundsTopLeft(ModelBounds bounds) => new(
        new ModelPoint(bounds.Left, bounds.Top),
        new ModelPoint(bounds.Right, bounds.Top),
        new ModelPoint(bounds.Right, bounds.Bottom),
        new ModelPoint(bounds.Left, bounds.Bottom));

    private static bool Side(ModelPoint a, ModelPoint b, double x, double y, ref int sign)
    {
        var cross = ((b.X - a.X) * (y - a.Y)) - ((b.Y - a.Y) * (x - a.X));
        if (Math.Abs(cross) <= 1e-9)
        {
            return true;
        }

        var current = cross > 0 ? 1 : -1;
        if (sign == 0)
        {
            sign = current;
            return true;
        }

        return sign == current;
    }

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"[{P0} {P1} {P2} {P3}]");
}
