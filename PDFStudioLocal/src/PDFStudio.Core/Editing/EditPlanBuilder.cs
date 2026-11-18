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
        IEnumerable<PageModel> pages, ITextEngine engine)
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

            foreach (var obj in page.TextObjects)
            {
                if (!obj.IsModified)
                {
                    continue;
                }

                var plan = engine.EditWithStyle(
                    obj, obj.CurrentText, TextStyleRequest.FromModel(obj), obstacles);
                if (plan.CanApply)
                {
                    plans.Add(plan);
                }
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
            }
        }

        return plans;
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

    /// <summary>
    /// Envolve um plano de imagem no plano que o writer recebe.
    /// </summary>
    /// <remarks>
    /// O plano de imagem nao tem texto, entao os campos de texto vao neutros de
    /// proposito. O que o writer le de um plano de imagem e apenas
    /// <c>Image</c> — manter os outros preenchidos com valores falsos seria
    /// pior que deixa-los vazios.
    /// </remarks>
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
        FillColorUnresolved: false);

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

            if (page.InsertedImageObjects.Count > 0 || page.Annotations.Count > 0 || page.FormFields.Any(f => f.IsModified))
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
    public static TextInsertionRequest InsertionRequestOf(TextObject inserted)
    {
        ArgumentNullException.ThrowIfNull(inserted);

        var box = inserted.BoundingBox;
        var size = inserted.CurrentFontSize ?? 0;
        var baseline = box.Top - (size * LayoutEngine.AscentFactor);

        return new TextInsertionRequest(
            inserted.PageIndex,
            box.Left,
            baseline,
            box.Width,
            inserted.CurrentText,
            inserted.CurrentFontFamily ?? string.Empty,
            size,
            inserted.CurrentFillColor ?? ModelColor.Black,
            inserted.TextAlignment,
            inserted.LineSpacing);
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
        var boxes = new List<ModelBounds>(
            page.TextObjects.Count + page.InsertedTextObjects.Count + page.ImageObjects.Count);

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

        foreach (var image in page.ImageObjects)
        {
            // Imagem apagada nao ocupa a pagina: ela nao e desenhada no PDF
            // salvo. Conta-la como obstaculo faria o texto novo desviar de algo
            // que ja nao existe — o usuario apagaria a imagem e o texto
            // continuaria contornando o vazio.
            if (!image.IsDeleted)
            {
                boxes.Add(image.BoundingBox);
            }
        }

        return boxes;
    }
}
