using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>
/// Reconhece tabelas: linhas com <b>celulas alinhadas em colunas</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>O que separa "tabela" de "duas colunas de texto".</b> Numa pagina de duas
/// colunas com as linhas de base alinhadas, cada linha tem exatamente dois
/// pedacos alinhados verticalmente — a mesma assinatura de uma tabela de duas
/// colunas. O que distingue e o <b>conteudo</b>: celula de tabela tem poucas
/// palavras (<c>001</c>, <c>Parafuso M8</c>, <c>R$ 4,50</c>), linha de texto
/// corrido tem muitas. Medido no corpus: a maior celula de tabela tem 2 palavras
/// (<c>Parafuso sextavado</c>, <c>real-01</c>); a menor linha de corpo tem 6.
/// O limiar de 4 palavras cai no meio.
/// </para>
/// <para>
/// <b>A celula nasce do <i>trecho</i>, nao do texto.</b> O separador de coluna
/// de uma tabela e um <c>Td</c>/<c>TJ</c> grande, e o modelo so enxerga isso
/// como <b>dois objetos</b> com um vao grande entre eles. Um vao <i>dentro</i> de
/// um objeto (como em <c>hard-06</c>, onde a linha inteira e um <c>TJ</c> so)
/// e invisivel para o layout — e por isso essa tabela nao e reconhecida. A
/// limitacao esta registrada em <c>PENDENCIAS.md</c>.
/// </para>
/// <para>
/// <b>A coluna e reconhecida por <i>sobreposicao</i>, nao por borda esquerda.</b>
/// Uma coluna numerica e <b>alinhada a direita</b>: <c>10</c> comeca em
/// <c>162,1</c> e <c>100</c> comeca em <c>156,5</c> (medido em
/// <c>real-03-excel.pdf</c>) — agrupar por borda esquerda partiria a coluna em
/// duas. Agrupar por <b>sobreposicao dos intervalos</b> funciona para as duas
/// convencoes: os numeros compartilham a borda direita, os textos a esquerda, e
/// nos dois casos os intervalos se sobrepoem.
/// </para>
/// <para>
/// <b>Deteccao vem ANTES da deteccao de colunas.</b> Uma tabela de tres colunas
/// e, para o detector de corredores, uma pagina de tres colunas: o vao entre as
/// celulas nao tem cobertura nenhuma e as celulas se alinham. Se a ordem fosse
/// a inversa, <c>hard-14-tabela-grade.pdf</c> sairia como tres colunas de texto
/// em vez de uma tabela — que e exatamente o que o DoD proibe.
/// </para>
/// <para>
/// <b>Na duvida, nao e tabela.</b> Uma tabela <i>errada</i> e pior que nenhuma:
/// o usuario recebe uma grade que nao existe no original e perde o texto
/// corrido. Por isso as guardas (palavras por celula, numero de linhas, coluna
/// preenchida em quase toda linha) sao todas <b>de recusa</b>.
/// </para>
/// </remarks>
internal static class TableDetector
{
    /// <summary>Media de palavras por celula acima da qual aquilo e texto corrido.</summary>
    private const double MaxWordsPerCell = 4.0;

    /// <summary>Linhas minimas para valer como tabela.</summary>
    /// <remarks>
    /// Tres, o mesmo piso que a S08 usa para o indicio de tabela
    /// (<c>PageClassifier.GridMinRows</c>). Com duas linhas, dois paragrafos
    /// alinhados por acaso viram uma grade.
    /// </remarks>
    private const int MinRows = 3;

    /// <summary>Distancia vertical entre linhas, em fracao do corpo, para serem a mesma tabela.</summary>
    /// <remarks>
    /// <c>3,5 x corpo</c> = <c>42 pt</c> para corpo 12. O maior espacamento entre
    /// linhas de uma tabela medido no corpus e <c>40 pt</c>
    /// (<c>hard-14-tabela-grade.pdf</c>, grade de tres linhas); o menor e
    /// <c>15 pt</c> (<c>real-03-excel.pdf</c>). Abaixo disso o que existe e
    /// paragrafo, nao linha de tabela.
    /// </remarks>
    private const double RowGapFactor = 3.5;

    /// <summary>Fracao das linhas que uma coluna precisa ter preenchida.</summary>
    private const double MinColumnFill = 0.75;

    /// <summary>Resultado da deteccao: as tabelas e as linhas que sobraram.</summary>
    /// <param name="Tables">Tabelas achadas, na ordem em que aparecem.</param>
    /// <param name="Remaining">Linhas que nao fazem parte de tabela nenhuma.</param>
    public static (IReadOnlyList<DetectedTable> Tables, IReadOnlyList<LayoutLine> Remaining) Detect(
        IReadOnlyList<LayoutLine> lines,
        LayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(options);

        var rows = lines.Select(l => (Line: l, Cells: Split(l, options))).ToList();
        var tables = new List<DetectedTable>();
        var consumed = new HashSet<int>();

        var i = 0;
        while (i < rows.Count)
        {
            if (rows[i].Cells.Count < 2)
            {
                i++;
                continue;
            }

            // Estende o bloco enquanto as linhas forem candidatas (>= 2 celulas)
            // e estiverem verticalmente coladas.
            var end = i + 1;
            while (end < rows.Count &&
                   rows[end].Cells.Count >= 2 &&
                   rows[end - 1].Line.BaselineY - rows[end].Line.BaselineY <=
                       RowGapFactor * Math.Max(rows[end - 1].Line.FontSizePt, rows[end].Line.FontSizePt))
            {
                end++;
            }

            var block = rows.Skip(i).Take(end - i).ToList();
            if (TryBuild(block, out var table))
            {
                tables.Add(table!);
                for (var k = i; k < end; k++)
                {
                    consumed.Add(k);
                }

                i = end;
            }
            else
            {
                // Nao descarta o bloco inteiro: uma linha intrusa no meio nao
                // pode custar a tabela. Deslizar a janela de uma em uma custa
                // pouco e e o que salva o caso em que a primeira linha do bloco
                // nao pertence a grade.
                i++;
            }
        }

        var remaining = rows.Where((_, index) => !consumed.Contains(index)).Select(r => r.Line).ToList();
        return (tables, remaining);
    }

    /// <summary>Divide uma linha em celulas pelos vaos entre trechos.</summary>
    /// <remarks>
    /// O limiar e em fracao do corpo (<c>0,45</c>, ver
    /// <see cref="LayoutOptions.CellGapFactor"/>) e e <b>baixo de proposito</b>:
    /// a menor lacuna entre colunas medida no corpus e <c>0,48 x corpo</c>
    /// (<c>real-03-excel.pdf</c>), e um limiar acima dela funde duas colunas numa
    /// so. O que impede a divisao de texto justificado em celulas sao as guardas
    /// de <see cref="TryBuild"/>, nao este numero.
    /// </remarks>
    public static List<LayoutTableCell> Split(LayoutLine line, LayoutOptions options)
    {
        var cells = new List<LayoutTableCell>();
        var current = new List<LayoutSpan>();
        double? previousRight = null;

        foreach (var span in line.Spans)
        {
            var isSpace = span.SourceId is null;

            if (!isSpace && previousRight is not null &&
                span.Box.Left - previousRight.Value > options.CellGapFactor * line.FontSizePt)
            {
                cells.Add(new LayoutTableCell(current));
                current = [];
            }

            if (!isSpace || current.Count > 0)
            {
                current.Add(span);
            }

            if (!span.Box.IsEmpty)
            {
                previousRight = previousRight is null
                    ? span.Box.Right
                    : Math.Max(previousRight.Value, span.Box.Right);
            }
        }

        if (current.Count > 0)
        {
            cells.Add(new LayoutTableCell(current));
        }

        // Celula que so tem espaco nao conta: ela vem de um objeto de espaco
        // solto na linha, nao de uma coluna da tabela. E as que ficam perdem o
        // espaco das pontas: o espaco que separa duas colunas nao e conteudo da
        // celula — sem isto, `Item` sairia como `"Item "` no DOCX.
        return [.. cells
            .Select(c => new LayoutTableCell(SpanTrimmer.Trimmed(c.Spans)))
            .Where(c => c.Text.Length > 0)];
    }

    private static bool TryBuild(
        List<(LayoutLine Line, List<LayoutTableCell> Cells)> block,
        out DetectedTable? table)
    {
        table = null;

        if (block.Count < MinRows)
        {
            return false;
        }

        // Guarda de conteudo: texto corrido em duas colunas tem muitos pedacos
        // alinhados, mas cada pedaco e uma linha inteira de prosa.
        var cells = block.SelectMany(r => r.Cells).ToList();
        var words = cells.Sum(c => c.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        if (words / (double)cells.Count > MaxWordsPerCell)
        {
            return false;
        }

        var columns = Cluster(cells);
        if (columns.Count < 2)
        {
            return false;
        }

        // Toda linha tem de preencher as colunas, na ordem: uma linha cujas
        // celulas nao caem nos intervalos nao e uma linha desta tabela.
        var rows = new List<LayoutTableRow>();
        foreach (var (_, lineCells) in block)
        {
            var mapped = Map(lineCells, columns);
            if (mapped is null)
            {
                return false;
            }

            rows.Add(new LayoutTableRow(mapped));
        }

        // Guarda de grade: uma coluna preenchida em uma ou duas linhas nao e
        // coluna, e resto de outro alinhamento. Foi esta guarda que recusou a
        // falsa tabela de quatro colunas que `real-01-chromium.pdf` produzia por
        // sobreposicao de celulas largas.
        foreach (var index in Enumerable.Range(0, columns.Count))
        {
            var filled = rows.Count(r => r.Cells[index].Text.Trim().Length > 0);
            if (filled < Math.Max(2, (int)Math.Ceiling(rows.Count * MinColumnFill)))
            {
                return false;
            }
        }

        table = new DetectedTable(
            new LayoutTable(rows, [.. columns.Select(c => c.Left)]),
            [.. block.Select(r => r.Line)]);

        return true;
    }

    /// <summary>Um intervalo de coluna, em pontos.</summary>
    private readonly record struct ColumnSpan(double Left, double Right)
    {
        public double Width => Right - Left;

        public bool Overlaps(ColumnSpan other) =>
            Math.Min(Right, other.Right) - Math.Max(Left, other.Left) > 0;

        public double OverlapRatio(ColumnSpan other)
        {
            var overlap = Math.Min(Right, other.Right) - Math.Max(Left, other.Left);
            return overlap <= 0 ? 0 : overlap / Math.Min(Width, other.Width);
        }

        public ColumnSpan Union(ColumnSpan other) =>
            new(Math.Min(Left, other.Left), Math.Max(Right, other.Right));
    }

    /// <summary>
    /// Agrupa as celulas em colunas pela <b>sobreposicao</b> dos intervalos.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que nao pela borda esquerda.</b> Medido em <c>real-03-excel.pdf</c>:
    /// a coluna <c>Qtd</c> tem celulas que comecam em <c>162,1</c> (<c>10</c>),
    /// <c>161,5</c> (<c>20</c>) e <c>156,5</c> (<c>100</c>) — alinhadas a
    /// <b>direita</b> em <c>171,8</c>. Com tolerancia de <c>3 pt</c> por borda
    /// esquerda a coluna se parte em duas e a tabela sai torta; por sobreposicao
    /// as tres caem na mesma coluna, porque compartilham a borda direita.
    /// </para>
    /// <para>
    /// <para>
    /// A varredura e por borda esquerda crescente e a celula entra na primeira
    /// coluna com sobreposicao suficiente (<c>30 %</c> da menor das duas larguras).
    /// O piso e <c>30 %</c>, e nao <c>50 %</c>, por medicao: em
    /// <c>real-03-excel.pdf</c> a celula <c>10</c> ocupa <c>[50,0 .. 59,8]</c> e a
    /// celula <c>1</c> ocupa <c>[55,6 .. 59,7]</c> — sobreposicao de <c>42 %</c>.
    /// Com o piso em <c>50 %</c> a coluna <c>Item</c> se partia em duas e as tres
    /// ultimas linhas da tabela ficavam de fora. Celula larga demais para se
    /// encaixar abre uma coluna nova — o que, no limite, produz uma tabela que a
    /// guarda de grade recusa, em vez de uma tabela errada.
    /// </para>
    /// </para>
    /// </remarks>
    private static List<ColumnSpan> Cluster(List<LayoutTableCell> cells)
    {
        var columns = new List<ColumnSpan>();

        foreach (var cell in cells.OrderBy(c => c.Spans[0].Box.Left))
        {
            var box = cell.Spans[0].Box;
            var span = new ColumnSpan(box.Left, box.Right);
            var placed = false;

            for (var i = 0; i < columns.Count; i++)
            {
                if (columns[i].OverlapRatio(span) >= 0.3)
                {
                    columns[i] = columns[i].Union(span);
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                columns.Add(span);
            }
        }

        return [.. columns.OrderBy(c => c.Left)];
    }

    /// <summary>
    /// Encaixa as celulas da linha nos intervalos de coluna.
    /// </summary>
    /// <remarks>
    /// Cada celula tem de caber no <b>proximo</b> intervalo livre, na ordem. Uma
    /// celula que cai num intervalo ja passado significa que a linha nao tem a
    /// mesma grade das outras, e a tabela e recusada inteira em vez de sair
    /// torta.
    /// </remarks>
    private static List<LayoutTableCell>? Map(List<LayoutTableCell> cells, List<ColumnSpan> columns)
    {
        var mapped = new List<LayoutTableCell>();
        var at = 0;

        foreach (var cell in cells)
        {
            var box = cell.Spans[0].Box;

            while (at < columns.Count && box.Left >= columns[at].Right)
            {
                mapped.Add(new LayoutTableCell([]));
                at++;
            }

            if (at >= columns.Count || !columns[at].Overlaps(new ColumnSpan(box.Left, box.Right)))
            {
                return null;
            }

            mapped.Add(cell);
            at++;
        }

        while (at < columns.Count)
        {
            mapped.Add(new LayoutTableCell([]));
            at++;
        }

        return mapped;
    }
}

/// <summary>Uma tabela achada, com as linhas de origem (para a ordem de leitura).</summary>
/// <param name="Table">A tabela.</param>
/// <param name="Lines">As linhas visuais que a formaram.</param>
internal sealed record DetectedTable(LayoutTable Table, IReadOnlyList<LayoutLine> Lines);
