using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Classificador de pagina (S08). Heuristicas simples, auditaveis e
/// <b>deterministicas</b>: mesma <see cref="PageModel"/>, mesma classe.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que a heuristica ingenua ("tem texto → DIGITAL") esta errada:</b> PDF
/// escaneado com camada OCR tem centenas de blocos de texto — todos invisiveis
/// (<c>Tr 3</c>). Contados ingenuamente, o scan passa por DIGITAL e o OCR nunca e
/// sugerido, que e o contrario do objetivo da sessao. Por isso a contagem de
/// texto aqui e sempre <b>so a visivel</b>.
/// </para>
/// <para>
/// <b>Ordem de decisao</b> (primeira que casa vence): falha de analise →
/// formulario → escaneado → misto → vetorial → tabela → em branco → digital.
/// A ordem importa: um scan com faixa de texto do driver tem texto visivel e
/// ainda assim e SCANNED, entao a cobertura de imagem tem que ser avaliada antes
/// de "tem texto visivel".
/// </para>
/// </remarks>
public sealed class PageClassifier : IPageClassifier
{
    /// <summary>
    /// Cobertura de imagem a partir da qual a pagina e tratada como digitalizacao.
    /// </summary>
    /// <remarks>
    /// 0,80 e o limiar que a especificacao da S08 fixa. Um scan de verdade fica
    /// perto de 1,0; uma foto inserida no meio de um texto fica bem abaixo.
    /// </remarks>
    public const double ScannedCoverageThreshold = 0.80;

    /// <summary>Cobertura a partir da qual uma imagem e considerada "grande".</summary>
    public const double LargeImageCoverageThreshold = 0.20;

    /// <summary>
    /// Fracao da area da pagina que o texto visivel precisa ocupar para contar
    /// como "texto suficiente".
    /// </summary>
    /// <remarks>
    /// Serve para separar a <b>faixa de texto do driver</b> (data, numero de
    /// pagina impresso pelo scanner — texto real, mas minusculo) do texto de
    /// conteudo. Sem isso, um scan com rodape passaria por MIXED.
    /// </remarks>
    public const double SufficientTextAreaRatio = 0.02;

    /// <summary>Numero de blocos visiveis que, sozinho, ja caracteriza texto de conteudo.</summary>
    public const int SufficientTextBlocks = 12;

    /// <summary>Paths a partir dos quais a pagina e considerada "quase so desenho".</summary>
    public const int VectorPathThreshold = 20;

    /// <summary>Blocos visiveis maximos para uma pagina ainda poder ser VECTOR.</summary>
    public const int VectorMaxVisibleTextBlocks = 1;

    /// <summary>Linhas minimas alinhadas para o indicio de tabela.</summary>
    public const int GridMinRows = 3;

    /// <summary>Colunas minimas alinhadas para o indicio de tabela.</summary>
    public const int GridMinColumns = 3;

    /// <summary>Tolerancia (pontos) para considerar dois blocos "na mesma linha/coluna".</summary>
    public const double GridTolerancePt = 4.0;

    /// <summary>
    /// Folga (pontos) aplicada ao bloco de texto antes de testar sobreposicao com
    /// a imagem.
    /// </summary>
    /// <remarks>
    /// A caixa do texto e a do desenho vem de fontes diferentes (PdfPig para o
    /// texto, a matriz da imagem para o desenho) e podem divergir por fracao de
    /// ponto. Exigir interseccao exata transformaria essa diferenca em "nao
    /// sobrepoe" e a pagina MISTA viraria DIGITAL.
    /// </remarks>
    public const double MixedOverlapTolerancePt = 1.0;

    /// <inheritdoc />
    public PageClassification Classify(PageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);

        // Armadilha nº 8: pagina que falhou na analise chega com zero texto,
        // zero imagem e zero path — a mesma assinatura de uma pagina em branco.
        // Default otimista aqui e o que faz o usuario descobrir o problema
        // so na S19 (OCR).
        if (page.AnalysisFailed)
        {
            return Build(page, PageKind.Unknown, 0, "a análise da página falhou; não é possível classificá-la");
        }

        if (page.WidthPt <= 0 || page.HeightPt <= 0)
        {
            return Build(page, PageKind.Unknown, 0, "a página não tem área utilizável (CropBox degenerado)");
        }

        var visible = page.TextObjects.Where(t => !t.IsInvisible).ToList();
        var pageArea = page.WidthPt * page.HeightPt;

        // Medidas calculadas uma vez so. Entram no motivo de quase todas as
        // classes e — importante — o ImageCoverageRatio tem que sair preenchido
        // mesmo quando a classe nao e SCANNED: relatar 0 para uma pagina com
        // imagem seria uma medicao errada, nao uma ausencia de medicao.
        var coverage = ImageCoverage(page, pageArea);
        var hasLargeImage = coverage >= LargeImageCoverageThreshold;
        var textAreaRatio = TextAreaRatio(visible, page);
        var hasSufficientText = textAreaRatio >= SufficientTextAreaRatio
            || visible.Count >= SufficientTextBlocks;

        // ---- FORM: e um fato, nao uma heuristica (armadilha nº 5) ------------
        // /AcroForm com /Fields vazio NAO conta: varias bibliotecas deixam o
        // dicionario la sem nenhum campo. Quem decide e o widget.
        if (page.FormWidgetCount > 0)
        {
            return Build(
                page,
                PageKind.Form,
                1.0,
                $"{page.FormWidgetCount} campo(s) de formulário (widget) na página",
                imageCoverage: coverage,
                hasLargeImage: hasLargeImage,
                widgetCount: page.FormWidgetCount);
        }

        // ---- SCANNED (armadilhas nº 1, nº 11 e nº 12) ------------------------
        // A cobertura de imagem DOMINA a presenca de texto: um scan com rodape
        // do driver tem texto visivel e continua sendo SCANNED.
        if (coverage >= ScannedCoverageThreshold && !hasSufficientText)
        {
            var hasOcrLayer = page.InvisibleTextCount > 0;
            var reason = hasOcrLayer
                ? $"imagem cobre {coverage:P0} da página, com camada de texto invisível " +
                  $"({page.InvisibleTextCount} bloco(s) Tr 3) e {visible.Count} bloco(s) de texto visível"
                : $"imagem cobre {coverage:P0} da página e há {visible.Count} bloco(s) de texto visível";

            return Build(
                page,
                PageKind.Scanned,
                coverage,
                reason,
                imageCoverage: coverage,
                hasLargeImage: true,
                hasOcrLayer: hasOcrLayer,
                requiresOcr: true);
        }

        // ---- MIXED: imagem grande COM texto visivel SOBREPOSTO ----------------
        // Armadilha nº 4: nao basta "existe imagem e existe texto" — o que
        // caracteriza a pagina mista e o texto estar SOBRE a imagem. Uma faixa de
        // cor de fundo com o texto em outro lugar nao e digitalizacao com camada
        // de texto, e chamar isso de MIXED mandaria a S09 desenhar caixa de
        // edicao sobre uma imagem que nao tem nada a ver com o texto.
        // Texto invisivel nao entra na conta: `visible` ja o exclui.
        if (hasLargeImage && visible.Count > 0 && OverlapsImage(visible, page))
        {
            return Build(
                page,
                PageKind.Mixed,
                coverage,
                $"imagem cobre {coverage:P0} da página e há {visible.Count} bloco(s) de texto visível " +
                $"sobre ela, ocupando {textAreaRatio:P1} da área",
                imageCoverage: coverage,
                hasLargeImage: true,
                requiresOcr: false);
        }

        // ---- VECTOR: quase so desenho ---------------------------------------
        if (page.VectorPaths.Count >= VectorPathThreshold && visible.Count <= VectorMaxVisibleTextBlocks)
        {
            return Build(
                page,
                PageKind.Vector,
                1.0,
                $"{page.VectorPaths.Count} path(s) vetorial(is) e {visible.Count} bloco(s) de texto visível; " +
                "não há texto para editar",
                imageCoverage: coverage,
                hasLargeImage: hasLargeImage);
        }

        // ---- TABLE_HEAVY: indicio, nao diagnostico (armadilha nº 6) ----------
        var grid = DetectGrid(visible);
        if (grid.Rows >= GridMinRows && grid.Columns >= GridMinColumns)
        {
            var alignedFraction = visible.Count == 0 ? 0 : (double)grid.Participating / visible.Count;
            return Build(
                page,
                PageKind.TableHeavy,
                alignedFraction,
                $"{grid.Rows} linha(s) e {grid.Columns} coluna(s) alinhadas em {grid.Participating} bloco(s) " +
                "— indício de tabela, não diagnóstico (a S22 é quem decide)",
                imageCoverage: coverage,
                hasLargeImage: hasLargeImage);
        }

        // ---- BLANK: estado real (capa, verso), nao "digital sem texto" -------
        if (visible.Count == 0 && page.ImageObjects.Count == 0 && page.VectorPaths.Count == 0)
        {
            return Build(
                page,
                PageKind.Blank,
                1.0,
                "página sem texto visível, sem imagem e sem vetor",
                imageCoverage: coverage,
                hasLargeImage: hasLargeImage);
        }

        // ---- DIGITAL ---------------------------------------------------------
        if (visible.Count > 0)
        {
            // Confianca = fracao dos blocos visiveis que foram decodificados com
            // confianca maxima. Nao e "quanto parece digital": e quanto do texto
            // da pagina o analyzer conseguiu ler de verdade.
            var reliable = visible.Count(t => t.IsReliable);
            var confidence = (double)reliable / visible.Count;
            var note = confidence >= 0.999
                ? string.Empty
                : $" — {visible.Count - reliable} bloco(s) com confiança reduzida";

            // O motivo tem que dizer a verdade mesmo quando ha imagem grande: ela
            // nao se sobrepoe ao texto, entao a pagina continua digital (nao e
            // digitalizacao com camada de texto).
            var imageNote = hasLargeImage
                ? $" (a imagem de {coverage:P0} da página não se sobrepõe ao texto)"
                : ", sem imagem de página inteira";

            return Build(
                page,
                PageKind.Digital,
                confidence,
                $"{visible.Count} bloco(s) de texto visível{imageNote}{note}",
                imageCoverage: coverage,
                hasLargeImage: hasLargeImage);
        }

        // Sem texto visivel, mas com imagem pequena ou vetor: nao da para dizer.
        return Build(
            page,
            PageKind.Unknown,
            0,
            $"sem texto visível; {page.ImageObjects.Count} imagem(ns) e {page.VectorPaths.Count} path(s) " +
            "não bastam para classificar",
            imageCoverage: coverage,
            hasLargeImage: hasLargeImage);
    }

    // -----------------------------------------------------------------------
    // Medidas
    // -----------------------------------------------------------------------

    /// <summary>
    /// Fracao da area da pagina coberta por imagens, medida sobre o
    /// <b>CropBox</b> e com as caixas recortadas na area exibida.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Nao e <c>width x height</c>.</b> As caixas ja vem do PdfPig com a CTM
    /// composta (inclusive imagem dentro de Form XObject), mas duas correcoes
    /// ainda sao necessarias: recortar no retangulo da pagina (uma imagem
    /// escalada pode extrapolar) e <b>unir</b> as areas em vez de somar — duas
    /// imagens sobrepostas nao cobrem o dobro.
    /// </para>
    /// <para>
    /// O CropBox e quem define a area da pagina (armadilha nº 3). Rotacao nao
    /// entra na conta: area e invariante a rotacao, e <c>WidthPt x HeightPt</c>
    /// ja e a area do CropBox.
    /// </para>
    /// </remarks>
    private static double ImageCoverage(PageModel page, double pageArea)
    {
        if (pageArea <= 0 || page.ImageObjects.Count == 0)
        {
            return 0;
        }

        var pageRect = new ModelBounds(0, 0, page.WidthPt, page.HeightPt);
        var rectangles = new List<ModelBounds>(page.ImageObjects.Count);

        foreach (var image in page.ImageObjects)
        {
            var clipped = Clip(image.BoundingBox, pageRect);
            if (!clipped.IsEmpty)
            {
                rectangles.Add(clipped);
            }
        }

        return Math.Min(1.0, UnionArea(rectangles) / pageArea);
    }

    /// <summary>Fracao da area da pagina ocupada pelos blocos de texto informados.</summary>
    private static double TextAreaRatio(IReadOnlyList<TextObject> blocks, PageModel page)
    {
        var pageArea = page.WidthPt * page.HeightPt;
        if (pageArea <= 0 || blocks.Count == 0)
        {
            return 0;
        }

        var pageRect = new ModelBounds(0, 0, page.WidthPt, page.HeightPt);
        var rectangles = new List<ModelBounds>(blocks.Count);

        foreach (var block in blocks)
        {
            var clipped = Clip(block.BoundingBox, pageRect);
            if (!clipped.IsEmpty)
            {
                rectangles.Add(clipped);
            }
        }

        return Math.Min(1.0, UnionArea(rectangles) / pageArea);
    }

    /// <summary>
    /// Algum bloco de texto visivel cai sobre a area coberta por uma imagem?
    /// </summary>
    /// <remarks>
    /// Interseccao de retangulos com <see cref="MixedOverlapTolerancePt"/> de
    /// folga — <b>nao</b> "existe imagem e existe texto" (armadilha nº 4).
    /// </remarks>
    private static bool OverlapsImage(IReadOnlyList<TextObject> visible, PageModel page)
    {
        if (page.ImageObjects.Count == 0)
        {
            return false;
        }

        foreach (var block in visible)
        {
            var text = Inflate(block.BoundingBox, MixedOverlapTolerancePt);

            foreach (var image in page.ImageObjects)
            {
                if (Intersects(text, image.BoundingBox))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Dois retangulos se intersectam em area positiva?</summary>
    private static bool Intersects(ModelBounds a, ModelBounds b) =>
        a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;

    /// <summary>Retangulo com a folga aplicada nos quatro lados.</summary>
    private static ModelBounds Inflate(ModelBounds bounds, double amount) =>
        new(bounds.Left - amount, bounds.Bottom - amount,
            bounds.Width + (amount * 2), bounds.Height + (amount * 2));

    /// <summary>Recorta um retangulo no outro; devolve vazio quando nao ha interseccao.</summary>
    private static ModelBounds Clip(ModelBounds bounds, ModelBounds clip)
    {
        var left = Math.Max(bounds.Left, clip.Left);
        var bottom = Math.Max(bounds.Bottom, clip.Bottom);
        var right = Math.Min(bounds.Right, clip.Right);
        var top = Math.Min(bounds.Top, clip.Top);

        return right <= left || top <= bottom
            ? ModelBounds.Empty
            : new ModelBounds(left, bottom, right - left, top - bottom);
    }

    /// <summary>
    /// Area da uniao de retangulos, por varredura em X com compressao de
    /// coordenadas.
    /// </summary>
    /// <remarks>
    /// Somar as areas seria errado sempre que houver sobreposicao (mosaico de
    /// imagens, imagem com mascara, XObject desenhado duas vezes). Com poucos
    /// retangulos por pagina o custo e irrelevante.
    /// </remarks>
    private static double UnionArea(IReadOnlyList<ModelBounds> rectangles)
    {
        if (rectangles.Count == 0)
        {
            return 0;
        }

        if (rectangles.Count == 1)
        {
            return rectangles[0].Width * rectangles[0].Height;
        }

        // Coordenadas X ordenadas e unicas: cada faixa entre duas e homogenea.
        var edges = new SortedSet<double>();
        foreach (var rectangle in rectangles)
        {
            edges.Add(rectangle.Left);
            edges.Add(rectangle.Right);
        }

        var xs = edges.ToArray();
        var total = 0.0;

        for (var i = 0; i < xs.Length - 1; i++)
        {
            var left = xs[i];
            var right = xs[i + 1];
            var width = right - left;
            if (width <= 0)
            {
                continue;
            }

            // Altura coberta nessa faixa = uniao dos intervalos Y dos retangulos
            // que atravessam a faixa inteira.
            var spans = new List<(double Bottom, double Top)>();
            foreach (var rectangle in rectangles)
            {
                if (rectangle.Left <= left && rectangle.Right >= right)
                {
                    spans.Add((rectangle.Bottom, rectangle.Top));
                }
            }

            total += width * UnionLength(spans);
        }

        return total;
    }

    /// <summary>Comprimento da uniao de intervalos em Y.</summary>
    private static double UnionLength(List<(double Bottom, double Top)> spans)
    {
        if (spans.Count == 0)
        {
            return 0;
        }

        spans.Sort((a, b) => a.Bottom.CompareTo(b.Bottom));

        var total = 0.0;
        var currentBottom = spans[0].Bottom;
        var currentTop = spans[0].Top;

        for (var i = 1; i < spans.Count; i++)
        {
            var (bottom, top) = spans[i];
            if (bottom > currentTop)
            {
                total += currentTop - currentBottom;
                currentBottom = bottom;
                currentTop = top;
            }
            else
            {
                currentTop = Math.Max(currentTop, top);
            }
        }

        return total + (currentTop - currentBottom);
    }

    /// <summary>
    /// Conta linhas e colunas alinhadas entre os blocos visiveis.
    /// </summary>
    /// <remarks>
    /// Duas colunas de texto tambem "alinham": por isso a exigencia e de >= 3
    /// linhas <b>e</b> >= 3 colunas, e o resultado e registrado como
    /// <b>indicio</b> — quem confirma tabela e a S22.
    /// </remarks>
    private static (int Rows, int Columns, int Participating) DetectGrid(IReadOnlyList<TextObject> visible)
    {
        if (visible.Count < GridMinRows * GridMinColumns)
        {
            return (0, 0, 0);
        }

        var rowGroups = Cluster(visible, static t => t.BoundingBox.Bottom);
        var columnGroups = Cluster(visible, static t => t.BoundingBox.Left);

        // Bloco "na grade" = esta numa linha com >= 3 membros E numa coluna com
        // >= 3 membros.
        var bigRows = rowGroups.Where(g => g.Count >= GridMinRows).ToList();
        var bigColumns = columnGroups.Where(g => g.Count >= GridMinColumns).ToList();

        if (bigRows.Count < GridMinRows || bigColumns.Count < GridMinColumns)
        {
            return (0, 0, 0);
        }

        var participating = visible.Count(
            t => bigRows.Any(g => g.Contains(t)) && bigColumns.Any(g => g.Contains(t)));

        return (bigRows.Count, bigColumns.Count, participating);
    }

    /// <summary>Agrupa blocos por um valor numerico, tolerando diferenca de <see cref="GridTolerancePt"/>.</summary>
    private static List<List<TextObject>> Cluster(
        IReadOnlyList<TextObject> blocks,
        Func<TextObject, double> selector)
    {
        var ordered = blocks.OrderBy(selector).ToList();
        var groups = new List<List<TextObject>>();

        foreach (var block in ordered)
        {
            var value = selector(block);
            if (groups.Count > 0 && value - selector(groups[^1][0]) <= GridTolerancePt)
            {
                groups[^1].Add(block);
            }
            else
            {
                groups.Add([block]);
            }
        }

        return groups;
    }

    // -----------------------------------------------------------------------
    // Montagem
    // -----------------------------------------------------------------------

    private static PageClassification Build(
        PageModel page,
        PageKind kind,
        double confidence,
        string reason,
        double imageCoverage = 0,
        bool hasLargeImage = false,
        bool hasOcrLayer = false,
        bool requiresOcr = false,
        int widgetCount = 0)
    {
        return new PageClassification
        {
            PageIndex = page.PageIndex,
            Kind = kind,
            Confidence = confidence,
            TextBlockCount = page.VisibleTextCount,
            InvisibleTextBlockCount = page.InvisibleTextCount,
            ImageCount = page.ImageObjects.Count,
            VectorCount = page.VectorPaths.Count,
            HasLargeImage = hasLargeImage,
            ImageCoverageRatio = imageCoverage,
            HasOcrLayer = hasOcrLayer,
            RequiresOcr = requiresOcr,
            FormWidgetCount = widgetCount,
            Reason = reason,
        };
    }
}
