using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Decide qual <see cref="TextObject"/> esta sob um ponto da tela, e traduz o
/// quadrilatero do objeto para pixels de dispositivo.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 1 da S09 (nenhuma formula de coordenada fora de
/// <see cref="PageGeometry"/>).</b> Este tipo nao calcula zoom nem rotacao: ele
/// so chama <see cref="PageGeometry"/>. O controle WPF recebe os cantos <b>ja</b>
/// em pixels e nao conhece rotacao nenhuma.
/// </para>
/// <para>
/// <b>Por que a rotacao vai em zero.</b> O <see cref="TextObject"/> ja esta no
/// espaco <b>exibido</b> da pagina (rotacao aplicada) — e o mesmo espaco do
/// bitmap que o PDFium entrega. Entao a geometria se monta sobre o tamanho
/// exibido (<see cref="PageModel.WidthPt"/>) com <c>rotation: 0</c>. Passar
/// <see cref="PageModel.Rotation"/> aqui giraria <b>duas vezes</b> e o overlay
/// sairia espelhado. Ha teste medindo tinta no corpus inteiro que pega isso.
/// </para>
/// </remarks>
public static class TextObjectHitTester
{
    /// <summary>
    /// Geometria para consumir objetos de texto sobre o bitmap renderizado.
    /// </summary>
    public static PageGeometry DisplayGeometry(PageModel page, double scale)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new PageGeometry(page.WidthPt, page.HeightPt, rotation: 0, scale);
    }

    /// <summary>Convert a click on a rendered MediaBox to the PDF coordinates used by annotations.</summary>
    public static PdfPoint MediaPoint(PageModel page, double xFraction, double yFraction)
    {
        var media = page.MediaBox;
        var point = FromDisplayFraction(new(media.Width, media.Height), page.Rotation, xFraction, yFraction);
        return new PdfPoint(media.Left + point.X, media.Bottom + point.Y);
    }

    public static PdfPoint FromDisplayFraction(PdfSize size, int rotation, double xFraction, double yFraction)
    {
        var geometry = new PageGeometry(size.Width, size.Height, rotation, 1);
        return geometry.ToPoints(xFraction * geometry.PixelWidth, yFraction * geometry.PixelHeight);
    }

    /// <summary>
    /// Objeto sob o ponto informado, em <b>pixels de dispositivo</b>, ou
    /// <c>null</c> quando o ponto cai no vazio.
    /// </summary>
    /// <remarks>
    /// <para>
    /// O teste e <b>ponto-dentro-do-quadrilatero</b>, nunca ponto-dentro-do-AABB
    /// (armadilha nº 2). Em <c>hard-16</c> o AABB do bloco em diagonal tem 4,29x a
    /// area do quadrilatero e cobre o bloco vizinho inteiro.
    /// </para>
    /// <para>
    /// Havendo mais de um objeto sob o ponto, vence o <b>ultimo desenhado</b>:
    /// a lista esta em ordem de content stream, e o ultimo pintado e o que o
    /// usuario ve por cima.
    /// </para>
    /// </remarks>
    public static TextObject? HitTest(PageModel page, PageGeometry geometry, double xPx, double yPx,
        IReadOnlyDictionary<TextObject,ModelQuad[]>? written = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        var point = geometry.ToPoints(xPx, yPx);

        for (var i = page.InsertedTextObjects.Count - 1; i >= 0; i--)
        {
            var inserted = page.InsertedTextObjects[i];
            if (inserted.IsDeleted) continue;
            if (inserted.Quad.Contains(point.X, point.Y)
                || (inserted.Quad.IsDegenerate && inserted.BoundingBox.Contains(point.X, point.Y)))
            {
                return inserted;
            }
        }

        for (var i = page.TextObjects.Count - 1; i >= 0; i--)
        {
            var text = page.TextObjects[i];
            if (text.IsDeleted) continue;
            if (written != null && written.TryGetValue(text,out var quads)
                ? quads.Any(q => q.Contains(point.X,point.Y)) : text.Quad.Contains(point.X, point.Y))
            {
                return text;
            }
        }

        return null;
    }

    /// <summary>
    /// Os quatro cantos do quadrilatero em pixels de dispositivo, na mesma ordem
    /// de <see cref="ModelQuad"/>.
    /// </summary>
    /// <remarks>
    /// Devolve <see cref="PdfPoint"/> porque o overlay desenha em espaco de
    /// dispositivo (Y para baixo). E o unico caminho de conversao permitido.
    /// </remarks>
    public static PdfPoint[] DeviceCorners(PageGeometry geometry, ModelQuad quad) =>
    [
        geometry.ToPixels(quad.P0.X, quad.P0.Y),
        geometry.ToPixels(quad.P1.X, quad.P1.Y),
        geometry.ToPixels(quad.P2.X, quad.P2.Y),
        geometry.ToPixels(quad.P3.X, quad.P3.Y),
    ];

    /// <summary>
    /// Ordem de leitura dos objetos da pagina: topo para base, esquerda para
    /// direita.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 4.</b> A ordem do content stream nao e a de leitura: em
    /// <c>hard-10</c> o texto dentro do Form XObject e desenhado <b>antes</b> do
    /// texto da pagina, mas aparece em outro lugar da folha. Navegar com
    /// <c>Tab</c> na ordem do stream daria saltos visiveis.
    /// </para>
    /// <para>
    /// <b>Espaco da ordenacao.</b> A ordem e calculada sobre
    /// <see cref="TextObject.BoundingBox"/>, que ja esta no espaco <b>exibido</b>
    /// — ou seja, com <c>/Rotate</c> aplicado. E o espaco em que o usuario le a
    /// pagina, entao e o que faz o <c>Tab</c> andar "para baixo" na tela. (A
    /// alternativa, ordenar no espaco sem rotacao, daria a ordem de autoria do
    /// arquivo, que numa pagina girada nao corresponde ao que se ve.) Em pagina
    /// sem rotacao as duas coincidem.
    /// </para>
    /// <para>
    /// Dois blocos cujo topo difere menos que <see cref="LineTolerancePt"/> sao
    /// considerados a mesma linha visual e ordenados por X.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<TextObject> ReadingOrder(PageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var ordered = page.TextObjects.Concat(page.InsertedTextObjects)
            .Where(t => !t.IsDeleted)
            .OrderByDescending(t => t.BoundingBox.Top)
            .ThenBy(t => t.BoundingBox.Left)
            .ToList();

        var result = new List<TextObject>(ordered.Count);
        var line = new List<TextObject>();
        var lineTop = 0.0;

        void Flush()
        {
            if (line.Count == 0)
            {
                return;
            }

            line.Sort((a, b) => a.BoundingBox.Left.CompareTo(b.BoundingBox.Left));
            result.AddRange(line);
            line.Clear();
        }

        foreach (var text in ordered)
        {
            if (line.Count > 0 && Math.Abs(lineTop - text.BoundingBox.Top) > LineTolerancePt)
            {
                Flush();
            }

            if (line.Count == 0)
            {
                lineTop = text.BoundingBox.Top;
            }

            line.Add(text);
        }

        Flush();
        return result;
    }

    /// <summary>
    /// Diferenca maxima de topo (em pontos) para dois blocos contarem como a
    /// mesma linha visual.
    /// </summary>
    private const double LineTolerancePt = 4.0;
}
