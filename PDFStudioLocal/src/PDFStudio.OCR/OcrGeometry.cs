using OpenCvSharp;

namespace PDFStudio.OCR;

/// <summary>
/// Geometria do pos-processamento do DBNet: a parte que transforma o mapa de
/// probabilidade em retangulos de linha.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que existe separado.</b> Todo o algoritmo do detector (limiares,
/// contornos, expansao) e geometrico e deterministico: nao depende de rede
/// nenhuma. Isolado aqui, ele e testavel com quadrilateros fabricados, e o
/// teste prova o algoritmo <b>sem</b> carregar modelo nenhum — o que importa
/// porque o defeito tipico desta etapa (caixa deslocada, caixa do tamanho
/// errado) e silencioso.
/// </para>
/// <para>
/// <b>Referencia.</b> Os passos reproduzem o <c>DBPostProcess</c> do RapidOCR,
/// que por sua vez vem do PaddleOCR. Os nomes dos metodos acompanham os da
/// referencia para a conferencia ser possivel.
/// </para>
/// </remarks>
public static class OcrGeometry
{
    /// <summary>Area pelo metodo do cadarco (sempre positiva).</summary>
    public static double Area(IReadOnlyList<Point2f> poly)
    {
        ArgumentNullException.ThrowIfNull(poly);
        double soma = 0;
        for (var i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            soma += (a.X * b.Y) - (b.X * a.Y);
        }

        return Math.Abs(soma) / 2.0;
    }

    /// <summary>Perimetro do poligono fechado.</summary>
    public static double Perimeter(IReadOnlyList<Point2f> poly)
    {
        ArgumentNullException.ThrowIfNull(poly);
        if (poly.Count < 2)
        {
            return 0;
        }

        double soma = 0;
        for (var i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            soma += Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
        }

        return soma;
    }

    /// <summary>
    /// O <c>get_mini_boxes</c> da referencia: menor retangulo orientado do
    /// contorno, com os cantos reordenados para a convencao do PaddleOCR.
    /// </summary>
    /// <param name="contour">Contorno do OpenCV.</param>
    /// <param name="sside">O menor lado do retangulo (usado como filtro de tamanho).</param>
    /// <returns>Os quatro cantos na ordem [superior-esquerdo, superior-direito, inferior-direito, inferior-esquerdo].</returns>
    /// <remarks>
    /// <b>Por que reordenar e nao usar <c>boxPoints</c> direto.</b> O OpenCV
    /// devolve os cantos em ordem que depende do angulo; o PaddleOCR exige a
    /// ordem [SE, SD, ID, IE] para o <c>unclip</c> e para o recorte da linha
    /// sairem na orientacao certa. A reordenacao e feita sobre os pontos ja
    /// ordenados por X, comparando o Y dos dois pares.
    /// </remarks>
    public static Point2f[] MiniBoxes(IEnumerable<Point> contour, out double sside)
    {
        ArgumentNullException.ThrowIfNull(contour);
        var pontos = contour.ToArray();
        if (pontos.Length == 0)
        {
            throw new ArgumentException("Contorno vazio.", nameof(contour));
        }

        var rect = Cv2.MinAreaRect(pontos.Select(p => new Point2f(p.X, p.Y)));
        sside = Math.Min(rect.Size.Width, rect.Size.Height);

        var ordenados = rect.Points().OrderBy(p => p.X).ToArray();
        if (ordenados.Length != 4)
        {
            throw new InvalidOperationException($"minAreaRect devolveu {ordenados.Length} cantos.");
        }

        var i1 = 0;
        var i4 = 1;
        if (ordenados[1].Y <= ordenados[0].Y)
        {
            i1 = 1;
            i4 = 0;
        }

        var i2 = 2;
        var i3 = 3;
        if (ordenados[3].Y <= ordenados[2].Y)
        {
            i2 = 3;
            i3 = 2;
        }

        return [ordenados[i1], ordenados[i2], ordenados[i3], ordenados[i4]];
    }

    /// <summary>
    /// Expande o retangulo orientado de volta ao tamanho do texto
    /// (<c>unclip</c> da referencia).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O DBNet encolhe de proposito.</b> Ele e treinado para produzir uma
    /// regiao <b>menor</b> que o texto, e assim separa duas linhas que se
    /// tocam. Sem desfazer isso, as caixas ficam dentro das letras e a linha
    /// reconhecida sai cortada.
    /// </para>
    /// <para>
    /// <b>Por que nao usar offsets de poligono com juncao redonda.</b> A
    /// referencia usa o <c>pyclipper</c> com <c>JT_ROUND</c>. Para um
    /// <b>retangulo</b> — e a entrada aqui e sempre o retangulo do
    /// <c>minAreaRect</c> — a soma de Minkowski com um disco de raio
    /// <c>d</c> e exatamente o retangulo arredondado de semilados
    /// <c>(a+d, b+d)</c>, cujo menor retangulo envolvente e o proprio retangulo
    /// <c>(a+d, b+d)</c>. Ou seja: expandir <c>d</c> de cada lado e <b>igual</b>
    /// ao resultado do clipper, sem amostrar arco nenhum.
    /// </para>
    /// <para>
    /// A distancia e <c>area * ratio / perimetro</c>, como na referencia.
    /// </para>
    /// </remarks>
    public static Point2f[] Unclip(IReadOnlyList<Point2f> box, double ratio)
    {
        ArgumentNullException.ThrowIfNull(box);
        if (box.Count < 3)
        {
            throw new ArgumentException("O quadrilatero precisa de pelo menos 3 pontos.", nameof(box));
        }

        var area = Area(box);
        var perimetro = Perimeter(box);
        if (perimetro <= 0 || area <= 0)
        {
            return box.ToArray();
        }

        var distancia = (area * ratio) / perimetro;
        var rect = Cv2.MinAreaRect(box);
        var maior = new RotatedRect(
            rect.Center,
            new Size2f((float)(rect.Size.Width + (2 * distancia)), (float)(rect.Size.Height + (2 * distancia))),
            rect.Angle);
        return maior.Points();
    }

    /// <summary>
    /// Reordena quatro cantos para [superior-esquerdo, superior-direito,
    /// inferior-direito, inferior-esquerdo].
    /// </summary>
    /// <remarks>
    /// E o <c>order_points_clockwise</c> do imutils, usado pela referencia:
    /// ordena por X, separa os dois da esquerda dos dois da direita e ordena
    /// cada par por Y. Sem isso a caixa sai "torta" (com diagonais trocadas) e
    /// o recorte da linha vem virado.
    /// </remarks>
    public static Point2f[] OrderClockwise(IReadOnlyList<Point2f> pts)
    {
        ArgumentNullException.ThrowIfNull(pts);
        if (pts.Count != 4)
        {
            throw new ArgumentException("Sao necessarios exatamente 4 pontos.", nameof(pts));
        }

        var porX = pts.OrderBy(p => p.X).ToArray();
        var esquerda = porX.Take(2).OrderBy(p => p.Y).ToArray();
        var direita = porX.Skip(2).OrderBy(p => p.Y).ToArray();
        return [esquerda[0], direita[0], direita[1], esquerda[1]];
    }

    /// <summary>
    /// Confianca media da caixa: a media do mapa de probabilidade <b>dentro</b>
    /// do poligono (<c>box_score_fast</c> da referencia).
    /// </summary>
    /// <remarks>
    /// A media tem de ser sobre a <b>area coberta pelo poligono</b>, nao sobre
    /// o AABB: numa caixa inclinada o AABB inclui faixas de fundo e a nota cai,
    /// derrubando caixas legitimas abaixo do limiar.
    /// </remarks>
    public static double BoxScore(Mat probability, IReadOnlyList<Point2f> box)
    {
        ArgumentNullException.ThrowIfNull(probability);
        ArgumentNullException.ThrowIfNull(box);
        if (probability.Empty())
        {
            return 0;
        }

        var h = probability.Rows;
        var w = probability.Cols;

        var xmin = (int)Math.Clamp(Math.Floor(box.Min(p => p.X)), 0, w - 1);
        var xmax = (int)Math.Clamp(Math.Ceiling(box.Max(p => p.X)), 0, w - 1);
        var ymin = (int)Math.Clamp(Math.Floor(box.Min(p => p.Y)), 0, h - 1);
        var ymax = (int)Math.Clamp(Math.Ceiling(box.Max(p => p.Y)), 0, h - 1);
        if (xmax < xmin || ymax < ymin)
        {
            return 0;
        }

        var deslocados = box.Select(p => new Point((int)Math.Round(p.X - xmin), (int)Math.Round(p.Y - ymin))).ToArray();

        using var mascara = new Mat(ymax - ymin + 1, xmax - xmin + 1, MatType.CV_8UC1, Scalar.All(0));
        Cv2.FillPoly(mascara, [deslocados], Scalar.All(1));

        using var recorte = new Mat(probability, new Rect(xmin, ymin, xmax - xmin + 1, ymax - ymin + 1));
        return Cv2.Mean(recorte, mascara).Val0;
    }
}
