using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Reune os <see cref="TextEditPlan"/> aplicaveis a partir dos objetos
/// modificados do documento (<see cref="TextObject.CurrentText"/> diferente de
/// <see cref="TextObject.OriginalText"/>, estilo alterado, ou bloco novo).
/// Ponto unico usado tanto pelo Save/SaveAs da UI (S12b) quanto pelos testes,
/// para que a regra de "so grava o que o motor consegue aplicar" viva em um so
/// lugar — e nao se duplique na ViewModel e no teste.
/// </summary>
/// <remarks>
/// <para>
/// Um objeto modificado nem sempre gera plano aplicavel (ex.: Type3, CID sem
/// <c>/ToUnicode</c>). Esses sao ignorados aqui; quem chama decide o que avisar
/// ao usuario. Sem isso, o <see cref="IncrementalPatchWriter"/> receberia zero
/// planos e lancaria <see cref="ArgumentException"/>.
/// </para>
/// <para>
/// <b>S11b — o plano e recomputado do modelo, nunca guardado.</b> Trocar a cor
/// de um bloco nao deixa um plano pendente na ViewModel: o que muda e o
/// <see cref="TextObject"/> (<c>CurrentFillColor</c>), e o plano sai daqui no
/// momento de salvar. E a mesma razao pela qual o texto vive em
/// <c>CurrentText</c>: o <c>OperatorRange</c> muda a cada gravacao, entao um
/// plano guardado apontaria para bytes que nao existem mais.
/// </para>
/// <para>
/// <b>Os vizinhos entram na conta.</b> A caixa dos outros objetos da pagina e
/// passada ao motor para o reflow poder <b>recusar</b> solucoes que invadam
/// alguem — sem elas, "sem sobrepor vizinhos" (DoD da S11b) nao teria como ser
/// verificado na gravacao.
/// </para>
/// </remarks>
public static class EditPlanBuilder
{
    /// <summary>
    /// Varre as paginas e devolve um plano para cada objeto modificado cujo
    /// plano seja aplicavel (<see cref="TextEditPlan.CanApply"/>), mais um plano
    /// de insercao para cada bloco novo.
    /// </summary>
    public static IReadOnlyList<TextEditPlan> CollectDirtyPlans(
        IEnumerable<PageModel> pages, ITextEngine engine) => CollectDirtyPlans(pages, engine, requireAll: false);

    public static IReadOnlyList<TextEditPlan> CollectDirtyPlans(
        IEnumerable<PageModel> pages, ITextEngine engine, bool requireAll, Commands.MovedTextCompositions? compositions = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(engine);

        // Materializado porque a contagem de XObject compartilhados precisa varrer
        // TODAS as paginas antes de decidir a primeira: enumerar duas vezes um
        // IEnumerable preguicoso poderia dar resultados diferentes.
        var all = pages.ToList();
        var shared = SharedXObjectCounts(all);

        var plans = new List<TextEditPlan>();
        foreach (var page in all)
        {
            var obstacles = Obstacles(page);
            foreach (var vector in page.VectorPaths.Where(v => v.Appearance != VectorAppearance.Original))
                plans.Add(VectorPathEdit.Plan(page, vector, vector.Appearance));

            foreach (var obj in page.TextObjects)
            {
                if (!obj.IsModified)
                {
                    continue;
                }

                var plan = compositions?.Current(obj) ?? PlanTextEdit(obj, obj.CurrentText, engine, obstacles);
                if (obj.MoveOffset != default)
                {
                    if (!obj.CanMove || !obj.TransformMatrix.TryInvert(out var inverse))
                        throw new InvalidOperationException("Não foi possível calcular a nova posição do texto.");
                    var (dx, dy) = (obj.MoveOffset.X, obj.MoveOffset.Y);
                    (dx, dy) = page.Rotation switch
                    {
                        90 => (-dy, dx), 180 => (-dx, -dy), 270 => (dy, -dx), _ => (dx, dy)
                    };
                    // TJ measures thousandths of an em. Ts is in unscaled text space.
                    var along = inverse.A * dx + inverse.C * dy;
                    var up = inverse.B * dx + inverse.D * dy;
                    var original = obj.CurrentText == obj.OriginalText && !obj.IsStyleModified;
                    plan = plan with { Move = new TextMovePlan(-1000 * along,
                        obj.Rise + obj.RawFontSize * up, obj.Rise, original,
                        obj.WritingMode == WritingMode.Vertical ? obj.ResourceName : null, -1000 * up) { PageTranslation = new ModelPoint(dx, dy) } };
                    if (original)
                        plan = plan with { CanApply = true, Reflow = null, EmbeddedFont = null, Style = null };
                    else if (!plan.CanApply)
                        throw new InvalidOperationException(plan.Warning ?? "Não foi possível gravar o texto movido.");
                }
                if (plan.CanApply)
                {
                    plans.Add(plan);
                }
                else if (requireAll) throw Refused(page, plan.Warning);
            }

            foreach (var inserted in page.InsertedTextObjects)
            {
                // Bloco esvaziado pelo usuario: nao ha o que gravar, e o motor
                // recusaria "texto vazio" e travaria o Save inteiro.
                if (string.IsNullOrWhiteSpace(inserted.CurrentText))
                {
                    continue;
                }

                var plan = engine.PlanInsertion(InsertionRequestOf(inserted));
                if (plan.CanApply)
                {
                    plans.Add(plan);
                }
                else if (requireAll) throw Refused(page, plan.Warning);
            }

            // S14b — imagens. A ordem de prioridade e explicita: apagar ganha de
            // trocar, que ganha de mover. Pedir as duas coisas ao mesmo tempo so
            // acontece por engano da interface, e apagar e o que o usuario ve.
            foreach (var image in page.ImageObjects)
            {
                var plan = PlanFor(image, shared);
                if (plan is { CanApply: true })
                {
                    plans.Add(Carrier(plan));
                }
                else if (requireAll && plan is not null) throw Refused(page, plan.Warning);
            }

            foreach (var inserted in page.InsertedImageObjects)
            {
                // Bloco novo apagado pelo usuario (S14d): ele nao esta no arquivo,
                // entao apagar so pode significar "nao gravar". Sem esta guarda o
                // overlay escondia a imagem e o Save a escrevia assim mesmo — o
                // usuario apagava, salvava, e a imagem reaparecia no PDF.
                if (inserted.IsDeleted)
                {
                    continue;
                }

                var plan = ImageEngine.PlanInsertion(inserted);
                if (plan.CanApply)
                {
                    plans.Add(Carrier(plan));
                }
                else if (requireAll) throw Refused(page, plan.Warning);
            }
        }

        return plans;
    }

    private static InvalidOperationException Refused(PageModel page, string? reason) =>
        new($"Página {page.PageIndex + 1}. {reason ?? "A alteração não pôde ser gravada."}");

    public static TextEditPlan PlanTextEdit(TextObject text, string value, ITextEngine engine, IReadOnlyList<ModelBounds>? obstacles)
    {
        var plan = PreserveSpacing(text, engine.EditWithStyle(text, value, TextStyleRequest.FromModel(text), obstacles)) with
        {
            OriginalShowOperator = text.ShowOperator, OriginalWordSpacing = text.WordSpacing, OriginalLetterSpacing = text.LetterSpacing,
            OriginalQuoteOperand = text.ShowOperator is "'" or "\"" ? text.SourceOperandBytes : null
        };
        if (!plan.CanApply || !text.NextShowUsesAdvance || text.WritingMode != WritingMode.Horizontal ||
            (value == text.OriginalText && plan.EmbeddedFont is null && plan.Style?.RawFontSize is null && !plan.DropKerning)) return plan;
        // When the next Tj inherits this cursor, its start must survive even if the replacement is shorter.
        if (plan.Reflow is not null ||
            text.Font?.HorizontalWidths is not { } widths || text.RawFontSize <= 0)
            return plan with { CanApply = false, Warning = "A edição mudaria a posição do trecho seguinte. Revise o bloco no editor de composição." };
        var cid = text.Font.Encoding == "Identity-H";
        var original = PdfTextAdvances.Measure(text, text.SourceOperandBytes, false, cid, text.RawFontSize, widths, text.Font.DefaultHorizontalWidth);
        var editedSize = plan.Style?.RawFontSize ?? text.RawFontSize;
        var editedCid = plan.EmbeddedFont?.UsesUnicodeFont ?? cid;
        var editedWidths = plan.EmbeddedFont is null ? widths : plan.EmbeddedFont.HorizontalWidths;
        var edited = plan.ShapedLine is { } shaped ? (shaped.WidthPt + shaped.XOffsetPt) * 1000 / text.RawFontSize :
            editedWidths is null ? null : PdfTextAdvances.Measure(text, plan.EncodedBytes, !editedCid, editedCid, editedSize,
            editedWidths, plan.EmbeddedFont is null ? text.Font.DefaultHorizontalWidth : null);
        if (original is null || edited is null) return plan with { CanApply = false, Warning = "Falta a métrica de um caractere para preservar a posição do trecho seguinte." };
        var delta = edited.Value - original.Value - plan.EncodedSpacing.Sum(s => s.Amount) * editedSize / text.RawFontSize
            + text.SpacingAdjustments.Sum(s => s.Amount);
        return plan with { ContinuationAdjustment = delta };


    }

    private static TextEditPlan PreserveSpacing(TextObject text, TextEditPlan plan)
    {
        if (text.WritingMode == WritingMode.Vertical || text.SpacingAdjustments.Count == 0 || !plan.CanApply || plan.ShapedLine is not null) return plan;
        if (plan.EmbeddedFont is not null || plan.Reflow is not null) return plan with { DropKerning = true };
        bool cid = plan.EncodingKind == TextEncodingKind.HexString;
        var encoded = plan.EncodedBytes;
        var codes = encoded;
        List<int>? boundaries = null;
        if (!cid && encoded.Contains((byte)'\\'))
        {
            // TJ positions in the model count decoded bytes. The writer slices the escaped literal.
            var decoded = new List<byte>();
            boundaries = [0];
            for (int i = 0; i < encoded.Length; ++i)
            {
                byte code = encoded[i];
                if (code == '\\')
                {
                    if (++i == encoded.Length) return plan with { DropKerning = true };
                    code = PdfTextAdvances.DecodeEscapedByte(encoded[i]);
                }
                decoded.Add(code);
                boundaries.Add(i + 1);
            }
            codes = decoded.ToArray();
        }
        var original = text.SourceOperandBytes;
        if (cid && (original.Length % 2 != 0 || codes.Length % 2 != 0) ||
            text.SpacingAdjustments.Any(a => (uint)a.Offset > original.Length || cid && a.Offset % 2 != 0))
            return plan with { DropKerning = true };
        bool movesColumn = false, dropsKerning = false;
        var spacing = plan.Style?.RawFontSize is null ? AlignColumns(text, codes, cid, out movesColumn, out dropsKerning) : null;
        spacing ??= codes.Length == original.Length ? text.SpacingAdjustments : null;
        if (spacing is null) return plan with { DropKerning = true };
        return plan with { DropKerning = dropsKerning, MovesAdjacentColumn = movesColumn, EncodedSpacing = boundaries is null ? spacing :
            spacing.Select(a => new TextSpacingAdjustment(boundaries[a.Offset], a.Amount)).ToArray() };
    }

    private static IReadOnlyList<TextSpacingAdjustment>? AlignColumns(TextObject text, byte[] codes, bool cid,
        out bool movesColumn, out bool dropsKerning)
    {
        // A negative TJ number of at least a quarter em opens a visible gap between runs.
        // Adjust the gap after the edited cell to keep the following run at its printed origin.
        const double columnGap = -250;
        movesColumn = false;
        dropsKerning = false;
        var original = text.SourceOperandBytes;
        bool IsColumn(TextSpacingAdjustment a) => a.Amount <= columnGap && a.Offset > 0 && a.Offset < original.Length;
        if (!text.SpacingAdjustments.Any(IsColumn) || text.Font?.HorizontalWidths is not { } widths || text.RawFontSize <= 0)
            return null;
        int start = 0, end = original.Length, newEnd = codes.Length;
        while (start < end && start < newEnd && original[start] == codes[start]) start++;
        if (cid) start -= start % 2;
        while (end > start && newEnd > start && original[end - 1] == codes[newEnd - 1]) { end--; newEnd--; }
        if (cid && end % 2 != 0) { end++; newEnd++; }
        if (text.SpacingAdjustments.Any(a => IsColumn(a) && a.Offset > start && a.Offset < end)) return null;
        var oldWidth = PdfTextAdvances.Measure(text, original.AsSpan(start, end - start), false, cid, text.RawFontSize, widths, text.Font.DefaultHorizontalWidth);
        var newWidth = PdfTextAdvances.Measure(text, codes.AsSpan(start, newEnd - start), false, cid, text.RawFontSize, widths, text.Font.DefaultHorizontalWidth);
        if (oldWidth is null || newWidth is null) return null;
        double difference = newWidth.Value - oldWidth.Value;
        var result = new List<TextSpacingAdjustment>(text.SpacingAdjustments.Count);
        foreach (var a in text.SpacingAdjustments)
        {
            if (a.Offset > start && a.Offset < end && newEnd != end)
            {
                difference += a.Amount;
                dropsKerning = true;
                continue;
            }
            bool follows = a.Offset >= end && a.Offset != 0;
            int offset = follows ? a.Offset + newEnd - end : a.Offset;
            double amount = a.Amount;
            if (follows && IsColumn(a))
            {
                // An answer wider than its cell still needs a gap before the next run.
                if (amount + difference < 0)
                {
                    amount += difference;
                    difference = 0;
                }
                else
                {
                    // On an approved layout change, consume surplus gap before pushing other columns.
                    difference -= columnGap - amount;
                    amount = columnGap;
                    movesColumn = true;
                }
            }
            result.Add(new(offset, amount));
        }
        return result;
    }

    /// <summary>
    /// Motivos de recusa das imagens que o usuario alterou e que <b>nao</b> vao
    /// ser gravadas.
    /// </summary>
    /// <remarks>
    /// Existe porque <see cref="CollectDirtyPlans"/> descarta plano nao aplicavel
    /// (mesmo comportamento do texto, documentado no topo desta classe) — e um
    /// descarte silencioso de imagem e pior que o de texto: o usuario pediu
    /// "trocar o logo", o Save termina com sucesso e o logo continua o antigo.
    /// Quem chama isto e a interface, para avisar <b>antes</b> de salvar.
    /// </remarks>
    public static IReadOnlyList<string> CollectImageWarnings(IEnumerable<PageModel> pages)
    {
        if (pages is null)
        {
            return [];
        }

        var list = new List<string>();
        var all = pages.ToList();
        var shared = SharedXObjectCounts(all);

        foreach (var page in all)
        {
            foreach (var image in page.ImageObjects)
            {
                var plan = PlanFor(image, shared);
                if (plan is { CanApply: false, Warning: not null })
                {
                    list.Add(plan.Warning);
                }
            }

            foreach (var inserted in page.InsertedImageObjects)
            {
                // Apagado nao gera aviso: ele nao vai para o arquivo, entao nao ha
                // o que avisar sobre ele (mesma guarda do CollectDirtyPlans).
                if (inserted.IsDeleted)
                {
                    continue;
                }

                var plan = ImageEngine.PlanInsertion(inserted);
                if (plan is { CanApply: false, Warning: not null })
                {
                    list.Add(plan.Warning);
                }
            }
        }

        return list;
    }

    /// <summary>
    /// Quantas vezes o XObject desta imagem e desenhado no documento inteiro.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Existe para a interface poder perguntar antes de trocar (S14d).</b>
    /// <c>ReplaceImageCommand</c> recebe o numero em vez de conta-lo, porque tem
    /// uma imagem na mao e nao o documento; e a interface, que tem o documento,
    /// tambem nao pode contar por conta propria — seria uma <b>segunda</b>
    /// definicao de "XObject compartilhado", e a que vale e a da gravacao (esta).
    /// </para>
    /// <para>
    /// <b>Passar <c>1</c> "para simplificar" nao e inofensivo.</b> Com o numero
    /// errado o motor <i>nao</i> recusa a troca de um XObject compartilhado, e a
    /// gravacao — que conta de verdade — descarta o plano no Save. O usuario
    /// pediria "trocar o logo", o Save terminaria com sucesso e o logo
    /// continuaria o antigo, sem uma linha de aviso.
    /// </para>
    /// <para>
    /// <b>Imagem sem objeto indireto vale 1.</b> Inline e bloco novo nao
    /// compartilham XObject nenhum (nao tem), e devolver <c>0</c> faria a
    /// mensagem dizer "desenhado 0 vezes".
    /// </para>
    /// </remarks>
    public static int SharedReferenceCount(IEnumerable<PageModel> pages, ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(image);

        if (image.XObjectObjectNumber <= 0)
        {
            return 1;
        }

        return SharedXObjectCounts(pages).GetValueOrDefault(image.XObjectObjectNumber, 1);
    }

    /// <summary>
    /// Quantas vezes cada XObject de imagem e desenhado no documento inteiro.
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 2 da S14b.</b> Trocar um XObject e uma operacao global: se
    /// o mesmo objeto e desenhado em duas paginas, a troca atinge as duas. O
    /// numero sai do <b>modelo</b> (todas as paginas), nao da pagina corrente —
    /// contar so a pagina aberta daria 1 e a troca passaria em silencio.
    /// <para>
    /// <b>Imagem apagada nao conta como referencia.</b> O <c>Do</c> dela sai do
    /// content stream, entao o XObject deixa de ser desenhado ali. Contar a
    /// referencia neutralizada faria a troca da imagem <i>que sobrou</i> ser
    /// recusada como "compartilhada" — uma recusa falsa, e sem saida: o usuario
    /// nao teria como trocar a unica imagem que ainda esta na pagina.
    /// </para>
    /// </remarks>
    private static Dictionary<long, int> SharedXObjectCounts(IEnumerable<PageModel> pages)
    {
        var counts = new Dictionary<long, int>();
        foreach (var page in pages)
        {
            foreach (var image in page.ImageObjects)
            {
                if (image.XObjectObjectNumber <= 0 || image.IsDeleted)
                {
                    continue;
                }

                counts[image.XObjectObjectNumber] =
                    counts.GetValueOrDefault(image.XObjectObjectNumber) + 1;
            }
        }

        return counts;
    }

    private static ImageEditPlan? PlanFor(ImageObject image, Dictionary<long, int> shared)
    {
        if (image.IsDeleted)
        {
            return ImageEngine.PlanDeletion(image);
        }

        if (image.Replacement is not null)
        {
            var count = image.XObjectObjectNumber > 0
                ? shared.GetValueOrDefault(image.XObjectObjectNumber, 1)
                : 1;
            return ImageEngine.PlanReplacement(image, count);
        }

        if (image.IsMovedOrResized)
        {
            return ImageEngine.PlanTransform(image);
        }

        return null;
    }

    /// <summary>Insere os pixels com a transformação que leva a imagem unitária às coordenadas do PDF.</summary>
    public static TextEditPlan PlaceImage(int pageIndex, string id, ImageXObjectStream pixels, ModelMatrix placement)
    {
        var image = new ImageObject { PageIndex = pageIndex, Id = id, IsInserted = true,
            BoundingBox = placement.TransformBounds(new ModelBounds(0, 0, 1, 1)) };
        return Carrier(new(image, ImageEditKind.Insert, true, null) { Stream = pixels, LocalToPage = placement });
    }

    /// <summary>Encapsula uma operação de imagem no plano recebido pelo gravador.</summary>
    private static TextEditPlan Carrier(ImageEditPlan image) => new(
        TextEditLevel.Native,
        CanApply: true,
        NewText: string.Empty,
        State: EmptyState(image.Image),
        MissingGlyphs: [],
        Warning: image.Warning,
        Confidence: 1.0,
        EncodedBytes: [],
        EncodingKind: TextEncodingKind.Literal,
        MeasuredWidthPt: 0,
        AvailableWidthPt: 0,
        DropKerning: false,
        Image: image);

    private static TextEditState EmptyState(ImageObject image) => new(
        ObjectId: image.Id,
        SourceStreamId: image.SourceStreamId,
        OperatorRange: image.Range,
        FontBaseFont: null,
        FontWeight: 0,
        FontIsItalic: false,
        FontSize: 0,
        HorizScale: 100,
        Rise: 0,
        RotationDegrees: 0,
        BaselineX: 0,
        BaselineY: 0,
        FillColor: ModelColor.Black,
        FillColorUnresolved: false) { FormPath = image.FormPath };

    /// <summary>
    /// Verdadeiro quando ha pelo menos um objeto modificado ou um bloco novo com
    /// texto. Usado para habilitar o Save/SaveAs na UI (a gravacao em si confere
    /// a aplicabilidade).
    /// </summary>
    public static bool HasUnsavedEdits(IEnumerable<PageModel> pages)
    {
        if (pages is null)
        {
            return false;
        }

        foreach (var page in pages)
        {
            if (page.VectorPaths.Any(v => v.Appearance != VectorAppearance.Original)) return true;
            foreach (var obj in page.TextObjects)
            {
                if (obj.IsModified)
                {
                    return true;
                }
            }

            foreach (var inserted in page.InsertedTextObjects)
            {
                if (!string.IsNullOrWhiteSpace(inserted.CurrentText))
                {
                    return true;
                }
            }

            foreach (var image in page.ImageObjects)
            {
                if (image.IsModified)
                {
                    return true;
                }
            }

            if (page.InsertedImageObjects.Count > 0 || page.HasOverlayChanges)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reconstroi o pedido de insercao a partir do bloco novo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O bloco novo e autodescritivo.</b> Tudo o que a gravacao precisa
    /// (posicao, largura da caixa, familia, corpo, cor, alinhamento, entrelinha)
    /// ja esta no <see cref="TextObject"/>, o que dispensa guardar um pedido
    /// paralelo que poderia divergir do modelo — e divergir aqui significa gravar
    /// o texto em outro lugar.
    /// </para>
    /// <para>
    /// <b>A linha de base sai do topo da caixa.</b>
    /// <see cref="TextObject.BoundingBox"/> de um bloco novo e o retangulo que o
    /// usuario arrastou, no espaco da pagina: a primeira linha assenta
    /// <c>Top - ascent</c>, com a mesma fracao de ascendente que o
    /// <see cref="LayoutEngine"/> usa para medir altura de bloco (S13). Usar
    /// <c>Bottom</c> como base colocaria o texto <i>dentro</i> da caixa em vez de
    /// sobre a primeira linha dela.
    /// </para>
    /// </remarks>
    public static TextInsertionRequest InsertionRequestOf(TextObject inserted, TextStyleRequest? style = null)
    {
        ArgumentNullException.ThrowIfNull(inserted);

        var box = inserted.BoundingBox;
        var size = style?.FontSizePt ?? inserted.CurrentFontSize ?? 0;
        var baseline = box.Top - (size * LayoutEngine.AscentFactor);

        return new TextInsertionRequest(
            inserted.PageIndex,
            box.Left,
            baseline,
            box.Width,
            inserted.CurrentText,
            style?.FontFamily ?? inserted.CurrentFontFamily ?? string.Empty,
            size,
            style?.FillColor ?? inserted.CurrentFillColor ?? ModelColor.Black,
            inserted.TextAlignment,
            inserted.LineSpacing,
            style?.FillColor is null ? inserted.CurrentColorSpace : style.ColorSpace,
            style?.FontFamily is null ? inserted.CurrentFontFilePath : style.FontFilePath)
            { AvailablePageHeightPt = box.Top };
    }

    /// <summary>
    /// Caixas de tudo o que ja ocupa a pagina: o texto do arquivo, os blocos
    /// novos e as imagens. O proprio objeto tambem entra — o motor e o
    /// <see cref="LayoutEngine"/> descartam a caixa igual a dele.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Publico desde a S11c, e por um motivo especifico.</b> A previa do
    /// painel de estilo (<c>TextStylePlanner.Preview</c>) tem de prever
    /// <i>exatamente</i> o que vai acontecer no Salvar, e o Salvar passa por
    /// aqui: uma troca de corpo que invade o vizinho e recusada pelo motor por
    /// causa destas caixas. Se a UI montasse a propria lista, a previa diria
    /// "aplica" e o save recusaria — ou pior, aplicaria invadindo.
    /// </para>
    /// <para>
    /// Era <c>private</c> porque so este arquivo precisava dela. A alternativa
    /// era a UI reimplementar a mesma regra, o que a armadilha nº 8 da S09
    /// proibe. Uma visibilidade, zero mudanca de comportamento.
    /// </para>
    /// </remarks>
    public static List<ModelBounds> Obstacles(PageModel page)
    {
        var boxes = new PageEditObstacles(page);

        foreach (var text in page.TextObjects)
        {
            if (!text.IsDeleted)
            {
                boxes.Add(text.BoundingBox);
            }
        }

        foreach (var inserted in page.InsertedTextObjects)
        {
            if (!inserted.IsDeleted)
            {
                boxes.Add(inserted.BoundingBox);
            }
        }

        foreach (var image in page.ImageObjects.Concat(page.InsertedImageObjects))
        {
            // Imagem apagada nao ocupa a pagina: ela nao e desenhada no PDF
            // salvo. Conta-la como obstaculo faria o texto novo desviar de algo
            // que ja nao existe — o usuario apagaria a imagem e o texto
            // continuaria contornando o vazio.
            if (!image.IsDeleted)
            {
                boxes.Add(image.CurrentBounds);
            }
        }

        return boxes;
    }
}

internal sealed class PageEditObstacles(PageModel page) :
    List<ModelBounds>(page.TextObjects.Count + page.InsertedTextObjects.Count + page.ImageObjects.Count)
{
    private Dictionary<string, ParagraphBlock>? _paragraphs;
    public (double Width, double Step) OriginalParagraphLayout(TextObject text, double width)
    {
        if (!CanExtend(text)) return (width, 0);
        _paragraphs ??= ParagraphClusterer.GroupPageParagraphs(page)
            .SelectMany(block => block.Lines.Select(line => (line.Id, block))).ToDictionary(e => e.Id, e => e.block);
        if (!_paragraphs.TryGetValue(text.Id, out var paragraph) || paragraph.Lines.Count < 2) return (width, 0);
        var direction = ReadingDirection;
        double Start(TextObject t) => direction.X == 1 ? t.BoundingBox.Left : direction.X == -1 ? -t.BoundingBox.Right :
            direction.Y == 1 ? t.BoundingBox.Bottom : -t.BoundingBox.Top;
        double Baseline(TextObject t) => t.TransformMatrix.F + page.DisplayToPage.B * t.MoveOffset.X + page.DisplayToPage.D * t.MoveOffset.Y;
        var aligned = paragraph.Lines.Where(line => !line.IsInserted && Math.Abs(Start(line) - Start(text)) < text.FontSize * .6).ToList();
        if (aligned.Count < 2) return (width, 0);
        var maximum = aligned.Max(TextEngine.AvailableWidthAlongAdvance);
        var step = aligned.Select(line => Baseline(line) - Baseline(text)).Where(d => d > .6 * text.FontSize).DefaultIfEmpty(0).Min();
        return (AllowLineGrowth(text, width, maximum), step);
    }

    public ModelBounds DisplayBounds(ModelBounds nativeBounds, ModelPoint move)
    {
        page.DisplayToPage.TryInvert(out var toDisplay);
        var box = toDisplay.TransformBounds(nativeBounds);
        return box.Offset(move.X, move.Y);
    }

    public bool ExtendsBeyondPage(ModelBounds block) =>
        page.WidthPt > 0 && page.HeightPt > 0 && (block.Left < -.01 || block.Bottom < -.01 ||
            block.Right > page.WidthPt + .01 || block.Top > page.HeightPt + .01);

    private ModelPoint ReadingDirection => page.Rotation switch
    {
        90 => new(0, -1), 180 => new(-1, 0), 270 => new(0, 1), _ => new(1, 0)
    };

    private bool CanExtend(TextObject text) => !page.CropBox.IsEmpty && text.FormPath.Count == 0 &&
        !text.HasExplicitClip && text.WritingMode == WritingMode.Horizontal && text.TransformMatrix is { A: > 0, D: > 0 } m &&
        Math.Abs(m.B) < .0001 && Math.Abs(m.C) < .0001 && !page.TextObjects.Any(t => (int)t.TextRenderMode >= 4);

    private bool RoomBeside(TextObject text, double distance, bool before)
    {
        var box = text.BoundingBox;
        var dir = ReadingDirection;
        double dx = before ? -dir.X : dir.X, dy = before ? -dir.Y : dir.Y;
        var extra = dx != 0 ? new ModelBounds(dx > 0 ? box.Right : box.Left - distance, box.Bottom, distance, box.Height)
            : new ModelBounds(box.Left, dy > 0 ? box.Top : box.Bottom - distance, box.Width, distance);
        var visible = new ModelBounds(0, 0, page.WidthPt, page.HeightPt);
        if (!visible.Contains(extra.Left, extra.Bottom) || !visible.Contains(extra.Right, extra.Top) ||
            this.Any(obstacle => obstacle != box && extra.IntersectsWith(obstacle))) return false;
        return !page.VectorPaths.Any(path =>
        {
            if (path.Appearance.Deleted || path.IsClipping && !path.IsFilled && !path.IsStroked) return false;
            var b = path.EditedBounds;
            return extra.IntersectsWith(new ModelBounds(b.Left - .5, b.Bottom - .5, b.Width + 1, b.Height + 1)) &&
                   !InsideBackground(path, text, extra);
        });
    }

    private bool InsideBackground(VectorPath path, TextObject text, ModelBounds extension)
    {
        if (path.Source is not { IsAxisAlignedRectangle: true, HasExplicitClip: false, FormPath.Count: 0 } source ||
            !path.IsFilled || path.IsClipping || !text.OperatorRange.IsValid || text.FormPath.Count != 0) return false;
        if (source.StreamId == text.SourceStreamId)
        {
            if (source.Range.End > text.OperatorRange.Start) return false;
        }
        else
        {
            int background = -1, foreground = -1;
            for (int i = 0; i < page.ContentStreamIds.Count; i++)
            {
                if (page.ContentStreamIds[i] == source.StreamId) background = i;
                if (page.ContentStreamIds[i] == text.SourceStreamId) foreground = i;
            }
            if (background < 0 || foreground <= background) return false;
        }
        var box = path.EditedBounds;
        double inset = path.IsStroked ? 0.5 + path.LineWidth * Math.Max(1, Math.Max(double.Hypot(source.Ctm.A, source.Ctm.B),
            double.Hypot(source.Ctm.C, source.Ctm.D))) * Math.Max(path.Appearance.ScaleX, path.Appearance.ScaleY) / 2 : 0;
        bool Contains(ModelBounds area) => area.Left >= box.Left + inset && area.Bottom >= box.Bottom + inset &&
                                          area.Right <= box.Right - inset && area.Top <= box.Top - inset;
        return Contains(text.BoundingBox) && Contains(extension);
    }

    public TextObject PlaceListMarker(TextObject target, string next)
    {
        if (target.IsInserted || !target.CanMove || !CanExtend(target) || target.IsStyleModified) return target;
        var before = TextListMarker.Read(target.CurrentText);
        var after = TextListMarker.Read(next);
        if ((before.Length == 0 && after.Length == 0) || before.Start != after.Start ||
            target.CurrentText.AsSpan(before.Start + before.Length).SequenceEqual(next.AsSpan(after.Start + after.Length)) == false) return target;
        var scale = target.TransformMatrix.A;
        var oldWidth = TextEngine.DeclaredWidth(target, target.CurrentText, scale);
        var newWidth = TextEngine.DeclaredWidth(target, next, scale);
        if (newWidth - oldWidth is not double delta || Math.Abs(delta) < .001 || delta > 0 && !RoomBeside(target, delta, true))
            return target;
        var direction = ReadingDirection;
        return target.PreviewAtOffset(target.MoveOffset.Offset(-delta * direction.X, -delta * direction.Y));
    }

    public double AllowLineGrowth(TextObject text, double originalWidth, double targetWidth)
    {
        if (targetWidth <= originalWidth || text.NextShowUsesAdvance || !CanExtend(text)) return originalWidth;
        var growth = targetWidth - originalWidth;
        var direction = ReadingDirection;
        var shift = text.MoveOffset.X * direction.X + text.MoveOffset.Y * direction.Y;
        // The original right-side gap already accounts for overhang when a new marker hangs in the margin.
        var margin = shift < 0 && growth <= -shift + .001 ? 0 : 2;
        return RoomBeside(text, growth + margin, false) ? targetWidth : originalWidth;
    }
}
