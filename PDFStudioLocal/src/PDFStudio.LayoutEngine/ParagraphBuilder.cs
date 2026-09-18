using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>
/// Agrupa linhas em paragrafos e reconhece titulos.
/// </summary>
/// <remarks>
/// <para>
/// <b>O sinal principal de "o paragrafo continua" e a linha ter sido
/// <i>quebrada</i>, nao o texto dela.</b> Quem quebra uma linha e a largura da
/// coluna: a linha que chega perto da borda direita so parou ali porque nao
/// cabia mais nada. A linha que termina longe da borda parou porque o autor
/// quis — e essa e a ultima do paragrafo.
/// </para>
/// <para>
/// <b>A pontuacao final e sinal de <i>continuacao</i>, nunca de quebra.</b> A
/// regra classica ("terminou em ponto, entao acabou o paragrafo") quebra texto
/// justificado, onde a frase termina exatamente na margem e a linha seguinte
/// continua o mesmo paragrafo. Aqui a virgula, o ponto e virgula e o hifen no
/// fim da linha <i>mantem</i> o paragrafo unido; o ponto final nao tem o poder
/// de separa-lo.
/// </para>
/// <para>
/// <b>Estilo diferente quebra o paragrafo.</b> Negrito, italico, corpo ou cor
/// distintos sao outro paragrafo para quem le — e o caso do titulo seguido do
/// corpo, que mesmo sem espaco extra seria separado.
/// </para>
/// </remarks>
internal static class ParagraphBuilder
{
    /// <summary>Monta os blocos de uma coluna, na ordem de leitura.</summary>
    /// <param name="pageIndex">Pagina dos itens.</param>
    /// <param name="items">Itens da coluna, ja ordenados de cima para baixo.</param>
    /// <param name="options">Limiares.</param>
    public static IReadOnlyList<LayoutBlock> Build(
        int pageIndex,
        IReadOnlyList<PageItem> items,
        LayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);

        var lines = items.Where(i => i.Line is not null).Select(i => i.Line!).ToList();
        var body = HeadingDetector.BodyFontSize(lines);
        var levels = HeadingDetector.Levels(lines, body, options);
        var bodyLeft = BodyLeftEdge(lines);
        var bodyRight = BodyRightEdge(lines);

        var blocks = new List<LayoutBlock>();
        var pending = new List<LayoutLine>();

        void Flush()
        {
            if (pending.Count == 0)
            {
                return;
            }

            blocks.Add(BuildParagraph(pageIndex, pending, options));
            pending.Clear();
        }

        foreach (var item in items)
        {
            if (item.Table is not null)
            {
                Flush();
                blocks.Add(new LayoutBlock
                {
                    Kind = LayoutBlockKind.Table,
                    PageIndex = pageIndex,
                    Box = Box(item.Table),
                    Table = item.Table.Table,
                    Confidence = item.Table.Lines.Count == 0 ? 1 : item.Table.Lines.Min(l => l.Confidence),
                });

                continue;
            }

            if (item.Image is not null)
            {
                Flush();
                blocks.Add(new LayoutBlock
                {
                    Kind = LayoutBlockKind.Image,
                    PageIndex = pageIndex,
                    Box = ModelBounds.FromEdges(
                        item.Image.Source.CurrentBounds.Left,
                        item.Image.Source.CurrentBounds.Bottom,
                        item.Image.Source.CurrentBounds.Right,
                        item.Image.Source.CurrentBounds.Top),
                    Image = item.Image,
                    Caption = item.Caption,
                    Confidence = 1,
                });

                continue;
            }

            var line = item.Line!;
            if (line.IsBlank)
            {
                // Linha em branco e separador explicito: quebra o paragrafo e
                // nao vira bloco.
                Flush();
                continue;
            }

            if (HeadingDetector.IsHeading(line, body, options))
            {
                Flush();
                blocks.Add(new LayoutBlock
                {
                    Kind = LayoutBlockKind.Heading,
                    PageIndex = pageIndex,
                    Box = line.Box,
                    Spans = Trimmed(line.Spans),
                    NestingLevel = levels.TryGetValue(Math.Round(line.FontSizePt, 2), out var level) ? level : 1,
                    Confidence = line.Confidence,
                    Alignment = Alignment([line], options),
                });

                continue;
            }

            if (pending.Count > 0 && !Continues(pending[^1], line, bodyLeft, bodyRight, options))
            {
                Flush();
            }

            pending.Add(line);
        }

        Flush();
        return blocks;
    }

    /// <summary>A ultima linha do paragrafo foi quebrada pela largura da coluna?</summary>
    /// <remarks>
    /// <para>
    /// <b>A pergunta e "a linha encheu a medida", e a resposta e uma fracao da
    /// largura util — nao uma folga em pontos.</b> Numa linha quebrada a folga
    /// ate a margem direita e, no maximo, a largura da palavra que nao coube: uma
    /// palavra comum de corpo 12 mede <c>20..30 pt</c>. Um limite fixo em pontos
    /// confunde "nao coube a proxima palavra" com "o autor acabou o paragrafo", e
    /// parte texto alinhado a esquerda ao meio — foi o defeito medido em
    /// <c>real-04-word-2paginas.pdf</c> (ver <see cref="LayoutOptions.WrappedLineFillRatio"/>).
    /// </para>
    /// <para>
    /// <b>Sem largura util nao ha fracao:</b> quando a coluna e degenerada
    /// (largura nula ou negativa — pagina de uma linha so, medida invertida),
    /// vale a tolerancia absoluta antiga. E um caminho de excecao, nao o normal.
    /// </para>
    /// </remarks>
    public static bool WasWrapped(LayoutLine line, double bodyLeft, double bodyRight, LayoutOptions options)
    {
        var width = bodyRight - bodyLeft;
        if (width <= 0)
        {
            return bodyRight - line.Box.Right <= Math.Max(line.FontSizePt, options.IndentTolerancePt);
        }

        return line.Box.Right - bodyLeft >= options.WrappedLineFillRatio * width;
    }

    /// <summary>A linha termina com um sinal que exige continuacao do paragrafo.</summary>
    public static bool EndsWithContinuation(string text)
    {
        var trimmed = text.TrimEnd();
        return trimmed.Length > 0 && trimmed[^1] is ',' or ';' or ':' or '-';
    }

    /// <summary>
    /// A linha termina com hifen de separacao de palavra.
    /// </summary>
    /// <remarks>
    /// <b>Hifen e virgula nao sao a mesma coisa na hora de juntar as linhas.</b>
    /// As duas mantem o paragrafo unido, mas o hifen partiu uma <b>palavra</b>
    /// ("conte-" + "udo"), enquanto a virgula so separou <b>linhas</b>. Juntar a
    /// virgula sem espaco produziria <c>"coração,público"</c> — medido em
    /// <c>real-01-chromium.pdf</c>, onde a linha termina em
    /// <c>"Acentuação: ação, coração,"</c> e a seguinte comeca em
    /// <c>"público, antena"</c>.
    /// </remarks>
    public static bool EndsWithHyphen(string text)
    {
        var trimmed = text.TrimEnd();
        return trimmed.Length > 0 && trimmed[^1] == '-';
    }

    /// <summary>
    /// A linha seguinte continua o paragrafo da anterior?
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Recuo e centralizacao mudam a borda esquerda do mesmo jeito, e sao
    /// coisas opostas.</b> A regra ingenua — "a borda esquerda mudou, entao e
    /// outro paragrafo" — parte um bloco centralizado em <b>um paragrafo por
    /// linha</b>: num bloco centralizado cada linha comeca num x diferente, por
    /// construcao. Medido: um titulo de tres linhas centralizadas saia como tres
    /// paragrafos.
    /// </para>
    /// <para>
    /// <b>O que separa os dois casos e o centro.</b> Num recuo de paragrafo a
    /// linha fica mais estreita por um lado so, entao o centro <b>anda</b>; numa
    /// linha centralizada o centro <b>fica</b>, e as duas bordas se movem em
    /// sentidos opostos. Entao a borda esquerda sozinha nao decide: se os centros
    /// coincidem, a diferenca de borda e centralizacao, e quem decide o fim do
    /// paragrafo volta a ser a quebra de linha (a linha curta) ou a pontuacao.
    /// </para>
    /// <para>
    /// <b>Interno, e nao privado, para a evidencia poder mostra-la.</b> Esta
    /// funcao e uma conjuncao de quatro limiares, e quando um paragrafo sai
    /// partido em dois a pergunta e sempre "qual dos quatro decidiu". Um
    /// relatorio que recompute as condicoes por fora responde a pergunta errada:
    /// ele mede a copia, nao a regra. Ver <c>S21EvidenceTests</c>.
    /// </para>
    /// </remarks>
    internal static bool Continues(
        LayoutLine previous,
        LayoutLine next,
        double bodyLeft,
        double bodyRight,
        LayoutOptions options)
    {
        var gap = previous.BaselineY - next.BaselineY;
        if (gap > options.ParagraphGapFactor * Math.Max(previous.FontSizePt, next.FontSizePt))
        {
            return false;
        }

        var tolerance = Math.Max(options.IndentTolerancePt, 1.0);
        var shifted = Math.Abs(previous.Box.Left - next.Box.Left) > tolerance;

        if (shifted && Math.Abs(previous.Box.CenterX - next.Box.CenterX) > tolerance)
        {
            return false;
        }

        if (!string.Equals(previous.DominantStyle.Key, next.DominantStyle.Key, StringComparison.Ordinal))
        {
            return false;
        }

        return WasWrapped(previous, bodyLeft, bodyRight, options) || EndsWithContinuation(previous.Text);
    }

    /// <summary>
    /// Borda direita do corpo do texto: o maior fim de linha, com os casos
    /// extremos descartados.
    /// </summary>
    /// <remarks>
    /// <b>Nao e o maximo puro.</b> Uma linha isolada que ultrapasse a margem
    /// (uma nota, um rodape, um numero de pagina deslocado) elevaria a borda e
    /// faria <b>todas</b> as linhas parecerem curtas — e a pagina inteira
    /// viraria um paragrafo por linha. A mediana alta ignora a minoria; quando
    /// nao ha linhas suficientes, cai no maximo.
    /// <para>
    /// Interno pelo mesmo motivo de <see cref="Continues"/>: e o limiar contra o
    /// qual <see cref="WasWrapped"/> mede, e a evidencia precisa imprimi-lo.
    /// </para>
    /// </remarks>
    internal static double BodyRightEdge(IReadOnlyList<LayoutLine> lines)
    {
        var rights = lines.Where(l => !l.IsBlank).Select(l => l.Box.Right).OrderBy(r => r).ToList();
        if (rights.Count == 0)
        {
            return 0;
        }

        if (rights.Count < 4)
        {
            return rights[^1];
        }

        // Percentil 80: a linha que chega ao fim da coluna esta entre as maiores.
        var index = (int)Math.Floor(rights.Count * 0.8);
        return rights[Math.Min(index, rights.Count - 1)];
    }

    /// <summary>
    /// Borda esquerda do corpo: o piso da largura util.
    /// </summary>
    /// <remarks>
    /// <b>O percentil 20, espelho do percentil 80 da borda direita.</b> A largura
    /// util e <c>bordaDireita - bordaEsquerda</c>, e as duas pontas precisam da
    /// mesma protecao contra o caso isolado: um recuo de primeira linha, uma
    /// celula de tabela ou um numero de pagina deslocado nao podem definir a
    /// coluna. Com o minimo puro, uma unica linha recuada para <c>x=200</c>
    /// encurtaria a medida e faria <b>todas</b> as linhas parecerem cheias.
    /// </remarks>
    internal static double BodyLeftEdge(IReadOnlyList<LayoutLine> lines)
    {
        var lefts = lines.Where(l => !l.IsBlank).Select(l => l.Box.Left).OrderBy(l => l).ToList();
        if (lefts.Count == 0)
        {
            return 0;
        }

        if (lefts.Count < 4)
        {
            return lefts[0];
        }

        var index = (int)Math.Floor(lefts.Count * 0.2);
        return lefts[Math.Min(index, lefts.Count - 1)];
    }

    /// <summary>
    /// Tira os espacos das pontas do bloco.
    /// </summary>
    /// <remarks>
    /// A regra vive em <see cref="SpanTrimmer"/>, que a celula de tabela tambem
    /// usa — ver o comentario la para a medicao que a motivou.
    /// </remarks>
    private static void Trim(List<LayoutSpan> spans) => SpanTrimmer.Trim(spans);

    /// <summary>As pontas do bloco sem espaco, em uma lista nova.</summary>
    private static IReadOnlyList<LayoutSpan> Trimmed(IEnumerable<LayoutSpan> spans) =>
        SpanTrimmer.Trimmed(spans);

    private static LayoutBlock BuildParagraph(
        int pageIndex,
        List<LayoutLine> lines,
        LayoutOptions options)
    {
        var spans = new List<LayoutSpan>();
        foreach (var line in lines)
        {
            if (spans.Count > 0)
            {
                var previous = spans[^1].Text;
                if (previous.Length > 0 && !char.IsWhiteSpace(previous[^1]) && !EndsWithHyphen(previous))
                {
                    spans.Add(new LayoutSpan(" ", line.DominantStyle));
                }
            }

            spans.AddRange(line.Spans);
        }

        Trim(spans);

        var box = lines.Select(l => l.Box).Aggregate(ModelBounds.Empty, (acc, b) => acc.IsEmpty ? b : acc.Union(b));

        return new LayoutBlock
        {
            Kind = LayoutBlockKind.Paragraph,
            PageIndex = pageIndex,
            Box = box,
            Spans = spans,
            Confidence = lines.Min(l => l.Confidence),
            Alignment = Alignment(lines, options),
        };
    }

    /// <summary>
    /// Alinhamento deduzido das linhas: esquerda, centro ou direita.
    /// </summary>
    /// <remarks>
    /// <b>O centro e decidido pelos centros, e o resto pelas bordas.</b> Comparar
    /// bordas esquerdas de um paragrafo centralizado da diferenca grande (cada
    /// linha comeca num x diferente) e o classificaria como "esquerda". O que
    /// fica constante num bloco centralizado e o <b>centro</b>.
    /// </remarks>
    private static LayoutAlignment Alignment(IReadOnlyList<LayoutLine> lines, LayoutOptions options)
    {
        if (lines.Count < 2)
        {
            return LayoutAlignment.Unknown;
        }

        var lefts = lines.Select(l => l.Box.Left).ToList();
        var rights = lines.Select(l => l.Box.Right).ToList();
        var centers = lines.Select(l => l.Box.CenterX).ToList();

        var spreadLeft = lefts.Max() - lefts.Min();
        var spreadRight = rights.Max() - rights.Min();
        var spreadCenter = centers.Max() - centers.Min();

        var tolerance = Math.Max(options.IndentTolerancePt, 1.0);

        if (spreadLeft <= tolerance)
        {
            return LayoutAlignment.Left;
        }

        if (spreadRight <= tolerance)
        {
            return LayoutAlignment.Right;
        }

        return spreadCenter <= tolerance ? LayoutAlignment.Center : LayoutAlignment.Unknown;
    }

    private static ModelBounds Box(DetectedTable table)
    {
        var bounds = ModelBounds.Empty;
        foreach (var line in table.Lines)
        {
            bounds = bounds.IsEmpty ? line.Box : bounds.Union(line.Box);
        }

        return bounds;
    }
}
