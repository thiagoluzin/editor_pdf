using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>
/// Junta os objetos de texto do modelo em <b>linhas visuais</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A granularidade do modelo nao e a granularidade da leitura.</b>
/// <see cref="TextObject"/> e um operador de content stream, e o produtor
/// escolhe essa granularidade: o Word quebra o titulo de
/// <c>real-02-word.pdf</c> em cinco objetos (um por troca de fonte) e o Chromium
/// emite <b>um objeto por glifo</b> — 31 objetos para o titulo e 219 no total de
/// <c>real-01-chromium.pdf</c>. Sem esta juncao o DOCX sairia com um paragrafo
/// por letra.
/// </para>
/// <para>
/// <b>A juncao e pela linha de base, nao pela caixa.</b> A caixa do AABB de um
/// hifen (<c>h=2,7</c>) ou de um espaco (<c>h=0</c>) tem altura completamente
/// diferente da do resto da linha, e agrupar por "caixas que se sobrepoem"
/// quebraria a linha ao meio. A linha de base vem de
/// <see cref="TextObject.TransformMatrix"/> aplicada a origem do espaco de
/// texto: e o ponto em que o produtor pos a pena, e ele coincide exatamente
/// entre os objetos da mesma linha (medido: <c>752,2</c> nos cinco objetos do
/// titulo do Word).
/// </para>
/// <para>
/// A exportação editável pode incluir a camada invisível de OCR das páginas
/// com imagens. O agrupamento dessas caixas admite pequenas variações de
/// altura entre palavras reconhecidas. Texto visível coincidente tem preferência.
/// </para>
/// </remarks>
internal static class LineBuilder
{
    /// <summary>Linhas visuais da pagina, de cima para baixo.</summary>
    public static IReadOnlyList<LayoutLine> Build(PageModel page, LayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);

        var visible = page.TextObjects.Where(t => !t.IsInvisible).ToList();
        var ordered = page.TextObjects
            .Where(t => t.CurrentText.Length > 0 && (!t.IsInvisible ||
                (options.UseOcrText && page.ImageObjects.Count > 0 && !visible.Any(v =>
                    v.CurrentText.Trim() == t.CurrentText.Trim() &&
                    v.BoundingBox.Left < t.BoundingBox.Right && v.BoundingBox.Right > t.BoundingBox.Left &&
                    v.BoundingBox.Bottom < t.BoundingBox.Top && v.BoundingBox.Top > t.BoundingBox.Bottom))))
            .Select(t => (Object: t, Baseline: Baseline(t)))
            .OrderByDescending(x => x.Baseline)
            .ThenBy(x => x.Object.BoundingBox.Left)
            .ToList();

        var lines = new List<LayoutLine>();

        foreach (var group in Group(ordered, options.BaselineTolerancePt))
        {
            lines.Add(Materialize(page.PageIndex, group, options));
        }

        return lines;
    }

    /// <summary>
    /// Linha de base do objeto, no espaco exibido da pagina.
    /// </summary>
    /// <remarks>
    /// <b>E a origem do espaco de texto, nao a base do AABB.</b>
    /// <see cref="TextObject.TransformMatrix"/> leva o espaco de texto ao espaco
    /// da pagina, e a origem <c>(0,0)</c> do espaco de texto e exatamente onde a
    /// pena estava — a linha de base. A base do AABB nao serve: num objeto que
    /// so tem um hifen ela fica 8 pt acima da base dos vizinhos, e a linha se
    /// parte.
    /// </remarks>
    public static double Baseline(TextObject text) =>
        text.TransformMatrix.Transform(0, 0).Y;

    private static IEnumerable<List<(TextObject Object, double Baseline)>> Group(
        List<(TextObject Object, double Baseline)> ordered,
        double tolerance)
    {
        var current = new List<(TextObject Object, double Baseline)>();

        foreach (var item in ordered)
        {
            // Compara com o PRIMEIRO objeto do grupo, e nao com o ultimo: com o
            // ultimo, uma sequencia de objetos que descem 0,5 pt cada arrastaria
            // a linha inteira para baixo da pagina. Medido: o agrupamento pelo
            // primeiro reproduz exatamente as 10 linhas de `real-02` e as 15 de
            // `real-01`.
            if (current.Count > 0 && SameBaseline(current[0], item, tolerance))
            {
                current.Add(item);
            }
            else
            {
                if (current.Count > 0)
                {
                    yield return current;
                }

                current = [item];
            }
        }

        if (current.Count > 0)
        {
            yield return current;
        }
    }

    private static bool SameBaseline((TextObject Object, double Baseline) first,
        (TextObject Object, double Baseline) next, double tolerance)
    {
        var distance = Math.Abs(first.Baseline - next.Baseline);
        if (distance <= tolerance) return true;
        if (!first.Object.IsInvisible || !next.Object.IsInvisible) return false;

        // OCR estimates the baseline separately for each box, including cells in the same row.
        var a = first.Object.BoundingBox;
        var b = next.Object.BoundingBox;
        var height = Math.Min(a.Height, b.Height);
        var overlap = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
        return height > 0 && distance <= height * 0.3 && overlap >= height * 0.65;
    }

    private static LayoutLine Materialize(
        int pageIndex,
        List<(TextObject Object, double Baseline)> group,
        LayoutOptions options)
    {
        var byX = group.OrderBy(g => g.Object.BoundingBox.Left).ToList();

        var spans = new List<LayoutSpan>();
        var sources = new List<string>();
        var box = ModelBounds.Empty;
        var confidence = 1.0;
        double? previousRight = null;
        string? previousText = null;
        LayoutTextStyle? previousStyle = null;

        foreach (var (text, _) in byX)
        {
            var style = TextStyleResolver.Resolve(text);
            var bounds = text.BoundingBox;

            if (previousRight is not null && NeedsSpace(previousText, text.CurrentText, previousRight.Value, bounds.Left, style, options))
            {
                spans.Add(new LayoutSpan(" ", previousStyle ?? style));
            }

            spans.Add(new LayoutSpan(text.CurrentText, style, text.Id, bounds));

            box = box.IsEmpty ? bounds : box.Union(bounds);
            confidence = Math.Min(confidence, text.Confidence);
            sources.Add(text.Id);

            previousRight = previousRight is null ? bounds.Right : Math.Max(previousRight.Value, bounds.Right);
            previousText = text.CurrentText;
            previousStyle = style;
        }

        var dominant = Dominant(spans);

        return new LayoutLine
        {
            PageIndex = pageIndex,
            BaselineY = group[0].Baseline,
            Box = box,
            Spans = spans,
            SourceIds = sources,
            Confidence = confidence,
            FontSizePt = dominant.FontSizePt,
            DominantStyle = dominant,
        };
    }

    /// <summary>
    /// O produtor separou dois objetos por uma distancia que, no papel, e um
    /// espaco em branco?
    /// </summary>
    /// <remarks>
    /// <b>So entra o espaco que ainda nao existe.</b> Se o objeto anterior ja
    /// termina em espaco (ou o seguinte comeca), a lacuna ja esta representada e
    /// inserir outro daria dois espacos no meio da frase. Medido em
    /// <c>real-02</c>: o titulo sai como <c>"Relatorio de exemplo "</c> +
    /// <c>"-"</c> + <c>" "</c> + <c>"Word real"</c> — o espaco do meio e um
    /// objeto proprio, e a regra tem de reconhece-lo em vez de somar mais um.
    /// </remarks>
    private static bool NeedsSpace(
        string? previousText,
        string currentText,
        double previousRight,
        double currentLeft,
        LayoutTextStyle style,
        LayoutOptions options)
    {
        if (previousText is null || previousText.Length == 0 || currentText.Length == 0)
        {
            return false;
        }

        if (char.IsWhiteSpace(previousText[^1]) || char.IsWhiteSpace(currentText[0]))
        {
            return false;
        }

        var gap = currentLeft - previousRight;
        return gap > options.SpaceGapFactor * style.FontSizePt;
    }

    /// <summary>
    /// Estilo dominante da linha: o do trecho que ocupa mais caracteres.
    /// </summary>
    /// <remarks>
    /// Por <b>caracteres</b>, e nao por numero de objetos: o Chromium emite um
    /// objeto por glifo, entao contar objetos daria o mesmo peso a uma letra e a
    /// uma palavra inteira. Espacos sinteticos ficam de fora — eles nao existem
    /// no arquivo.
    /// </remarks>
    private static LayoutTextStyle Dominant(List<LayoutSpan> spans)
    {
        LayoutTextStyle? best = null;
        var bestLength = -1;

        foreach (var span in spans)
        {
            if (span.SourceId is null)
            {
                continue;
            }

            if (span.Text.Length > bestLength)
            {
                bestLength = span.Text.Length;
                best = span.Style;
            }
        }

        return best ?? spans.FirstOrDefault()?.Style ?? LayoutTextStyle.Fallback;
    }
}
