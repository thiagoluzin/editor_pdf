using PDFStudio.Analysis;
using PDFStudio.DocumentModel;

namespace PDFStudio.Layout;

/// <summary>
/// O motor de layout: PDF lido vira <b>paginas, colunas e blocos</b> na ordem de
/// leitura.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ordem das etapas, e por que ela nao pode mudar.</b>
/// </para>
/// <list type="number">
/// <item><b>Linhas.</b> Junta os objetos de texto que compartilham a linha de
/// base. E a unica etapa que enxerga o produtor do PDF (Word, Chromium,
/// Excel).</item>
/// <item><b>Tabelas.</b> Antes das colunas: uma tabela de tres colunas <i>e</i>,
/// para o detector de corredores, uma pagina de tres colunas — os vaos entre as
/// celulas nao tem cobertura e as celulas se alinham. Na ordem inversa,
/// <c>hard-14-tabela-grade.pdf</c> sairia como tres colunas de texto, que e
/// exatamente o que o DoD proibe.</item>
/// <item><b>Colunas.</b> Sobre o que sobrou.</item>
/// <item><b>Paragrafos, titulos e figuras</b>, por coluna.</item>
/// <item><b>Cabecalho e rodape</b>, que precisam do documento inteiro: uma
/// faixa superior so e cabecalho se <b>repetir</b> em outra pagina.</item>
/// </list>
/// <para>
/// <b>Nada aqui altera o modelo.</b> Exportar e leitura: o
/// <see cref="PdfDocumentModel"/> que entra sai igual, e o journal de edicoes
/// continua valendo.
/// </para>
/// </remarks>
public sealed class LayoutEngine
{
    private readonly LayoutOptions _options;
    private readonly ILayoutImageSource _images;
    private readonly IPageClassifier _classifier;

    /// <param name="options">Limiares; o padrao vale para a maioria dos documentos.</param>
    /// <param name="images">Fonte das imagens; o padrao extrai do proprio PDF.</param>
    /// <param name="classifier">
    /// Classificador de pagina da S08. O layout <b>nao</b> classifica por conta
    /// propria: "esta pagina e um scan?" tem uma resposta so no projeto, e uma
    /// segunda copia da regra divergiria da primeira.
    /// </param>
    public LayoutEngine(
        LayoutOptions? options = null,
        ILayoutImageSource? images = null,
        IPageClassifier? classifier = null)
    {
        _options = options ?? LayoutOptions.Default;
        _images = images ?? new PdfImageSource();
        _classifier = classifier ?? new PageClassifier();
    }

    /// <summary>Le o documento e devolve as paginas prontas para exportar.</summary>
    public LayoutDocument Build(PdfDocumentModel document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var warnings = new List<string>();
        var drafts = new List<PageDraft>();

        foreach (var page in document.Pages)
        {
            drafts.Add(BuildPage(document.FilePath, page, warnings));
        }

        HeaderFooterDetector.Classify(drafts, _options);

        var pages = drafts.Select(Materialize).ToList();
        var report = Report(pages, drafts, warnings);

        return new LayoutDocument(pages, report);
    }

    private PageDraft BuildPage(string pdfPath, PageModel page, List<string> warnings)
    {
        var lines = LineBuilder.Build(page, _options);
        var (tables, rest) = TableDetector.Detect(lines, _options);
        var columns = ColumnDetector.Detect(rest, page.WidthPt, _options);

        var classification = _classifier.Classify(page);
        var draft = new PageDraft(
            page.PageIndex,
            page.WidthPt,
            page.HeightPt,
            page.Rotation,
            page.AnalysisFailed,
            classification.Kind);

        foreach (var bounds in columns)
        {
            draft.Columns.Add(new ColumnDraft(bounds));
        }

        // Tabelas e imagens entram na coluna da sua borda esquerda — a mesma
        // regra das linhas, para que a ordem de leitura seja uma so.
        var items = new List<PageItem>[columns.Count];
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = [];
        }

        foreach (var line in rest)
        {
            foreach (var (column, part) in SplitByColumn(line, columns))
            {
                items[column].Add(new PageItem
                {
                    Top = part.Box.Top,
                    Line = part,
                });
            }
        }

        foreach (var table in tables)
        {
            var left = table.Lines.Count == 0 ? 0 : table.Lines.Min(l => l.Box.Left);
            items[ColumnDetector.IndexOf(columns, left)].Add(new PageItem
            {
                Top = table.Lines.Count == 0 ? 0 : table.Lines.Max(l => l.Box.Top),
                Table = table,
            });
        }

        AddImages(pdfPath, page, columns, items, warnings);

        for (var i = 0; i < columns.Count; i++)
        {
            var ordered = items[i]
                .OrderByDescending(it => it.Top)
                .ThenBy(it => it.Line?.Box.Left ?? 0)
                .ToList();

            draft.Columns[i].Blocks.AddRange(ParagraphBuilder.Build(page.PageIndex, ordered, _options));
        }

        return draft;
    }

    /// <summary>
    /// Divide uma linha pelos corredores de coluna, devolvendo um pedaco por
    /// coluna.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Uma linha pode estar em duas colunas ao mesmo tempo, e isso e o caso
    /// comum.</b> Quando as duas colunas de uma pagina nascem do mesmo bloco de
    /// texto, as linhas de base ficam <b>alinhadas</b> — e a juncao por linha de
    /// base transforma "fim da coluna da esquerda + inicio da direita" numa linha
    /// so. A caixa dessa linha comeca na margem esquerda da pagina, entao
    /// atribui-la pelo <c>Box.Left</c> manda <b>todo</b> o texto para a primeira
    /// coluna: a direita fica vazia e o texto das duas sai na ordem errada.
    /// Medido na fixture <c>S21.TwoColumns</c> — a coluna 0 continha "Coluna
    /// esquerda... Coluna direita...", que e o "texto embolado" do DoD.
    /// </para>
    /// <para>
    /// <b>A divisao e por trecho, e nao por linha.</b> Cada trecho e um pedaco
    /// contiguo de texto e nenhum trecho de texto real atravessa um corredor —
    /// e a mesma razao pela qual o histograma de corredores mede trechos.
    /// </para>
    /// <para>
    /// <b>O titulo que atravessa o corredor continua inteiro.</b> Ele tem
    /// <i>um</i> trecho (ou varios, todos comecando na margem esquerda), cai
    /// todo na coluna 0 e e lido primeiro — que e a ordem certa.
    /// </para>
    /// </remarks>
    private static IEnumerable<(int Column, LayoutLine Line)> SplitByColumn(
        LayoutLine line,
        IReadOnlyList<ModelBounds> columns)
    {
        if (columns.Count == 1)
        {
            yield return (0, line);
            yield break;
        }

        var groups = new List<(int Column, List<LayoutSpan> Spans)>();

        foreach (var span in line.Spans)
        {
            var left = span.Box.IsEmpty ? line.Box.Left : span.Box.Left;
            var column = ColumnDetector.IndexOf(columns, left);

            if (groups.Count == 0 || groups[^1].Column != column)
            {
                groups.Add((column, []));
            }

            groups[^1].Spans.Add(span);
        }

        if (groups.Count <= 1)
        {
            yield return (groups.Count == 0 ? 0 : groups[0].Column, line);
            yield break;
        }

        foreach (var (column, spans) in groups)
        {
            var box = spans
                .Select(s => s.Box)
                .Where(b => !b.IsEmpty)
                .Aggregate(ModelBounds.Empty, (acc, b) => acc.IsEmpty ? b : acc.Union(b));

            yield return (column, new LayoutLine
            {
                PageIndex = line.PageIndex,
                BaselineY = line.BaselineY,
                Box = box.IsEmpty ? line.Box : box,
                Spans = spans,
                SourceIds = [.. spans.Where(s => s.SourceId is not null).Select(s => s.SourceId!)],
                Confidence = line.Confidence,
                FontSizePt = DominantFontSize(spans, line.FontSizePt),

                // O estilo dominante e recalculado por pedaco: duas colunas podem
                // ter estilos diferentes, e herdar o da linha inteira daria a
                // coluna da direita o estilo da esquerda.
                DominantStyle = DominantStyle(spans, line.DominantStyle),
            });
        }
    }

    private static double DominantFontSize(IReadOnlyList<LayoutSpan> spans, double fallback)
    {
        LayoutSpan? best = null;

        foreach (var span in spans.Where(s => s.SourceId is not null))
        {
            if (best is null || span.Text.Length > best.Text.Length)
            {
                best = span;
            }
        }

        return best?.Style.FontSizePt ?? fallback;
    }

    private static LayoutTextStyle DominantStyle(IReadOnlyList<LayoutSpan> spans, LayoutTextStyle fallback)
    {
        LayoutSpan? best = null;

        foreach (var span in spans.Where(s => s.SourceId is not null))
        {
            if (best is null || span.Text.Length > best.Text.Length)
            {
                best = span;
            }
        }

        return best?.Style ?? fallback;
    }

    private void AddImages(
        string pdfPath,
        PageModel page,
        IReadOnlyList<ModelBounds> columns,
        List<PageItem>[] items,
        List<string> warnings)
    {
        if (page.ImageObjects.Count == 0)
        {
            return;
        }

        // A legenda e procurada entre as LINHAS que ainda nao viraram item: se
        // ela fosse procurada depois, o paragrafo ja teria engolido a linha.
        var available = items.SelectMany(list => list).Where(i => i.Line is not null)
            .Select(i => i.Line!)
            .OrderByDescending(l => l.Box.Top)
            .ToList();

        var taken = new HashSet<string>(StringComparer.Ordinal);

        foreach (var image in page.ImageObjects)
        {
            var box = image.CurrentBounds;
            // The full-page scan would duplicate the recognized text in editable exports.
            if (_options.UseOcrText && page.TextObjects.Any(t => t.IsInvisible && t.CurrentText.Length > 0)
                && box.Width * box.Height >= page.WidthPt * page.HeightPt * 0.8)
                continue;
            var column = ColumnDetector.IndexOf(columns, box.Left);

            if (!_images.TryGetImage(pdfPath, image, out var data))
            {
                warnings.Add(
                    $"pagina {page.PageIndex + 1}: a imagem {image.Id} nao foi extraida " +
                    $"({image.WidthInSamples}x{image.HeightInSamples} amostras) e nao entrou no DOCX.");
                continue;
            }

            if (data.Warning is { Length: > 0 } aviso)
            {
                warnings.Add($"pagina {page.PageIndex + 1}: imagem {image.Id}: {aviso}");
            }

            var candidates = available.Where(l => !taken.Contains(l.SourceIds.FirstOrDefault() ?? string.Empty)).ToList();

            string? caption = null;
            if (ImageFlow.TryFindCaption(box, candidates, _options, out var captionLine) && captionLine is not null)
            {
                caption = captionLine.Text.Trim();
                taken.Add(captionLine.SourceIds.FirstOrDefault() ?? string.Empty);
            }

            items[column].Add(new PageItem
            {
                Top = box.Top,
                Image = new LayoutImage(image, data.Bytes, data.Extension, box.Width, box.Height, data.Warning),
                Caption = caption,
            });
        }

        if (taken.Count == 0)
        {
            return;
        }

        for (var i = 0; i < items.Length; i++)
        {
            items[i] = [.. items[i].Where(it =>
                it.Line is null || !taken.Contains(it.Line.SourceIds.FirstOrDefault() ?? string.Empty))];
        }
    }

    private LayoutReport Report(
        IReadOnlyList<LayoutPage> pages,
        IReadOnlyList<PageDraft> drafts,
        List<string> warnings)
    {
        var blocks = pages.SelectMany(p => p.AllBlocks).ToList();
        var lowConfidence = blocks.Where(b => b.Confidence < _options.MinReliableConfidence).ToList();
        var fidelity = drafts.Where(NeedsFidelity).Select(d => d.PageIndex).ToList();

        foreach (var draft in drafts.Where(NeedsFidelity))
        {
            warnings.Add($"pagina {draft.PageIndex + 1}: {FidelityReason(draft)}");
        }

        return new LayoutReport
        {
            PageCount = pages.Count,
            ParagraphCount = blocks.Count(b => b.Kind == LayoutBlockKind.Paragraph),
            HeadingCount = blocks.Count(b => b.Kind == LayoutBlockKind.Heading),
            TableCount = blocks.Count(b => b.Kind == LayoutBlockKind.Table),
            TableRowCount = blocks.Where(b => b.Kind == LayoutBlockKind.Table).Sum(b => b.Table?.RowCount ?? 0),
            ImageCount = blocks.Count(b => b.Kind == LayoutBlockKind.Image),
            HeaderCount = blocks.Count(b => b.Kind == LayoutBlockKind.Header),
            FooterCount = blocks.Count(b => b.Kind == LayoutBlockKind.Footer),
            LowConfidenceBlockCount = lowConfidence.Count,
            LowConfidencePages = [.. lowConfidence.Select(b => b.PageIndex).Distinct().Order()],
            FidelityPages = fidelity,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// A pagina nao pode ser exportada como texto sem risco.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Tres motivos, e todos medidos.</b> A analise falhou (a pagina chegou
    /// vazia por erro, nao por ser branca — armadilha n. 8 da S08); a pagina e
    /// uma digitalizacao ou nao foi classificada (o texto que existe e a camada
    /// de OCR ou o rodape do driver, nao o conteudo); ou algum bloco tem texto
    /// de baixa confianca (CID sem <c>/ToUnicode</c>, medido em <c>hard-04</c>,
    /// onde o leitor devolve <c>"\x01\x02\x03\x04"</c>).
    /// </para>
    /// <para>
    /// <b>Exportar isso como texto e pior que exportar a imagem.</b> O usuario
    /// recebe um DOCX editavel cheio de lixo e so descobre depois de editar. No
    /// modo Fidelidade a pagina vira imagem e o conteudo visual continua certo.
    /// </para>
    /// </remarks>
    private bool NeedsFidelity(PageDraft draft) =>
        draft.AnalysisFailed ||
        draft.Kind is PageKind.Scanned or PageKind.Unknown ||
        draft.Columns.SelectMany(c => c.Blocks).Any(b => b.Confidence < _options.MinReliableConfidence);

    private static string FidelityReason(PageDraft draft)
    {
        if (draft.AnalysisFailed)
        {
            return "a analise da pagina falhou; confira o resultado exportado e a contagem de paginas em imagem no relatorio.";
        }

        return draft.Kind switch
        {
            PageKind.Scanned => "a pagina e uma digitalizacao; texto OCR pode conter erros. Confira o resultado exportado.",
            PageKind.Unknown => "a pagina nao pode ser classificada; confira o resultado exportado.",
            _ => "ha texto de baixa confianca (fonte nao resolvida ou CID sem /ToUnicode); " +
                 "confira o texto exportado e a contagem de paginas em imagem no relatorio.",
        };
    }

    private static LayoutPage Materialize(PageDraft draft) =>
        new()
        {
            PageIndex = draft.PageIndex,
            WidthPt = draft.WidthPt,
            HeightPt = draft.HeightPt,
            Rotation = draft.Rotation,
            Columns = [.. draft.Columns.Select((c, i) => new LayoutColumn
            {
                Index = i,
                Box = c.Box,
                Blocks = c.Blocks,
            })],
            Headers = draft.Headers,
            Footers = draft.Footers,
        };

    /// <summary>Pagina em construcao — mutavel de proposito, so dentro do motor.</summary>
    internal sealed class PageDraft(
        int pageIndex,
        double widthPt,
        double heightPt,
        int rotation,
        bool analysisFailed,
        PageKind kind)
    {
        public int PageIndex { get; } = pageIndex;

        public double WidthPt { get; } = widthPt;

        public double HeightPt { get; } = heightPt;

        public int Rotation { get; } = rotation;

        public bool AnalysisFailed { get; } = analysisFailed;

        public PageKind Kind { get; } = kind;

        public List<ColumnDraft> Columns { get; } = [];

        public List<LayoutBlock> Headers { get; } = [];

        public List<LayoutBlock> Footers { get; } = [];
    }

    /// <summary>Coluna em construcao.</summary>
    internal sealed class ColumnDraft(ModelBounds box)
    {
        public ModelBounds Box { get; } = box;

        public List<LayoutBlock> Blocks { get; } = [];
    }
}
