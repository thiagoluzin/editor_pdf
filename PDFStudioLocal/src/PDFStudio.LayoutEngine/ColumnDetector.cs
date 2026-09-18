using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>
/// Acha os corredores entre colunas e monta as colunas de leitura da pagina.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que um corredor e medido em <i>trechos</i>, e nao em linhas.</b> A
/// primeira tentativa natural — projetar as linhas no eixo x e procurar um vao
/// sem cobertura — <b>nao funciona</b>: numa pagina de duas colunas com as
/// linhas de base alinhadas (o caso comum, porque as duas colunas nascem do
/// mesmo bloco de texto), a juncao por linha de base ja transformou "fim da
/// coluna da esquerda + inicio da direita" em <b>uma</b> linha que atravessa o
/// corredor, e o vao desaparece da projecao. Medir os <b>trechos</b> resolve:
/// cada trecho e um pedaco contiguo de texto, e nenhum trecho de texto real
/// atravessa o corredor.
/// </para>
/// <para>
/// <b>Um corredor sozinho nao basta: ele precisa de ancora.</b> Uma pagina de
/// uma coluna cheia de paragrafos curtos tem varios vaos horizontais sem
/// cobertura — todos <i>depois</i> do fim do texto, nenhum entre duas colunas. O
/// que distingue a segunda coluna e que <b>muitas linhas comecam no mesmo x</b>
/// logo a direita do vao (medido em <c>real-03-excel.pdf</c>: 13 linhas
/// alinhadas em <c>0,8 pt</c>). Exigir a ancora e o que impede a pagina de uma
/// coluna de virar duas.
/// </para>
/// </remarks>
internal static class ColumnDetector
{
    /// <summary>Passo do histograma, em pontos.</summary>
    private const double BinPt = 1.0;

    /// <summary>Largura minima absoluta de um corredor, em pontos.</summary>
    private const double MinGutterPt = 12;

    /// <summary>
    /// Colunas da pagina, em ordem da esquerda para a direita.
    /// </summary>
    /// <param name="lines">Linhas visuais, ja sem as que viraram tabela.</param>
    /// <param name="pageWidthPt">Largura da pagina, para o caso de uma coluna so.</param>
    /// <param name="options">Limiares.</param>
    public static IReadOnlyList<ModelBounds> Detect(
        IReadOnlyList<LayoutLine> lines,
        double pageWidthPt,
        LayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(options);

        var whole = ModelBounds.FromEdges(0, 0, pageWidthPt, 1);

        // O piso conta TRECHOS, nao linhas. Numa pagina de duas colunas com as
        // linhas de base alinhadas, a juncao por linha de base ja fundiu as duas
        // colunas em uma linha por base: cinco linhas de base carregam dez linhas
        // de texto. Contando linhas, o piso de 2 x MinLinesPerColumn recusava a
        // pagina antes de procurar corredor nenhum — medido na fixture
        // S21.TwoColumns, que saia com 1 coluna em vez de 2.
        var segments = lines.Sum(l => l.Spans.Count(s => !s.Box.IsEmpty && s.Text.Trim().Length > 0));
        if (segments < options.MinLinesPerColumn * 2)
        {
            return [whole];
        }

        var body = MedianFontSize(lines);
        var minGutter = Math.Max(options.MinGutterFactor * body, MinGutterPt);

        var left = lines.Min(l => l.Box.Left);
        var right = lines.Max(l => l.Box.Right);

        var gutters = FindGutters(lines, left, right, minGutter, options);
        if (gutters.Count == 0)
        {
            return [whole];
        }

        var columns = new List<ModelBounds>();
        var cursor = 0.0;

        foreach (var gutter in gutters)
        {
            columns.Add(ModelBounds.FromEdges(cursor, 0, gutter.Start, 1));
            cursor = gutter.End;
        }

        columns.Add(ModelBounds.FromEdges(cursor, 0, pageWidthPt, 1));

        return columns;
    }

    /// <summary>Indice da coluna a que a linha pertence.</summary>
    /// <remarks>
    /// <b>Pela borda esquerda, de proposito.</b> Uma linha que atravessa o
    /// corredor (o titulo acima de duas colunas, tipico) comeca na margem
    /// esquerda e cai na primeira coluna — e e assim que ela e lida primeiro.
    /// Pelo centro, o mesmo titulo cairia na segunda coluna e sairia <i>depois</i>
    /// do corpo da primeira, que e a ordem errada.
    /// </remarks>
    public static int IndexOf(IReadOnlyList<ModelBounds> columns, double leftEdge)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (leftEdge < columns[i].Right)
            {
                return i;
            }
        }

        return columns.Count - 1;
    }

    /// <summary>
    /// Corpo tipico da pagina: a mediana dos corpos das linhas.
    /// </summary>
    /// <remarks>
    /// Mediana, e nao media: um titulo de 26 pt no meio de vinte linhas de 12 pt
    /// desloca a media e encolheria todos os limiares derivados dela. A mediana
    /// ignora a minoria.
    /// </remarks>
    public static double MedianFontSize(IReadOnlyList<LayoutLine> lines)
    {
        var sizes = lines.Where(l => !l.IsBlank).Select(l => l.FontSizePt).OrderBy(s => s).ToList();
        return sizes.Count == 0 ? 12 : sizes[sizes.Count / 2];
    }

    private static List<(double Start, double End)> FindGutters(
        IReadOnlyList<LayoutLine> lines,
        double left,
        double right,
        double minGutter,
        LayoutOptions options)
    {
        var bins = (int)Math.Ceiling((right - left) / BinPt) + 2;
        var coverage = new int[bins];

        // Diferenca: cada trecho soma 1 na faixa que ocupa. Sem isso, um
        // documento de 1000 paginas faria 1000 varreduras por bin.
        foreach (var span in lines.SelectMany(l => l.Spans))
        {
            if (span.Box.IsEmpty || span.Text.Trim().Length == 0)
            {
                continue;
            }

            var from = (int)Math.Floor((span.Box.Left - left) / BinPt);
            var to = (int)Math.Ceiling((span.Box.Right - left) / BinPt);

            from = Math.Clamp(from, 0, bins - 1);
            to = Math.Clamp(to, 0, bins - 1);

            if (to <= from)
            {
                continue;
            }

            coverage[from]++;
            coverage[to]--;
        }

        var running = 0;
        var open = -1;
        var gutters = new List<(double Start, double End)>();

        for (var i = 0; i < bins; i++)
        {
            running += coverage[i];
            var x = left + (i * BinPt);

            if (running == 0)
            {
                if (open < 0)
                {
                    open = i;
                }
            }
            else if (open >= 0)
            {
                Consider(gutters, left + (open * BinPt), x, lines, minGutter, options);
                open = -1;
            }
        }

        if (open >= 0)
        {
            Consider(gutters, left + (open * BinPt), right, lines, minGutter, options);
        }

        return gutters;
    }

    /// <summary>
    /// Um vao sem cobertura e um corredor de verdade?
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>As guardas contam TRECHOS, nao linhas — e isso e uma correcao.</b> A
    /// primeira versao media o histograma por trecho (certo) mas contava os lados
    /// por <c>line.Box</c> (errado): numa pagina de duas colunas com as linhas de
    /// base alinhadas, a juncao por linha de base ja fundiu "fim da esquerda +
    /// inicio da direita" numa linha so, e a caixa dessa linha <b>atravessa o
    /// corredor</b>. Contando por linha, <c>left</c> e <c>right</c> davam
    /// <b>zero</b> nos dois lados e o corredor era recusado — a pagina inteira
    /// saia como uma coluna so e o texto das duas colunas saia intercalado, que e
    /// exatamente o "texto embolado" que o DoD proibe. Medido na fixture
    /// <c>S21.TwoColumns</c>: 1 coluna em vez de 2.
    /// </para>
    /// <para>
    /// <b>A ancora tambem e por trecho.</b> A linha fundida comeca na margem
    /// esquerda, entao <c>line.Box.Left</c> nunca esta "rente a borda direita do
    /// corredor"; o trecho da direita esta. A ancora e o sinal mais forte que
    /// existe para distinguir "segunda coluna" de "paragrafo curto a esquerda".
    /// </para>
    /// </remarks>
    private static void Consider(
        List<(double Start, double End)> gutters,
        double start,
        double end,
        IReadOnlyList<LayoutLine> lines,
        double minGutter,
        LayoutOptions options)
    {
        if (end - start < minGutter)
        {
            return;
        }

        var left = lines.Count(l => l.Spans.Any(s => EndsBefore(s.Box, start)));
        var right = lines.Count(l => l.Spans.Any(s => StartsAfter(s.Box, end)));

        if (left < options.MinLinesPerColumn || right < options.MinLinesPerColumn)
        {
            return;
        }

        // A ancora: quantas linhas tem um trecho comecando rente a borda direita
        // do corredor. Sem ela, um paragrafo curto a esquerda de uma pagina de
        // uma coluna passaria por "segunda coluna".
        var anchored = lines.Count(l => l.Spans.Any(s =>
            !s.Box.IsEmpty &&
            Math.Abs(s.Box.Left - end) <= options.AnchorTolerancePt &&
            s.Box.Right > end));

        if (anchored < options.MinLinesPerColumn)
        {
            return;
        }

        gutters.Add((start, end));
    }

    /// <summary>O trecho termina antes do inicio do corredor.</summary>
    private static bool EndsBefore(ModelBounds box, double start) =>
        !box.IsEmpty && box.Right <= start;

    /// <summary>O trecho comeca depois do fim do corredor.</summary>
    private static bool StartsAfter(ModelBounds box, double end) =>
        !box.IsEmpty && box.Left >= end;
}
