using PDFStudio.Security;
using System.IO.Compression;
using System.Text;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Outlines;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Grava <see cref="TextEditPlan"/>s no PDF por <b>incremental update</b>
/// (contrato §2, regra de ouro): copia o arquivo original byte a byte, anexa as
/// novas definicoes dos objetos tocados, escreve um novo <c>xref</c> + trailer
/// com <c>/Prev</c> apontando para o <c>startxref</c> anterior, e grava
/// atomicamente (<c>.tmp</c> + rename).
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que reusar o numero do objeto em vez de criar objeto novo?</b>
/// O incremental update permite redefinir um objeto com o mesmo numero numa
/// secao posterior; o xref mais recente vence. Ao reusar o numero do content
/// stream, a pagina (<c>/Contents C 0 R</c>), o <c>/Pages/Kids</c> e o
/// <c>/Catalog</c> continuam apontando para o mesmo numero e ficam
/// <b>byte-identicos</b> — nao ha cascata de redefinicao pagina → /Pages →
/// /Catalog. E a forma mais segura e minima de satisfazer o DoD "resto das
/// paginas byte-identico" e "nunca renumerar objetos existentes".
/// </para>
/// <para>
/// <b>S14 — a excecao que confirma a regra.</b> Embutir uma fonte exige
/// <b>criar</b> objetos: <c>/FontFile2</c>, <c>/FontDescriptor</c> e
/// <c>/Font</c>. Numeros novos saem de <c>max(objeto)+1</c>, entao nada
/// existente e renumerado; e o <c>/Resources</c> de quem desenha o texto e
/// redefinido <b>reusando o numero</b> quando ele e indireto. O unico caso que
/// redefinie a pagina e quando o <c>/Resources</c> e um dicionario <i>direto</i>
/// dentro dela — e ai a pagina e redefinida <b>sozinha</b>: <c>/Pages/Kids</c> e
/// <c>/Catalog</c> continuam apontando para o mesmo numero.
/// </para>
/// <para>
/// <b>Duas edicoes na mesma pagina = um content stream por salvamento.</b>
/// Planos que caem no mesmo content stream (mesmo numero de objeto) sao
/// combinados numa unica nova definicao (armadilha 7 da S12).
/// </para>
/// <para>
/// <b>Limites do MVP.</b> Rejeita com <see cref="NotSupportedException"/>
/// (mensagem clara, sem corromper): <c>/Encrypt</c>, <c>/Sig</c>,
/// <c>/Linearized</c>, <c>/ObjStm</c> (objetos comprimidos) e xref stream
/// (<c>/Type /XRef</c>). Suporta apenas xref tradicional e content streams
/// sem filtro ou <c>/FlateDecode</c> (o novo stream editado e gravado sem
/// filtro, com <c>/Length</c> correto).
/// </para>
/// </remarks>
public sealed partial class IncrementalPatchWriter : IPatchWriter
{
    /// <summary>Marcador do tamanho do stream, preenchido ao montar o objeto.</summary>
    private const string LengthPlaceholder = "@LENGTH@";

    /// <summary>Compatibilidade com <see cref="IPatchWriter"/> (so texto/imagem).</summary>
    public void Apply(string sourcePath, string outputPath, IReadOnlyList<TextEditPlan> plans) =>
        Apply(sourcePath, outputPath, plans, pageSequence: null);

    /// <param name="plans">Planos de texto e imagem (podem ser nenhum).</param>
    /// <param name="pages">
    /// Estado das paginas da sessao (S15). Quando ha operacao de pagina, a ordem
    /// final e as rotacoes sao escritas <b>na mesma atualizacao incremental</b>
    /// que o texto — separar em duas gravacoes faria a segunda reescrever offsets
    /// que a primeira acabou de produzir.
    /// </param>
    public void Apply(
        string sourcePath,
        string outputPath,
        IReadOnlyList<TextEditPlan> plans,
        PageSequence? pageSequence = null,
        bool permitirPerdaDeAssinatura = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(plans);
        var hasPageWork = pageSequence is not null && pageSequence.HasChanges;
        if (plans.Count == 0 && !hasPageWork)
        {
            throw new ArgumentException(
                "Pelo menos um plano de edicao ou uma operacao de pagina e necessario.",
                nameof(plans));
        }

        using var originalSource = new PatchSource(sourcePath);
        var sourceBytes = originalSource;

        // 1. Localiza o ultimo startxref (offset do ultimo xref) e o trailer.
        var lastXrefOffset = FindLastTrailerOffset(sourceBytes);

        // 2. Recusa features fora do MVP (lanca NotSupportedException).
        RejectUnsupportedFeatures(sourceBytes, permitirPerdaDeAssinatura);

        // 3. Mapa de objetos (numero -> offset, geracao) via cadeia /Prev.
        var objectMap = BuildObjectMap(sourceBytes, lastXrefOffset);
        if (objectMap.Count == 0)
        {
            throw new InvalidDataException("Nao foi possivel construir o mapa de objetos do PDF.");
        }

        var formCalls = new Dictionary<int, ContentEdit>();
        var sharedStreams = FindSharedPageStreams(sourceBytes, objectMap, plans);
        using var isolated = sharedStreams.Count > 0 || plans.Any(plan => plan.State.FormPath.Count > 0)
            ? PatchSource.CreateTemporary() : null;
        if (isolated is not null)
        {
            plans = IsolatePageContent(sourceBytes, objectMap, lastXrefOffset, plans, sharedStreams, formCalls, isolated.Stream);
            sourceBytes = isolated;
            lastXrefOffset = FindLastTrailerOffset(sourceBytes);
            objectMap = BuildObjectMap(sourceBytes, lastXrefOffset);
        }

        // 4. S14/S11b: fontes novas. Aloca numeros de objeto acima do maior
        //    existente e descobre onde cada recurso novo entra. Cobre as duas
        //    origens: troca de fonte de um trecho e bloco de texto novo.
        var allocator = new ObjectNumberAllocator(sourceBytes.HighestObject);
        var fonts = new FontPlanSet();
        CollectFontResources(plans, sourceBytes, objectMap, allocator, fonts);
        ApplyFontResourcesToOwners(sourceBytes, objectMap, fonts);

        // 4b. S14b: blocos de imagem novos. Mesma divisao em duas fases da
        //     fonte — primeiro aloca-se o XObject e escolhe-se o nome do
        //     recurso, depois monta-se o content stream, que precisa do nome.
        //     O nome tem de sair antes porque o content stream o cita
        //     (/PSI1 Do).
        var imageInsertions = CollectImageInsertions(plans, sourceBytes, objectMap, allocator);
        ApplyImageResourcesToOwners(sourceBytes, objectMap, fonts, imageInsertions);

        // 5. Agrupa os planos por content stream (numero do objeto) e monta
        //    os novos bytes de cada stream, combinando multiplas edicoes.
        var appended = new List<AppendedObject>();
        var editsByContent = BuildContentEdits(plans, sourceBytes, objectMap, fonts, formCalls, allocator, appended);

        // 5b. S11b: blocos de texto novo. Cada um ganha um content stream
        //     proprio, anexado ao /Contents da pagina — nenhum operador
        //     existente e tocado.
        foreach (var font in plans.Select(p => p.State.RecoveredFont).OfType<FontInfo>().DistinctBy(f => f.Reference))
            AddRecoveredCharacterMap(font, sourceBytes, objectMap, fonts, allocator, appended);
        var insertions = BuildInsertions(plans, sourceBytes, objectMap, allocator, fonts, appended);

        // 5d. S15: arvore de paginas. Roda DEPOIS das alocacoes de fonte e de
        //     imagem para que os numeros novos nao colidam com os delas — o
        //     alocador e compartilhado e sobe a cada pedido.
        var pagePlan = hasPageWork
            ? BuildPageTreePlan(sourceBytes, objectMap, pageSequence!, allocator, fonts.DictionaryPatches)
            : null;

        // O plano de pagina devolve dicionarios que ja partem dos remendos de
        // /Resources (leram o dicionario remendado), entao sobrescrever e correto
        // e junta os dois passe num so objeto anexado.
        if (pagePlan is not null)
        {
            foreach (var patch in pagePlan.DictionaryPatches)
            {
                fonts.DictionaryPatches[patch.Key] = patch.Value;
            }
        }

        // 6. Monta a lista de definicoes a anexar: streams + objetos de fonte +
        //    dicionarios redefinidos.
        foreach (var edit in editsByContent.Values)
        {
            appended.Add(new AppendedObject(edit.ContentObjectNumber, BuildContentStreamObject(edit)));
        }

        AppendImageInsertions(sourceBytes, objectMap, fonts, imageInsertions, allocator, appended);

        foreach (var insertion in insertions)
        {
            appended.Add(new AppendedObject(
                insertion.ContentObjectNumber,
                BuildStreamObject(
                    insertion.ContentObjectNumber,
                    $"<< /Length {LengthPlaceholder} >>",
                    insertion.StreamBytes)));
        }

        foreach (var font in fonts.ByKey.Values)
        {
            if (font.PositioningOnly)
            {
                appended.Add(new AppendedObject(font.FontObjectNumber,
                    BuildDictionaryObject(font.FontObjectNumber, SearchableFontDictionary)));
                continue;
            }
            appended.Add(new AppendedObject(
                font.FontFileObjectNumber, BuildFontFileObject(font.FontFileObjectNumber, font.Font.FontFile)));
            appended.Add(new AppendedObject(
                font.DescriptorObjectNumber,
                BuildDictionaryObject(
                    font.DescriptorObjectNumber,
                    font.Font.BuildDescriptorDictionary(font.FontFileObjectNumber))));
            if (font.DescendantNumber != 0) AddUnicodeFontObjects(font, appended);
            else appended.Add(new AppendedObject(font.FontObjectNumber, BuildDictionaryObject(
                font.FontObjectNumber, font.Font.BuildFontDictionary(font.DescriptorObjectNumber))));
        }

        foreach (var patch in fonts.DictionaryPatches)
        {
            appended.Add(new AppendedObject(
                patch.Key, BuildDictionaryObject(patch.Key, patch.Value)));
        }

        // 6b. S15: objetos novos da arvore de paginas (duplicata, content stream
        //     copiado, pagina em branco). O /Length do stream copiado ja vem
        //     correto do original — os bytes sao os mesmos.
        if (pagePlan is not null)
        {
            foreach (var item in pagePlan.NewObjects)
            {
                appended.Add(new AppendedObject(
                    item.ObjectNumber,
                    item.Data is null
                        ? BuildDictionaryObject(item.ObjectNumber, item.Dictionary)
                        : BuildStreamObject(item.ObjectNumber, item.Dictionary, item.Data)));
            }
        }

        // 7. Copia o original inteiro (prefixo byte-identico) e anexa tudo.
        PublishOutput(outputPath, sourceBytes, objectMap, appended, lastXrefOffset);
    }

    // ===================================================================
    //  Fase 4 — anotações (/Annots + aparência visual) e /Outlines
    // ===================================================================

    private const string OverlayFontDictionary =
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>";

    private const string HighlightExtGStateDictionary =
        "<< /Type /ExtGState /ca 0.35 /CA 0.35 >>";

    private const string WatermarkExtGStateDictionary =
        "<< /Type /ExtGState /ca 0.22 /CA 0.22 >>";

    /// <summary>
    /// Grava anotações/marcações da sessão (destaques, notas, carimbos, marca d'água,
    /// cabeçalho/rodapé, Bates) e opcionalmente atualiza a árvore de marcadores (<c>/Outlines</c>)
    /// no catálogo em um único incremental update.
    /// </summary>
    public void ApplyPageOverlaysAndOutlines(
        string sourcePath,
        string outputPath,
        IReadOnlyList<PageModel> pages,
        IReadOnlyList<PdfBookmarkNode>? bookmarks = null,
        bool writeOutlines = false,
        bool permitirPerdaDeAssinatura = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(pages);

        var targetPages = pages.Where(p => p.HasOverlayChanges).ToList();
        if (targetPages.Count == 0 && !writeOutlines)
        {
            return;
        }

        using var sourceBytes = new PatchSource(sourcePath);
        var lastXrefOffset = FindLastTrailerOffset(sourceBytes);
        RejectUnsupportedFeatures(sourceBytes, permitirPerdaDeAssinatura);

        var objectMap = BuildObjectMap(sourceBytes, lastXrefOffset);
        if (objectMap.Count == 0)
        {
            throw new InvalidDataException("Nao foi possivel construir o mapa de objetos do PDF.");
        }

        var allocator = new ObjectNumberAllocator(sourceBytes.HighestObject);
        var fonts = new FontPlanSet();
        var appended = new List<AppendedObject>();
        var newWidgets = new List<(int Number, PdfFormField Field, int Page, int Appearance, int? Off)>();
        var updatedLockOwners = new HashSet<int>();
        var updatedChoiceOwners = new HashSet<int>();
        string SetChoiceCopy(string dictionary, ChoiceCopyRule? rule)
        {
            var actions = PdfDictionaryText.FindTopLevelKey(dictionary, "AA") < 0 ? "<< >>" :
                SubDictionary(dictionary, "AA", n => PendingDictionary(sourceBytes, objectMap, fonts, n) ??
                    throw new InvalidDataException("Ações do campo ausentes."));
            actions = rule == null ? PdfDictionaryText.RemoveEntry(actions, "K") :
                SetDictEntryValue(actions, "K", AcroFormEngine.SelectionAction(rule));
            return SetDictEntryValue(dictionary, "AA", actions);
        }
        string SetSignatureLock(string dictionary, SignatureFieldLock? rule)
        {
            if (rule is null) return PdfDictionaryText.RemoveEntry(dictionary, "Lock");
            var (root, _) = ReadRootAndInfo(sourceBytes);
            var catalog = PendingDictionary(sourceBytes, objectMap, fonts, root) ?? throw new InvalidDataException("Catálogo ausente.");
            var updated = AcroFormEngine.EnsureFieldLockVersion(catalog, sourceBytes.Read(0, Math.Min(1024, sourceBytes.Length)));
            if (updated != catalog) fonts.DictionaryPatches[root] = updated;
            int number = allocator.Next();
            appended.Add(new(number, BuildDictionaryObject(number,
                $"<< /Type /SigFieldLock {AcroFormEngine.FieldLockEntries(rule)} >>")));
            return SetDictEntryValue(dictionary, "Lock", PdfDictionaryText.Reference(number));
        }
        var flattenedWidgetObjNumbers = new HashSet<int>();

        if (targetPages.Count > 0)
        {
            var fontObjectNumber = allocator.Next();
            var hlGsObjectNumber = allocator.Next();
            var wmGsObjectNumber = allocator.Next();

            appended.Add(new AppendedObject(fontObjectNumber, BuildDictionaryObject(fontObjectNumber, OverlayFontDictionary)));
            appended.Add(new AppendedObject(hlGsObjectNumber, BuildDictionaryObject(hlGsObjectNumber, HighlightExtGStateDictionary)));
            appended.Add(new AppendedObject(wmGsObjectNumber, BuildDictionaryObject(wmGsObjectNumber, WatermarkExtGStateDictionary)));

            foreach (var page in targetPages)
            {
                var pageObjectNumber = ResolvePageObjectNumber(sourceBytes, objectMap, page.PageIndex);
                if (pageObjectNumber < 0)
                {
                    continue;
                }

                var flattenedFields = page.FormFields.Where(f => f.IsFlattened).ToList();
                var modifiedInteractive = page.FormFields.Where(f => !f.IsFlattened && f.IsModified).ToList();
                var permanent = page.Annotations.Where(a => !PdfAnnotationEngine.IsInteractiveCommentAnnotation(a.Kind)).ToArray();
                var needsContentStream = permanent.Length > 0 || flattenedFields.Count > 0;

                var displayFrameCm = ResolveDisplayFrameCm(sourceBytes, objectMap, pageObjectNumber);
                if (needsContentStream)
                {
                    var owner = LocateOwnerResources(sourceBytes, objectMap, fonts, pageObjectNumber, pageObjectNumber);
                    var fontName = string.Empty;
                    var hlGsName = string.Empty;
                    var wmGsName = string.Empty;

                    var resourcesDict = InsertNamedResourceEntries(
                        sourceBytes,
                        objectMap,
                        fonts,
                        owner.ResourcesDict,
                        subKey: "Font",
                        prefix: "PSF",
                        [fontObjectNumber],
                        (_, chosen) => fontName = chosen);

                    if (permanent.Length > 0)
                    {
                        resourcesDict = InsertNamedResourceEntries(
                            sourceBytes,
                            objectMap,
                            fonts,
                            resourcesDict,
                            subKey: "ExtGState",
                            prefix: "PSGS",
                            [hlGsObjectNumber, wmGsObjectNumber],
                            (index, chosen) =>
                            {
                                if (index == 0) hlGsName = chosen;
                                else wmGsName = chosen;
                            });
                    }

                    var flatBytes = flattenedFields.Count == 0 ? null : FlattenWidgetAppearances(sourceBytes,
                        objectMap, fonts, flattenedFields, allocator, appended, ref resourcesDict);
                    WriteOwnerResources(fonts, owner, pageObjectNumber, resourcesDict);

                    for (var first = 0; first < permanent.Length;)
                    {
                        bool bates = permanent[first].Kind == PdfAnnotationKind.BatesNumber;
                        int end = first + 1;
                        while (end < permanent.Length && (permanent[end].Kind == PdfAnnotationKind.BatesNumber) == bates) end++;
                        var overlayBytes = PdfAnnotationEngine.BuildOverlayContentStream(
                            permanent[first..end],
                            fontName,
                            hlGsName,
                            wmGsName,
                            displayFrameCm);

                        var contentObjectNumber = allocator.Next();
                        var mark = bates ? " /PDFStudioMark /Bates" : string.Empty;
                        appended.Add(new AppendedObject(
                            contentObjectNumber,
                            BuildStreamObject(contentObjectNumber, $"<< /Length {LengthPlaceholder}{mark} >>", overlayBytes)));
                        AddContentReference(sourceBytes, objectMap, fonts, pageObjectNumber, contentObjectNumber, allocator, appended, isolateAppearance: true);
                        first = end;
                    }

                    if (flatBytes is not null)
                    {
                        var flatContentObj = allocator.Next();
                        appended.Add(new AppendedObject(
                            flatContentObj,
                            BuildStreamObject(flatContentObj, $"<< /Length {LengthPlaceholder} >>", flatBytes)));
                        AddContentReference(sourceBytes, objectMap, fonts, pageObjectNumber, flatContentObj, allocator, appended, isolateAppearance: true);

                        foreach (var ff in flattenedFields)
                        {
                            if (ff.WidgetObjectNumber > 0)
                            {
                                flattenedWidgetObjNumbers.Add(ff.WidgetObjectNumber);
                            }
                        }
                    }
                }

                var pageAnnotNumbers = new List<int>();
                var (rotation, crop) = ResolvePageRotationAndBox(sourceBytes, objectMap, pageObjectNumber);
                var frame = ModelMatrix.DisplayToPage(crop, rotation);
                foreach (var ann in page.Annotations.Where(a => PdfAnnotationEngine.IsInteractiveCommentAnnotation(a.Kind))
                    .Concat(page.ExistingComments.Where(a => !a.Removed && (a.TextChanged || a.MetadataChanged || a.PopupMoved || a.EditedInk != null))))
                {
                    int? retainedInkAppearance = null;
                    var annDict = ann.SourceObject > 0
                        ? PendingDictionary(sourceBytes, objectMap, fonts, ann.SourceObject) ??
                            throw new InvalidDataException("O comentário original está ausente.")
                        : PdfAnnotationEngine.BuildAnnotationDictionary(ann, frame)!;
                    int parent = ann.SourceObject > 0 ? ann.SourceObject : allocator.Next();
                    if (ann.SourceObject == 0) pageAnnotNumbers.Add(parent);
                    bool parentModified = ann.SourceObject == 0;
                    if (ann.PopupMoved && ann.PopupBounds is { } popupBounds)
                    {
                        var box = frame.TransformBounds(popupBounds);
                        string rect = $"[{Num(box.Left)} {Num(box.Bottom)} {Num(box.Right)} {Num(box.Top)}]";
                        if (ann.PopupObject > 0)
                        {
                            var popup = PendingDictionary(sourceBytes, objectMap, fonts, ann.PopupObject)
                                ?? throw new InvalidDataException("A janela original do comentário está ausente.");
                            fonts.DictionaryPatches[ann.PopupObject] = SetDictEntryValue(popup, "Rect", rect);
                        }
                        else
                        {
                            int child = allocator.Next();
                            string parentRef = PdfDictionaryText.ReferenceWithGeneration(parent, ann.SourceGeneration);
                            string pageRef = PdfDictionaryText.ReferenceWithGeneration(pageObjectNumber, objectMap[pageObjectNumber].gen);
                            string open = ann.PopupInitiallyOpen ? "true" : "false";
                            string popup = $"<< /Type /Annot /Subtype /Popup /Parent {parentRef} /P {pageRef} /Rect {rect} /Open {open} >>";
                            appended.Add(new AppendedObject(child, BuildDictionaryObject(child, popup)));
                            pageAnnotNumbers.Add(child);
                            annDict = SetDictEntryValue(annDict, "Popup", $"{child} 0 R");
                            parentModified = true;
                        }
                    }
                    if (ann.SourceObject > 0)
                    {
                        if (!objectMap.TryGetValue(ann.SourceObject, out var entry) || entry.gen != ann.SourceGeneration)
                            throw new InvalidDataException("A referência do comentário mudou.");
                        if (ann.Author != ann.OriginalAuthor) { annDict = SetDictEntryValue(annDict, "T", PdfDictionaryText.TextString(ann.Author)); parentModified = true; }
                        if (ann.Subject != ann.OriginalSubject) { annDict = SetDictEntryValue(annDict, "Subj", PdfDictionaryText.TextString(ann.Subject)); parentModified = true; }
                        if (ann.TextChanged)
                        {
                            annDict = SetDictEntryValue(PdfDictionaryText.RemoveEntry(annDict, "RC"), "Contents", PdfDictionaryText.TextString(ann.Text));
                            parentModified = true;
                        }
                        if (ann.EditedInk != null)
                        {
                            parentModified = true;
                            var b = frame.TransformBounds(ann.Bounds);
                            if (ann.Kind == PdfAnnotationKind.StickyNote)
                            {
                                foreach (var key in new[] { "InkList", "AP", "AS", "BS", "Border", "Rotate" })
                                    annDict = PdfDictionaryText.RemoveEntry(annDict, key);
                                annDict = SetDictEntryValue(SetDictEntryValue(annDict,"Subtype","/Text"),"Name","/Comment");
                                fonts.DictionaryPatches[ann.SourceObject] = SetDictEntryValue(annDict,"Rect",
                                    $"[{Num(b.Left)} {Num(b.Bottom)} {Num(b.Right)} {Num(b.Top)}]");
                                continue;
                            }
                            retainedInkAppearance = ClipInkAppearance(ann, annDict, b, frame, sourceBytes, objectMap, fonts, allocator, appended);
                            annDict = SetDictEntryValue(annDict, "Rect", $"[{Num(b.Left)} {Num(b.Bottom)} {Num(b.Right)} {Num(b.Top)}]");
                            annDict = SetDictEntryValue(annDict, "InkList", PdfAnnotationEngine.InkList(ann, frame));
                        }
                        else if (!ann.TextChanged || ann.Kind != PdfAnnotationKind.FreeText)
                        { if (parentModified) fonts.DictionaryPatches[ann.SourceObject] = annDict; continue; }
                    }
                    var rectangle = frame.TransformBounds(ann.Bounds);
                    var appearanceRotation = ann.SourceObject > 0 ? ann.AppearanceRotation : rotation;
                    var appearance = ann.Kind == PdfAnnotationKind.FreeText
                        ? AddWidgetAppearance(new PdfFormField { PageIndex = ann.PageIndex, Name = ann.Id,
                            Kind = PdfFormFieldKind.TextField, Bounds = rectangle, Value = ann.Text, IsMultiline = true,
                            TextSize = ann.FontSizePt, TextColor = ann.Color, BorderWidth = 0,
                            SourceFont = ann.TextFont, TextFont = ann.TextFont?.BaseFont ?? "Helvetica", TextAlignment = ann.Alignment,
                            BackgroundColor = ann.Background, AppearanceRotation = appearanceRotation },
                            null, sourceBytes, objectMap, allocator, appended, fonts, false, ann.Opacity)
                        : retainedInkAppearance ?? AddMarkupAppearance(ann, rectangle, displayFrameCm, fontObjectNumber, allocator, appended);
                    annDict = SetDictEntryValue(annDict, "AP", $"<< /N {appearance} 0 R >>");
                    if (ann.Kind == PdfAnnotationKind.FreeText && appearanceRotation != 0)
                        annDict = SetDictEntryValue(annDict, "Rotate", Num(appearanceRotation));
                    annDict = SetDictEntryValue(annDict, "P", PdfDictionaryText.ReferenceWithGeneration(pageObjectNumber, objectMap[pageObjectNumber].gen));
                    if (ann.SourceObject > 0) { fonts.DictionaryPatches[ann.SourceObject] = annDict; continue; }
                    appended.Add(new AppendedObject(parent, BuildDictionaryObject(parent, annDict)));
                }

                foreach (var field in modifiedInteractive)
                {
                    if (!field.IsNew && field.ChoiceCopy != field.OriginalChoiceCopy)
                    {
                        int owner = field.ParentFieldObjectNumber > 0 ? field.ParentFieldObjectNumber : field.WidgetObjectNumber;
                        if (updatedChoiceOwners.Add(owner))
                        {
                            var dictionary = PendingDictionary(sourceBytes, objectMap, fonts, owner) ??
                                throw new InvalidDataException("Campo de escolha ausente.");
                            fonts.DictionaryPatches[owner] = SetChoiceCopy(dictionary, field.ChoiceCopy);
                        }
                        if (!field.HasModifiedAnswer) continue;
                    }
                    if (!field.IsNew && field.Kind == PdfFormFieldKind.SignatureField && field.SignatureLock != field.OriginalSignatureLock)
                    {
                        int owner = field.ParentFieldObjectNumber > 0 ? field.ParentFieldObjectNumber : field.WidgetObjectNumber;
                        if (updatedLockOwners.Add(owner))
                        {
                            var dictionary = PendingDictionary(sourceBytes, objectMap, fonts, owner)
                                ?? throw new InvalidDataException("Campo de assinatura ausente.");
                            fonts.DictionaryPatches[owner] = SetSignatureLock(dictionary, field.SignatureLock);
                        }
                        if (owner != field.WidgetObjectNumber && PendingDictionary(sourceBytes, objectMap, fonts, field.WidgetObjectNumber) is { } widget &&
                            PdfDictionaryText.FindTopLevelKey(widget, "Lock") >= 0)
                            fonts.DictionaryPatches[field.WidgetObjectNumber] = PdfDictionaryText.RemoveEntry(widget, "Lock");
                        continue;
                    }
                    int AddAppearance(bool? state)
                    {
                        return AddWidgetAppearance(field, state, sourceBytes, objectMap, allocator, appended, fonts);
                    }
                    // Existing button faces may contain the designer's artwork.
                    var keepAppearance = field.IsToggle && !field.IsNew && field.HasStateAppearances;
                    var apObjNum = keepAppearance ? 0 : AddAppearance(field.IsToggle ? true : null);
                    int? offAppearance = !keepAppearance && field.IsToggle ? AddAppearance(false) : null;

                    if (field.IsNew)
                    {
                        var widgetObjNum = allocator.Next();
                        pageAnnotNumbers.Add(widgetObjNum);
                        newWidgets.Add((widgetObjNum, field, pageObjectNumber, apObjNum, offAppearance));
                    }
                    else if (objectMap.ContainsKey(field.WidgetObjectNumber))
                    {
                        var wDict = PendingDictionary(sourceBytes, objectMap, fonts, field.WidgetObjectNumber);
                        if (wDict is not null)
                        {
                            if (!keepAppearance)
                            {
                                if (field.Barcode is { } type && PdfDictionaryText.FindTopLevelKey(wDict, "PSBarcodeSources") >= 0)
                                    wDict = SetDictEntryValue(wDict, "PMD", PaperBarcode.Parameters(field, type));
                                var appearance = offAppearance.HasValue
                                    ? $"<< /Off {offAppearance} 0 R /{field.OnState} {apObjNum} 0 R >>"
                                    : PdfDictionaryText.Reference(apObjNum);
                                wDict = SetDictEntryValue(wDict, "AP", $"<< /N {appearance} >>");
                            }
                            if (field.IsToggle)
                            {
                                var state = field.IsChecked ? "/" + field.OnState : "/Off";
                                wDict = SetDictEntryValue(wDict, "AS", state);
                                if (field.ParentFieldObjectNumber <= 0)
                                {
                                    wDict = SetDictEntryValue(wDict, "V", state);
                                }
                            }
                            else if (field.ParentFieldObjectNumber <= 0)
                            {
                                wDict = field.IsChoice ? AcroFormEngine.WriteChoiceValue(wDict, field) :
                                    SetDictEntryValue(wDict, "V", PdfDictionaryText.TextString(field.Value));
                                if (field.IsRichText && field.RichValue != null)
                                    wDict = SetDictEntryValue(wDict, "RV", PdfDictionaryText.TextString(field.RichValue));
                            }

                            if (field.ParentFieldObjectNumber > 0)
                            {
                                wDict = PdfDictionaryText.RemoveEntry(wDict, "V");
                                if (field.IsRichText) wDict = PdfDictionaryText.RemoveEntry(wDict, "RV");
                                if (field.IsChoice) wDict = PdfDictionaryText.RemoveEntry(wDict, "I");
                            }
                            fonts.DictionaryPatches[field.WidgetObjectNumber] = wDict;
                        }

                        if (field.ParentFieldObjectNumber > 0 && objectMap.ContainsKey(field.ParentFieldObjectNumber))
                        {
                            var pDict = PendingDictionary(sourceBytes, objectMap, fonts, field.ParentFieldObjectNumber);
                            if (pDict is not null)
                            {
                                var vTok = field.IsToggle
                                    ? "/" + field.Value
                                    : PdfDictionaryText.TextString(field.Value);
                                fonts.DictionaryPatches[field.ParentFieldObjectNumber] = field.IsChoice ?
                                    AcroFormEngine.WriteChoiceValue(pDict, field) : SetDictEntryValue(pDict, "V", vTok);
                                if (field.IsRichText && field.RichValue != null)
                                    fonts.DictionaryPatches[field.ParentFieldObjectNumber] = SetDictEntryValue(
                                        fonts.DictionaryPatches[field.ParentFieldObjectNumber], "RV", PdfDictionaryText.TextString(field.RichValue));
                            }
                        }
                    }
                }

                if (pageAnnotNumbers.Count > 0)
                {
                    AddAnnotReferences(sourceBytes, objectMap, fonts, pageObjectNumber, pageAnnotNumbers);
                }

                var removed = flattenedFields.Where(f => f.WidgetObjectNumber > 0).Select(f => f.WidgetObjectNumber).ToHashSet();
                foreach (var comment in page.ExistingComments.Where(a => a.Removed))
                {
                    if (!objectMap.TryGetValue(comment.SourceObject, out var entry) || entry.gen != comment.SourceGeneration)
                        throw new InvalidDataException("A referência do comentário mudou desde a abertura do PDF.");
                    removed.Add(comment.SourceObject);
                    if (comment.PopupObject > 0) removed.Add(comment.PopupObject);
                }
                if (removed.Count > 0) RemoveAnnotReferences(sourceBytes, objectMap, fonts, pageObjectNumber, removed);
            }
        }

        foreach (var font in fonts.ByKey.Values)
        {
            appended.Add(new(font.FontFileObjectNumber, BuildFontFileObject(font.FontFileObjectNumber, font.Font.FontFile)));
            appended.Add(new(font.DescriptorObjectNumber, BuildDictionaryObject(font.DescriptorObjectNumber,
                font.Font.BuildDescriptorDictionary(font.FontFileObjectNumber))));
            AddUnicodeFontObjects(font, appended);
        }

        if (newWidgets.Count > 0 || flattenedWidgetObjNumbers.Count > 0)
        {
            var formFont = -1;
            if (newWidgets.Count > 0)
            {
                formFont = allocator.Next();
                appended.Add(new(formFont, BuildDictionaryObject(formFont,
                    "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")));
            }
            var defaultFont = PatchCatalogAcroForm(
                sourceBytes,
                objectMap,
                fonts,
                newWidgets.Select(w => w.Number).ToArray(),
                flattenedWidgetObjNumbers,
                formFont, newWidgets.Any(w => w.Field.Barcode.HasValue),
                newWidgets.Where(w => w.Field.BarcodeSources.Count > 0).Select(w => w.Number).ToArray());
            foreach (var w in newWidgets)
            {
                var dictionary = AcroFormEngine.BuildNewWidgetDictionary(w.Field, w.Page, w.Appearance, w.Off,
                    defaultFont, objectMap[w.Page].gen);
                if (w.Field.SignatureLock != null) dictionary = SetSignatureLock(dictionary, w.Field.SignatureLock);
                if (w.Field.ChoiceCopy != null) dictionary = SetChoiceCopy(dictionary, w.Field.ChoiceCopy);
                appended.Add(new(w.Number, BuildDictionaryObject(w.Number, dictionary)));
            }
        }

        if (writeOutlines)
        {
            var pagesRoot = ReadPagesRoot(sourceBytes, objectMap);
            var tree = PdfPageTree.Read(pagesRoot, new SourceObjectReader(sourceBytes, objectMap, null));
            var (outlinesRootObj, outlineObjects) = PdfOutlineEngine.BuildOutlines(
                bookmarks ?? [],
                tree.PageOrder,
                allocator.Next,
                number => objectMap.TryGetValue(number, out var reference) ? reference.gen : null);

            foreach (var obj in outlineObjects)
            {
                appended.Add(new AppendedObject(obj.ObjectNumber, BuildDictionaryObject(obj.ObjectNumber, obj.Dictionary)));
            }

            var (rootObjNum, _) = ReadRootAndInfo(sourceBytes);
            if (rootObjNum > 0 && objectMap.ContainsKey(rootObjNum))
            {
                var catalogDict = PendingDictionary(sourceBytes, objectMap, fonts, rootObjNum)
                    ?? throw new InvalidDataException("Catálogo do documento sem dicionário legível.");
                var at = PdfDictionaryText.FindTopLevelKey(catalogDict, "Outlines");
                var refText = PdfDictionaryText.Reference(outlinesRootObj);
                string updatedCatalog;
                if (at < 0)
                {
                    updatedCatalog = PdfDictionaryText.InsertEntry(
                        catalogDict,
                        PdfDictionaryText.EndOfDictionary(catalogDict, 0),
                        "Outlines",
                        refText);
                }
                else
                {
                    var valStart = PdfDictionaryText.SkipWhitespace(catalogDict, at);
                    var valEnd = PdfDictionaryText.SkipValue(catalogDict, valStart);
                    updatedCatalog = ReplaceRange(catalogDict, valStart, valEnd, refText);
                }

                fonts.DictionaryPatches[rootObjNum] = updatedCatalog;
            }
        }

        foreach (var patch in fonts.DictionaryPatches)
        {
            appended.Add(new AppendedObject(patch.Key, BuildDictionaryObject(patch.Key, patch.Value)));
        }

        PublishOutput(outputPath, sourceBytes, objectMap, appended, lastXrefOffset);
    }

    private static void AddAnnotReferences(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        int pageObjectNumber,
        IReadOnlyList<int> annotObjectNumbers)
    {
        var dict = PendingDictionary(sourceBytes, objectMap, fonts, pageObjectNumber)
            ?? throw new InvalidDataException($"Pagina {pageObjectNumber} sem dicionario.");

        var joinedRefs = string.Join(' ', annotObjectNumbers.Select(n => PdfDictionaryText.Reference(n)));
        var at = PdfDictionaryText.FindTopLevelKey(dict, "Annots");

        string updated;
        if (at < 0)
        {
            updated = PdfDictionaryText.InsertEntry(
                dict,
                PdfDictionaryText.EndOfDictionary(dict, 0),
                "Annots",
                $"[{joinedRefs}]");
        }
        else
        {
            var valueAt = PdfDictionaryText.SkipWhitespace(dict, at);
            var valueEnd = PdfDictionaryText.SkipValue(dict, valueAt);
            var existing = dict[valueAt..valueEnd].Trim();

            string newValue;
            if (existing.StartsWith('['))
            {
                newValue = existing[..existing.LastIndexOf(']')].TrimEnd() + " " + joinedRefs + "]";
            }
            else
            {
                var indirect = PdfDictionaryText.ReadReference(dict, valueAt);
                if (indirect.objNum > 0 && objectMap.TryGetValue(indirect.objNum, out var entry))
                {
                    var raw = Encoding.Latin1.GetString(ReadObjectBytes(sourceBytes, entry.offset));
                    var lb = raw.IndexOf('[');
                    var rb = raw.LastIndexOf(']');
                    if (lb >= 0 && rb > lb)
                    {
                        var inner = raw[(lb + 1)..rb].Trim();
                        newValue = string.IsNullOrEmpty(inner)
                            ? $"[{joinedRefs}]"
                            : $"[{inner} {joinedRefs}]";
                    }
                    else
                    {
                        newValue = $"[{joinedRefs}]";
                    }
                }
                else
                {
                    newValue = $"[{joinedRefs}]";
                }
            }

            updated = ReplaceRange(dict, valueAt, valueEnd, newValue);
        }

        fonts.DictionaryPatches[pageObjectNumber] = updated;
    }

    private static string SetDictEntryValue(string dict, string key, string value)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0)
        {
            return PdfDictionaryText.InsertEntry(
                dict,
                PdfDictionaryText.EndOfDictionary(dict, 0),
                key,
                value);
        }

        var valueAt = PdfDictionaryText.SkipWhitespace(dict, at);
        var valueEnd = PdfDictionaryText.SkipValue(dict, valueAt);
        return ReplaceRange(dict, valueAt, valueEnd, value);
    }

    private static void RemoveAnnotReferences(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        int pageObjectNumber,
        HashSet<int> objNumsToRemove)
    {
        var dict = PendingDictionary(sourceBytes, objectMap, fonts, pageObjectNumber);
        if (dict is null) return;

        if (PdfDictionaryText.FindTopLevelKey(dict, "Annots") < 0) return;
        var entries = RemainingArrayEntries(sourceBytes, objectMap, dict, "Annots", objNumsToRemove);
        fonts.DictionaryPatches[pageObjectNumber] = SetDictEntryValue(dict, "Annots", "[" + string.Join(' ', entries) + "]");
    }

    private static string PatchCatalogAcroForm(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        IReadOnlyList<int> newFieldObjNumbers,
        HashSet<int> flattenedObjNumbers,
        int helvFontObjNumber, bool addBarcode, IReadOnlyList<int> calculated)
    {
        var (rootObjNum, _) = ReadRootAndInfo(sourceBytes);
        if (rootObjNum <= 0 || !objectMap.ContainsKey(rootObjNum))
        {
            throw new InvalidDataException("Catálogo de formulário ausente.");
        }

        var catalogDict = PendingDictionary(sourceBytes, objectMap, fonts, rootObjNum);
        if (catalogDict is null) throw new InvalidDataException("Catálogo de formulário ilegível.");

        var afAt = PdfDictionaryText.FindTopLevelKey(catalogDict, "AcroForm");
        var acroDict = "<< >>";
        var acroObjNum = -1;

        if (afAt >= 0)
        {
            var valAt = PdfDictionaryText.SkipWhitespace(catalogDict, afAt);
            if (PdfDictionaryText.IsDirectDictionary(catalogDict, valAt))
            {
                acroDict = PdfDictionaryText.ReadBalancedDictionary(catalogDict, valAt) ?? "<< >>";
            }
            else
            {
                var rf = PdfDictionaryText.ReadReference(catalogDict, valAt);
                if (rf.objNum > 0 && objectMap.ContainsKey(rf.objNum))
                {
                    acroObjNum = rf.objNum;
                    acroDict = PendingDictionary(sourceBytes, objectMap, fonts, acroObjNum) ?? "<< >>";
                }
            }
        }

        var removed = new HashSet<int>(flattenedObjNumbers);
        var ancestors = new Queue<int>(flattenedObjNumbers);
        while (ancestors.TryDequeue(out var child))
        {
            var childDict = PendingDictionary(sourceBytes, objectMap, fonts, child);
            if (childDict is null) continue;
            var parentAt = PdfDictionaryText.FindTopLevelKey(childDict, "Parent");
            if (parentAt < 0) continue;
            var (parent, _) = PdfDictionaryText.ReadReference(childDict, parentAt);
            if (!objectMap.ContainsKey(parent) || removed.Contains(parent)) continue;
            var parentDict = PendingDictionary(sourceBytes, objectMap, fonts, parent);
            if (parentDict is null || PdfDictionaryText.FindTopLevelKey(parentDict, "Kids") < 0) continue;
            var children = RemainingEntries(parentDict, "Kids");
            if (children.Count == 0 && removed.Add(parent)) ancestors.Enqueue(parent);
            else fonts.DictionaryPatches[parent] = SetDictEntryValue(parentDict, "Kids", "[" + string.Join(' ', children) + "]");
        }

        var rootFields = RemainingEntries(acroDict, "Fields");
        rootFields.AddRange(newFieldObjNumbers.Select(PdfDictionaryText.Reference));
        acroDict = SetDictEntryValue(acroDict, "Fields", "[" + string.Join(' ', rootFields) + "]");
        if (calculated.Count > 0 || removed.Count > 0 && PdfDictionaryText.FindTopLevelKey(acroDict, "CO") >= 0)
        {
            var order = RemainingEntries(acroDict, "CO");
            order.AddRange(calculated.Select(PdfDictionaryText.Reference));
            acroDict = SetDictEntryValue(acroDict, "CO", "[" + string.Join(' ', order) + "]");
        }
        if (addBarcode)
        {
            string Dict(string parent, string key) => PdfDictionaryText.FindTopLevelKey(parent, key) < 0 ? "<< >>" :
                SubDictionary(parent, key, n => PendingDictionary(sourceBytes, objectMap, fonts, n) ?? throw new InvalidDataException("Extensão do PDF ilegível."));
            static string Token(string dict, string key)
            {
                int pos = PdfDictionaryText.FindTopLevelKey(dict, key);
                if (pos < 0) return "";
                pos = PdfDictionaryText.SkipWhitespace(dict, pos);
                return dict[pos..PdfDictionaryText.SkipValue(dict, pos)];
            }
            var extensions = Dict(catalogDict, "Extensions");
            var adobe = Dict(extensions, "ADBE");
            if (!int.TryParse(Token(adobe, "ExtensionLevel"), out int level) || level < 3)
                extensions = SetDictEntryValue(extensions, "ADBE", SetDictEntryValue(SetDictEntryValue(adobe, "BaseVersion", "/1.7"), "ExtensionLevel", "3"));
            catalogDict = SetDictEntryValue(catalogDict, "Extensions", extensions);
            var header = Encoding.ASCII.GetString(sourceBytes.Read(0, Math.Min(sourceBytes.Length, 8)));
            if ((!header.StartsWith("%PDF-", StringComparison.Ordinal) || !Version.TryParse(header[5..], out var headerVersion) || headerVersion < new Version(1, 7)) &&
                (!Version.TryParse(Token(catalogDict, "Version").TrimStart('/'), out var version) || version < new Version(1, 7)))
                catalogDict = SetDictEntryValue(catalogDict, "Version", "/1.7");
            fonts.DictionaryPatches[rootObjNum] = catalogDict;
        }
        var defaultFont = "Helv";
        if (helvFontObjNumber > 0 && newFieldObjNumbers.Count > 0)
        {
            string Resource(string parent, string key) => PdfDictionaryText.FindTopLevelKey(parent, key) < 0 ? "<< >>" :
                SubDictionary(parent, key, n => PendingDictionary(sourceBytes, objectMap, fonts, n) ??
                    throw new InvalidDataException($"Recurso de formulário /{key} ausente."));
            var defaults = Resource(acroDict, "DR");
            var fontDict = Resource(defaults, "Font");
            if (PdfDictionaryText.FindTopLevelKey(fontDict, defaultFont) >= 0)
                defaultFont = PdfDictionaryText.PickFreeName(fontDict, "PSFormFont");
            fontDict = SetDictEntryValue(fontDict, defaultFont, PdfDictionaryText.Reference(helvFontObjNumber));
            acroDict = SetDictEntryValue(acroDict, "DR", SetDictEntryValue(defaults, "Font", fontDict));
        }

        if (acroObjNum > 0)
        {
            fonts.DictionaryPatches[acroObjNum] = acroDict;
        }
        else
        {
            fonts.DictionaryPatches[rootObjNum] = SetDictEntryValue(catalogDict, "AcroForm", acroDict);
        }

        return defaultFont;

        List<string> RemainingEntries(string dictionary, string key) => RemainingArrayEntries(sourceBytes, objectMap, dictionary, key, removed);
    }

    private static List<string> RemainingArrayEntries(PatchSource sourceBytes, IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        string dictionary, string key, HashSet<int> removed)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dictionary, key);
        if (keyEnd < 0) return [];
        var at = PdfDictionaryText.SkipWhitespace(dictionary, keyEnd);
        var text = dictionary;
        if (at >= text.Length || text[at] != '[')
        {
            var (number, _) = PdfDictionaryText.ReadReference(text, at);
            if (!objectMap.TryGetValue(number, out var target)) throw new InvalidDataException($"Array /{key} ausente.");
            text = Encoding.Latin1.GetString(ReadObjectBytes(sourceBytes, target.offset));
            at = text.IndexOf('[');
            if (at < 0) throw new InvalidDataException($"Array /{key} inválido.");
        }
        var result = new List<string>();
        for (at = PdfDictionaryText.SkipWhitespace(text, at + 1); at < text.Length && text[at] != ']';)
        {
            var end = PdfDictionaryText.SkipValue(text, at);
            if (end <= at) throw new InvalidDataException($"Entrada inválida em /{key}.");
            var token = text[at..end];
            if (!token.EndsWith('R') || !removed.Contains(PdfDictionaryText.ReadReference(token, 0).objNum))
                result.Add(token);
            at = PdfDictionaryText.SkipWhitespace(text, end);
        }
        return result;
    }

    // ================================================= S19: camada pesquisavel ==

    /// <summary>
    /// Fonte da camada pesquisavel: Helvetica, fonte padrao, <b>nao embutida</b>.
    /// </summary>
    /// <remarks>
    /// <b>Por que nao embutir.</b> A camada e invisivel: nenhum leitor vai
    /// desenhar essas letras. Embutir um TrueType, como a S14 faz para texto
    /// visivel, custaria 100 a 300 KB por PDF para um resultado que ninguem ve.
    /// Helvetica e uma das 14 fontes padrao — todo leitor a tem — e
    /// <c>WinAnsiEncoding</c> cobre portugues inteiro (acentos, cedilha, til).
    /// </remarks>
    private const string SearchableFontDictionary =
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    /// <summary>
    /// Grava o texto do OCR como camada <b>invisivel</b> (<c>Tr 3</c>) por
    /// incremental update, sem tocar na imagem escaneada.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A imagem original nao e tocada.</b> Nenhum content stream existente e
    /// reescrito: cada pagina ganha um stream <b>novo</b>, anexado ao
    /// <c>/Contents</c>, e uma entrada de fonte no <c>/Resources</c>. O prefixo
    /// do arquivo continua byte-identico (regra de ouro do contrato) e o scan
    /// continua exatamente como estava.
    /// </para>
    /// <para>
    /// <b>Por que um metodo proprio e nao reusar <c>TextEditPlan</c>.</b> O
    /// plano de insercao da S11b embute fonte a partir de um arquivo em disco e
    /// grava <c>0 Tr</c>: reaproveita-lo significaria carregar 200 KB de fonte
    /// para desenhar texto que ninguem ve, e depois teria de reemitir o
    /// operador de renderizacao. O que ha de comum — mapa de objetos, alocacao
    /// de numeros, insercao de recurso, escrita do xref — e reusado.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">Nenhuma pagina com texto.</exception>
    public void ApplySearchableLayer(
        string sourcePath,
        string outputPath,
        IReadOnlyList<SearchablePageText> pages,
        bool permitirPerdaDeAssinatura = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(pages);

        var comTexto = pages.Where(p => p.Lines.Count > 0).ToArray();
        if (comTexto.Length == 0)
        {
            throw new ArgumentException(
                "Nenhuma pagina tem texto para gravar; uma camada vazia nao tem o que escrever.",
                nameof(pages));
        }

        var patches = comTexto.Select(page => new ScannedEditPatch(page.PageIndex, [], page.Lines)
        {
            DisplayToPage = page.DisplayToPage
        }).ToArray();
        ApplyScannedEdit(sourcePath, outputPath, patches, permitirPerdaDeAssinatura);
    }

    // ===================================================================
    //  S20 — edicao de pagina escaneada: imagem nova + camada nova
    // ===================================================================

    /// <summary>
    /// Grava a edição de regiões de páginas escaneadas: redefine o XObject da
    /// imagem e <b>substitui</b> a camada pesquisável, no mesmo patch.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que a camada é substituída, e não acrescentada.</b>
    /// <see cref="ApplySearchableLayer"/> (S19) <i>anexa</i> um content stream ao
    /// <c>/Contents</c> — o certo para quem acrescenta texto a uma página que não
    /// tinha nenhum. Numa edição, anexar deixaria as <b>duas</b> versões na
    /// página: a busca acharia <c>R$ 500,00</c> (camada velha) e <c>R$ 750,00</c>
    /// (camada nova), e o usuário não teria como saber qual das duas está na
    /// imagem. A camada anterior é reconhecida pela marca
    /// <see cref="SearchableTextLayerBuilder.LayerMarker"/> e sai do
    /// <c>/Contents</c>; o objeto dela continua no arquivo, órfão — apagá-lo
    /// exigiria reescrever o arquivo, e a regra de ouro do contrato proíbe isso.
    /// </para>
    /// <para>
    /// <b>Uma gravação, dois efeitos.</b> A imagem e a camada entram na mesma
    /// atualização incremental porque são a mesma edição: a imagem mostra
    /// <c>R$ 750,00</c> e a camada diz <c>R$ 750,00</c>. Dois salvamentos
    /// separados deixariam, entre um e outro, um documento em que a busca discorda
    /// do que está escrito na foto.
    /// </para>
    /// <para>
    /// <b>Vários patches na mesma página.</b> Duas regiões editadas na mesma
    /// página viram <b>uma</b> camada (a do último patch) e as trocas de imagem se
    /// somam. A camada é da página: escrever uma por região duplicaria o texto no
    /// índice de busca.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">Lista de patches vazia.</exception>
    /// <exception cref="NotSupportedException">XObject compartilhado sem confirmação.</exception>

    /// <summary>
    /// Substituicao atomica tolerante a leitores de fundo. A gravacao roda
    /// ENQUANTO o documento segue aberto (a reabertura vem depois), e o app
    /// mantem leitores em background sobre o mesmo caminho: indice de busca
    /// (S06) e analise de abertura (S08, PdfPig). Sao leitores TRANSITORIOS:
    /// liberam o arquivo em milissegundos, o que uma nova tentativa cobre.
    /// Medido na S20b: o save so de camada OCR perdia a corrida contra um
    /// desses leitores e o usuario via "Falha ao salvar" sem culpa sua.
    /// </summary>
    /// <remarks>
    /// O retry nao e cobertura para lock persistente (antivirus de terceiros,
    /// backup em rede): nessa classe de falha o usuario re-tenta e o erro
    /// volta — e a mensagem continua correta. O alvo aqui e so a corrida com
    /// leitor proprio do app, que se resolve em centenas de ms.
    /// </remarks>
    private static void SubstituirComReretentativa(string tmpPath, string outputPath)
    {
        const int total = 6;
        for (var tentativa = 1; ; tentativa++)
        {
            try
            {
                File.Replace(tmpPath, outputPath, destinationBackupFileName: null);
                return;
            }
            catch (IOException) when (tentativa < total)
            {
                Thread.Sleep(150 * tentativa);
            }
        }
    }

    public void ApplyScannedEdit(
        string sourcePath,
        string outputPath,
        IReadOnlyList<ScannedEditPatch> patches,
        bool permitirPerdaDeAssinatura = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(patches);

        if (patches.Count == 0)
        {
            throw new ArgumentException(
                "Nenhuma regiao editada; nao ha o que gravar.", nameof(patches));
        }

        using var sourceBytes = new PatchSource(sourcePath);
        var lastXrefOffset = FindLastTrailerOffset(sourceBytes);
        RejectUnsupportedFeatures(sourceBytes, permitirPerdaDeAssinatura);

        var objectMap = BuildObjectMap(sourceBytes, lastXrefOffset);
        if (objectMap.Count == 0)
        {
            throw new InvalidDataException("Nao foi possivel construir o mapa de objetos do PDF.");
        }

        var allocator = new ObjectNumberAllocator(sourceBytes.HighestObject);
        var fonts = new FontPlanSet();
        var appended = new List<AppendedObject>();

        // Agrupa por pagina: a camada e um content stream por pagina, e duas
        // regioes editadas na mesma pagina nao podem virar duas camadas.
        var porPagina = patches
            .GroupBy(p => p.PageIndex)
            .Select(g => new
            {
                PageIndex = g.Key,
                Images = g.SelectMany(p => p.Images.Select(image => (Replacement: image, Patch: p))).ToArray(),
                LayerPatch = g.LastOrDefault(p => p.Layer != null),
            })
            .ToArray();

        var temCamada = porPagina.Any(p => p.LayerPatch?.Layer is { Count: > 0 });
        var fontObjectNumber = temCamada ? allocator.Next() : 0;
        var searchCodes = temCamada ? AddSearchFont(fontObjectNumber, porPagina.SelectMany(p => p.LayerPatch?.Layer ?? []), allocator, appended) : null;

        foreach (var pagina in porPagina)
        {
            var pageObjectNumber = ResolvePageObjectNumber(sourceBytes, objectMap, pagina.PageIndex);
            var pageDict = PendingDictionary(sourceBytes, objectMap, fonts, pageObjectNumber)
                ?? throw new InvalidDataException($"Página {pagina.PageIndex + 1} ausente.");
            var contents = GetPageContentReferences(sourceBytes, objectMap, pageDict);
            var privateCalls = new Dictionary<int, List<OperatorReplacement>>();
            foreach (var (troca, patch) in pagina.Images)
            {
                RequireReplaceable(troca.Image, patch);

                if (!troca.Stream.CanApply)
                {
                    throw new InvalidOperationException(
                        $"Nao foi possivel converter a imagem nova da regiao: {troca.Stream.Warning}");
                }

                if (patch.IsolateImage && patch.SharedReferenceCount > 1)
                {
                    var copy = allocator.Next();
                    var call = PreparePrivateScanImage(sourceBytes, objectMap, fonts, pageObjectNumber, troca.Image, copy);
                    var index = ParseContentIndex(troca.Image.SourceStreamId);
                    if ((uint)index >= (uint)contents.Count) throw new InvalidDataException("Stream da imagem ausente.");
                    if (!privateCalls.TryGetValue(index, out var replacements)) privateCalls[index] = replacements = [];
                    replacements.Add(call);
                    appended.Add(BuildImageReplacement(troca.Image, troca.Stream, sourceBytes, objectMap, allocator, appended, copy));
                }
                else appended.Add(BuildImageReplacement(troca.Image, troca.Stream, sourceBytes, objectMap, allocator, appended));
            }

            foreach (var (index, calls) in privateCalls)
            {
                var original = contents[index].objNum;
                var decoded = ReadDecodedStream(sourceBytes, original, objectMap[original]);
                var dictionary = sourceBytes.ReadDictionary(objectMap[original].offset)!;
                var clone = allocator.Next();
                dictionary = PdfDictionaryText.RemoveEntry(PdfDictionaryText.RemoveEntry(dictionary, "Filter"), "DecodeParms");
                dictionary = SetDictEntryValue(dictionary, "Length", LengthPlaceholder);
                var content = ApplyReplacements(decoded, calls);
                if (pagina.LayerPatch != null && SearchableTextLayerBuilder.HasLayerMarker(content))
                    content = RemoveScannedLinesFromMixedContent(content) ?? content;
                appended.Add(new AppendedObject(clone, BuildStreamObject(clone, dictionary, content)));
                contents[index] = (clone, 0);
            }
            var linhas = pagina.LayerPatch?.Layer;
            bool replacedLayers = false;
            if (linhas != null)
                for (int i = contents.Count - 1; i >= 0; i--)
                {
                    int number = contents[i].objNum;
                    var content = ReadOwnedOcrContent(sourceBytes, objectMap, number);
                    if (content == null) continue;
                    if (SearchableTextLayerBuilder.IsOcrLayer(content)) contents.RemoveAt(i);
                    else if (RemoveScannedLinesFromMixedContent(content) is { } mixed)
                    {
                        var clone = allocator.Next();
                        var dictionary = sourceBytes.ReadDictionary(objectMap[number].offset)!;
                        dictionary = PdfDictionaryText.RemoveEntry(PdfDictionaryText.RemoveEntry(dictionary, "Filter"), "DecodeParms");
                        dictionary = SetDictEntryValue(dictionary, "Length", LengthPlaceholder);
                        appended.Add(new(clone, BuildStreamObject(clone, dictionary, mixed)));
                        contents[i] = (clone, 0);
                    }
                    else continue;
                    replacedLayers = true;
                }
            if (linhas is not { Count: > 0 })
            {
                if (privateCalls.Count > 0 || replacedLayers) SetContentReferences(sourceBytes, objectMap, fonts, pageObjectNumber, contents);
                continue;
            }

            var owner = LocateOwnerResources(sourceBytes, objectMap, fonts, pageObjectNumber, pageObjectNumber);
            string? nome = null;
            var resourcesDict = InsertNamedResourceEntries(
                sourceBytes,
                objectMap,
                fonts,
                owner.ResourcesDict,
                subKey: "Font",
                prefix: "PSF",
                [fontObjectNumber],
                (_, escolhido) => nome = escolhido);
            WriteOwnerResources(fonts, owner, pageObjectNumber, resourcesDict);

            if (string.IsNullOrEmpty(nome))
            {
                throw new InvalidDataException(
                    $"Nao foi possivel escolher nome de recurso para a fonte da pagina {pagina.PageIndex}.");
            }

            var conteudo = SearchableTextLayerBuilder.BuildContentStream(linhas, nome, searchCodes, pagina.LayerPatch!.DisplayToPage);
            var contentObjectNumber = allocator.Next();
            appended.Add(new AppendedObject(
                contentObjectNumber,
                BuildStreamObject(contentObjectNumber, $"<< /Length {LengthPlaceholder} >>", conteudo)));

            // A ordem importa: /Resources primeiro, /Contents depois. Os dois
            // passam por PendingDictionary, que le o remendo ja agendado — trocar
            // a ordem faria o segundo escrever por cima do primeiro.
            contents.Add((contentObjectNumber, 0));
            SetContentReferences(sourceBytes, objectMap, fonts, pageObjectNumber, contents);
        }

        foreach (var patch in fonts.DictionaryPatches)
        {
            appended.Add(new AppendedObject(patch.Key, BuildDictionaryObject(patch.Key, patch.Value)));
        }

        PublishOutput(outputPath, sourceBytes, objectMap, appended, lastXrefOffset);
    }

    /// <summary>
    /// Recusa a troca de um XObject desenhado em mais de uma página.
    /// </summary>
    /// <remarks>
    /// <b>O caso que isto pega é a página duplicada (S15).</b> A duplicata
    /// compartilha o <i>mesmo</i> XObject de imagem: trocar os pixels da página 1
    /// trocaria também os da duplicata, e o usuário só descobriria ao imprimir.
    /// A contagem vem do modelo (<c>EditPlanBuilder.SharedReferenceCount</c>), que
    /// já a usa para a troca de imagem da S14b — a mesma verdade, um lugar só.
    /// </remarks>
    private static void RequireReplaceable(ImageObject image, ScannedEditPatch patch)
    {
        if (!image.CanReplaceInPlace)
        {
            var porque = image.IsInline
                ? "a imagem e inline (BI/ID/EI): nao ha XObject para redefinir."
                : image.InsideFormXObject
                    ? "a imagem esta dentro de um Form XObject, compartilhado por varias paginas."
                    : "a imagem nao tem objeto indireto.";

            throw new NotSupportedException($"Nao da para gravar a regiao editada: {porque}");
        }

        if (patch.SharedReferenceCount > 1 && !patch.AllowShared && !patch.IsolateImage)
        {
            var quantas = patch.SharedReferenceCount;
            throw new NotSupportedException(
                $"A imagem {image.Id} e desenhada {quantas} vezes no documento (pagina duplicada): " +
                "gravar a regiao aqui mudaria tambem a outra pagina. Confirme para prosseguir.");
        }
    }

    /// <summary>
    /// Redefine o XObject de uma imagem com os bytes novos.
    /// </summary>
    /// <remarks>
    /// Prepara a substituição do XObject usada pelo plano da
    /// S14b. É separado porque aquele caminho percorre uma lista de
    /// <see cref="TextEditPlan"/> e este recebe a imagem e o stream já resolvidos —
    /// montar um <see cref="TextEditPlan"/> de mentira só para reusar o laço
    /// exigiria preencher onze campos que esta sessão não tem, e um plano falso é
    /// pior que quatro linhas de código a mais.
    /// </remarks>
    private static OperatorReplacement PreparePrivateScanImage(PatchSource bytes, IReadOnlyDictionary<int, (long offset, int gen)> map,
        FontPlanSet fonts, int page, ImageObject image, int copy)
    {
        var reader = new SourceObjectReader(bytes, map, fonts.DictionaryPatches);
        var owner = LocateOwnerResources(bytes, map, fonts, page, page);
        var images = SubDictionary(owner.ResourcesDict, "XObject",
            n => reader.DictionaryOf(n) ?? throw new InvalidDataException("Dicionário de imagens ausente."));
        var original = image.ResourceName;
        if (original is null || ResolveXObjectNumber(bytes, map, page, original) != ResolveImageObjectNumber(bytes, map, image))
            throw new InvalidDataException("A imagem selecionada não corresponde ao recurso original.");
        var streamIndex = ParseContentIndex(image.SourceStreamId);
        var refs = GetPageContentReferences(bytes, map, owner.OwnerDict);
        var stream = (uint)streamIndex < (uint)refs.Count ? refs[streamIndex].objNum : -1;
        if (!map.TryGetValue(stream, out var entry)) throw new InvalidDataException("Stream da imagem ausente.");
        var decoded = ReadDecodedStream(bytes, stream, entry);
        var range = image.Range;
        if (!range.IsValid || range.End > decoded.Length) throw new InvalidDataException("Posição da imagem inválida.");
        var source = Encoding.Latin1.GetString(decoded, (int)range.Start, (int)range.Length);
        int start = PdfDictionaryText.SkipWhitespace(source, 0);
        int end = PdfDictionaryText.SkipValue(source, start);
        int op = PdfDictionaryText.SkipWhitespace(source, end);
        if (start >= source.Length || source[start] != '/' || !PdfDictionaryText.NameEquals(source.AsSpan(start + 1, end - start - 1), original) ||
            !source.AsSpan(op).StartsWith("Do") || PdfDictionaryText.SkipWhitespace(source, op + 2) != source.Length)
            throw new InvalidDataException("A posição de desenho da imagem mudou.");
        var name = PdfDictionaryText.PickFreeName(images, "PSImg");
        var local = SetDictEntryValue(images, name, PdfDictionaryText.Reference(copy));
        fonts.DictionaryPatches[page] = SetDictEntryValue(owner.OwnerDict, "Resources", SetDictEntryValue(owner.ResourcesDict, "XObject", local));
        return new OperatorReplacement(range.Start, range.End, Encoding.ASCII.GetBytes("/" + name + " Do\n"));
    }

    private static AppendedObject BuildImageReplacement(
        ImageObject image,
        ImageXObjectStream stream,
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap, ObjectNumberAllocator allocator,
        List<AppendedObject> appended, int? newObjectNumber = null)
    {
        var objectNumber = ResolveImageObjectNumber(sourceBytes, objectMap, image);
        if (objectNumber <= 0 || !objectMap.TryGetValue(objectNumber, out var entry))
        {
            throw new InvalidDataException(
                $"O XObject da imagem {image.Id} (objeto {objectNumber}) nao esta no xref.");
        }

        var oldDictionary = sourceBytes.ReadDictionary(entry.offset)
            ?? throw new InvalidDataException($"O XObject {objectNumber} nao tem dicionario.");

        var dictionary = ReplaceImageDictionary(oldDictionary, stream);

        var target = newObjectNumber ?? objectNumber;
        return ImageDefinition(target, dictionary, stream, allocator, appended);
    }

    /// <summary>
    /// Conteúdo de um stream que começa com a marca de OCR do editor.
    /// </summary>
    /// <remarks>
    /// Um otimizador pode comprimir uma camada gravada pelo editor. O filtro é
    /// decodificado antes de conferir a marca. Conteúdo ilegível permanece na página.
    /// </remarks>
    private static byte[]? ReadOwnedOcrContent(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int objectNumber)
    {
        if (!objectMap.TryGetValue(objectNumber, out var entry))
        {
            return null;
        }

        try
        {
            var dictionary = sourceBytes.ReadDictionary(entry.offset, out long end);
            if (dictionary == null) return null;
            int filterAt = PdfDictionaryText.FindTopLevelKey(dictionary, "Filter");
            string? filter = null;
            if (filterAt >= 0)
            {
                int start = PdfDictionaryText.SkipWhitespace(dictionary, filterAt);
                filter = dictionary[start..PdfDictionaryText.SkipValue(dictionary, start)].Trim('[', ']', ' ');
            }
            // Read only a prefix of ordinary page content, which can be many megabytes.
            if (filter == null || (filter is "/Fl" or "/FlateDecode" && PdfDictionaryText.FindTopLevelKey(dictionary, "DecodeParms") < 0))
            {
                long token = sourceBytes.SkipTrivia(end);
                if (token + 7 >= sourceBytes.Length || !sourceBytes.Read(token, 6).AsSpan().SequenceEqual("stream"u8)) return null;
                long data = token + 6;
                if (sourceBytes.ByteAt(data) == '\r') data++;
                if (sourceBytes.ByteAt(data) == '\n') data++;
                sourceBytes.Stream.Position = data;
                using var inflated = filter == null ? null : new ZLibStream(sourceBytes.Stream, CompressionMode.Decompress, leaveOpen: true);
                Stream input = (Stream?)inflated ?? sourceBytes.Stream;
                Span<byte> head = stackalloc byte[128];
                int count = input.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
                int i = 0;
                while (i < count && IsWs(head[i])) i++;
                if (count - i >= SearchableTextLayerBuilder.LayerMarker.Length &&
                    !head[i..].StartsWith("%PDFStudio-OCR-Layer"u8)) return null;
            }
            var decoded = ReadDecodedStream(sourceBytes, objectNumber, entry);
            return SearchableTextLayerBuilder.HasLayerMarker(decoded) ? decoded : null;
        }
        catch (InvalidDataException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    /// <summary>
    /// Escreve o <c>/Contents</c> da página com <b>exatamente</b> a lista dada.
    /// </summary>
    /// <remarks>
    /// <see cref="AddContentReference"/> só acrescenta; aqui a lista final é
    /// conhecida (o que já existia, menos a camada velha, mais a nova), então a
    /// escrita substitui o valor em vez de editá-lo. Um único stream também sai
    /// como array de um elemento — legal, e evita um segundo caminho de escrita
    /// só para esse caso.
    /// </remarks>
    private static void SetContentReferences(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        int pageObjectNumber,
        IReadOnlyList<(int objNum, int gen)> contentObjectNumbers)
    {
        var dict = PendingDictionary(sourceBytes, objectMap, fonts, pageObjectNumber)
            ?? throw new InvalidDataException($"Pagina {pageObjectNumber} sem dicionario.");

        var valor = "[" + string.Join(' ', contentObjectNumbers.Select(r => FormattableString.Invariant($"{r.objNum} {r.gen} R"))) + "]";
        var at = PdfDictionaryText.FindTopLevelKey(dict, "Contents");

        var updated = at < 0
            ? PdfDictionaryText.InsertEntry(
                dict, PdfDictionaryText.EndOfDictionary(dict, 0), "Contents", valor)
            : ReplaceRange(
                dict,
                PdfDictionaryText.SkipWhitespace(dict, at),
                PdfDictionaryText.SkipValue(dict, PdfDictionaryText.SkipWhitespace(dict, at)),
                valor);

        fonts.DictionaryPatches[pageObjectNumber] = updated;
    }

    // ===================================================================
    //  Passo 4 (S14) — fontes novas: objetos, nome de recurso e /Resources
    // ===================================================================

    /// <summary>
    /// Aloca os tres objetos de cada fonte a embutir — tanto as que substituem a
    /// fonte de um trecho (S14) quanto as de um bloco novo (S11b).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Agrupamento por (dono, arquivo).</b> Duas edicoes na mesma pagina com
    /// a mesma fonte substituta criam <b>um</b> conjunto de objetos — duplicar
    /// multiplicaria o arquivo por 700 KB a cada edicao. Blocos novos da mesma
    /// pagina com a mesma familia caem no mesmo grupo pelo mesmo motivo: o dono
    /// de um bloco novo e a propria pagina.
    /// </para>
    /// <para>
    /// <b>Duas fases de proposito (S11b).</b> Primeiro aloca-se tudo, depois se
    /// escolhem os nomes de recurso. O nome so pode ser escolhido depois de saber
    /// <b>todos</b> os recursos que vao para o mesmo dono — e a montagem do
    /// trecho inserido depende do nome ja escolhido.
    /// </para>
    /// </remarks>
    private static void CollectFontResources(
        IReadOnlyList<TextEditPlan> plans,
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        ObjectNumberAllocator allocator,
        FontPlanSet result)
    {
        foreach (var plan in plans)
        {
            if (plan.Insertion is { } insertion)
            {
                CollectInsertionFont(insertion, sourceBytes, objectMap, allocator, result);
                continue;
            }

            if (plan.EmbeddedFont is null && plan.Move?.VerticalFont is null)
            {
                continue;
            }

            var pageIndex = ParsePageIndex(plan.State.SourceStreamId);
            if (pageIndex < 0)
            {
                throw new NotSupportedException($"SourceStreamId invalido: '{plan.State.SourceStreamId}'.");
            }

            var target = ResolveTextTarget(sourceBytes, objectMap, pageIndex, plan.State);

            if (plan.Move?.VerticalFont is not null)
            {
                var positioningKey = target.OwnerObjectNumber + "|horizontal-position";
                if (!result.ByKey.ContainsKey(positioningKey))
                    result.ByKey.Add(positioningKey, new FontResource { PositioningOnly = true,
                        OwnerObjectNumber = target.OwnerObjectNumber, PageObjectNumber = target.PageObjectNumber,
                        FontObjectNumber = allocator.Next() });
            }
            if (plan.EmbeddedFont is null) continue;
            var key = ReplacementFontKey(target.OwnerObjectNumber, plan);
            if (result.ByKey.TryGetValue(key, out var existing))
            {
                if (plan.ShapedLine is { } shaped) existing.AddInsertionLines([shaped]);
                else if (plan.EmbeddedFont.UsesUnicodeFont) existing.AddUnicodeText(plan.NewText.Normalize());
                continue;
            }

            var fontBytes = LoadFontFile(plan.EmbeddedFont.FontFilePath, plan.EmbeddedFont.Family);

            var font = SimpleFontEmbedder.Build(plan.EmbeddedFont.Family, fontBytes)
                ?? throw new NotSupportedException(
                    $"A fonte '{plan.EmbeddedFont.Family}' ({plan.EmbeddedFont.FontFilePath}) nao tem " +
                    "contornos TrueType: nao pode ser embutida como /FontFile2.");

            result.ByKey[key] = new FontResource
            {
                OwnerObjectNumber = target.OwnerObjectNumber,
                PageObjectNumber = target.PageObjectNumber,
                Family = plan.EmbeddedFont.Family,
                FontFilePath = plan.EmbeddedFont.FontFilePath,
                FontFileObjectNumber = allocator.Next(),
                DescriptorObjectNumber = allocator.Next(),
                FontObjectNumber = allocator.Next(),
                Font = font,
            };
            if (plan.ShapedLine is { } shapedLine)
            {
                PrepareUnicodeFont(result.ByKey[key], [], allocator);
                result.ByKey[key].AddInsertionLines([shapedLine]);
            }
            else if (plan.EmbeddedFont.UsesUnicodeFont) PrepareUnicodeFont(result.ByKey[key], [plan.NewText.Normalize()], allocator);
        }
    }

    /// <summary>
    /// Fonte de um bloco novo: o dono do <c>/Resources</c> e a propria pagina.
    /// </summary>
    private static void CollectInsertionFont(
        TextInsertionPlan insertion,
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        ObjectNumberAllocator allocator,
        FontPlanSet result)
    {
        var pageObjectNumber = ResolvePageObjectNumber(sourceBytes, objectMap, insertion.PageIndex);
        if (pageObjectNumber < 0)
        {
            throw new NotSupportedException(
                $"Nao foi possivel resolver a pagina {insertion.PageIndex} para inserir o texto.");
        }

        var key = InsertionFontKey(pageObjectNumber, insertion);
        if (result.ByKey.TryGetValue(key, out var existing))
        {
            if (insertion.UsesUnicodeFont) existing.AddInsertionLines(insertion.Lines);
            return;
        }

        var fontBytes = LoadFontFile(insertion.FontFilePath, insertion.Family);
        var font = SimpleFontEmbedder.Build(insertion.Family, fontBytes)
            ?? throw new NotSupportedException(
                $"A fonte '{insertion.Family}' ({insertion.FontFilePath}) nao tem contornos " +
                "TrueType: nao pode ser embutida como /FontFile2.");

        result.ByKey[key] = new FontResource
        {
            OwnerObjectNumber = pageObjectNumber,
            PageObjectNumber = pageObjectNumber,
            Family = insertion.Family,
            FontFilePath = insertion.FontFilePath,
            FontFileObjectNumber = allocator.Next(),
            DescriptorObjectNumber = allocator.Next(),
            FontObjectNumber = allocator.Next(),
            Font = font,
        };
        if (insertion.UsesUnicodeFont)
        {
            var resource = result.ByKey[key];
            PrepareUnicodeFont(resource, [], allocator);
            resource.AddInsertionLines(insertion.Lines);
        }
    }

    /// <summary>
    /// Escolhe o nome de recurso de cada fonte nova e registra a redefinicao de
    /// <c>/Resources</c> de quem desenha o texto.
    /// </summary>
    private static void ApplyFontResourcesToOwners(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet result)
    {
        if (result.ByKey.Count == 0)
        {
            return;
        }

        // Agrupa por dono: um dono pode receber mais de uma fonte nova (texto de
        // fontes diferentes na mesma pagina).
        foreach (var byOwner in result.ByKey.Values.GroupBy(f => f.OwnerObjectNumber))
        {
            var group = byOwner.ToList();
            ApplyOwnerResources(
                sourceBytes, objectMap, byOwner.Key, group[0].PageObjectNumber, group, result);
        }
    }

    /// <summary>
    /// Calcula onde o recurso novo entra no dono do texto (pagina ou Form
    /// XObject) e registra as redefinicoes necessarias.
    /// </summary>
    private static void ApplyOwnerResources(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int ownerObjectNumber,
        int pageObjectNumber,
        List<FontResource> fonts,
        FontPlanSet result)
    {
        // 1. Onde estao os /Resources de quem desenha o texto.
        var owner = LocateOwnerResources(
            sourceBytes, objectMap, result, ownerObjectNumber, pageObjectNumber);

        // 2 e 3. Nomes livres para cada fonte nova, e a sub-lista /Font
        //         atualizada (direta ou indireta).
        var resourcesDict = InsertNamedResourceEntries(
            sourceBytes,
            objectMap,
            result,
            owner.ResourcesDict,
            subKey: "Font",
            prefix: "PSF",
            [.. fonts.Select(f => f.FontObjectNumber)],
            (i, name) => fonts[i].ResourceName = name);

        // 4. Onde gravar o /Resources atualizado.
        WriteOwnerResources(result, owner, ownerObjectNumber, resourcesDict);
    }

    /// <summary>
    /// Onde o <c>/Resources</c> efetivo de um dono esta e onde a versao nova
    /// deve ser gravada.
    /// </summary>
    /// <param name="OwnerDict">Dicionario do dono (pagina ou Form XObject).</param>
    /// <param name="ResourcesDict">Texto do <c>/Resources</c> efetivo (nunca nulo).</param>
    /// <param name="ResourcesObjectNumber">
    /// Numero do objeto quando o <c>/Resources</c> foi <b>declarado pelo proprio
    /// dono</b> e e indireto; <c>-1</c> caso contrario.
    /// </param>
    /// <param name="OwnerIsContentStream">
    /// Verdadeiro quando o dono e um Form XObject (tem stream proprio).
    /// </param>
    private sealed record OwnerResources(
        string OwnerDict,
        string ResourcesDict,
        int ResourcesObjectNumber,
        bool OwnerIsContentStream);

    /// <summary>
    /// Localiza o <c>/Resources</c> efetivo do dono, resolvendo a heranca.
    /// </summary>
    /// <remarks>
    /// <b>Extraido na S14b para servir a <c>/Font</c> e a <c>/XObject</c>.</b>
    /// Esta e a parte com as regras dificeis — heranca por <c>/Parent</c>, o Form
    /// XObject que <b>nao</b> tem <c>/Parent</c> e herda da pagina, e a decisao
    /// entre redefinir o objeto do <c>/Resources</c> e copiar o dicionario para
    /// o dono. Duplicar isso para imagem seria duplicar exatamente o trecho em
    /// que um erro atinge <i>outra</i> pagina.
    /// </remarks>
    private static OwnerResources LocateOwnerResources(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet result,
        int ownerObjectNumber,
        int pageObjectNumber)
    {
        if (!objectMap.TryGetValue(ownerObjectNumber, out var ownerEntry))
        {
            throw new InvalidDataException($"Objeto {ownerObjectNumber} ausente no xref.");
        }

        var ownerBytes = ReadObjectBytes(sourceBytes, ownerEntry.offset);
        var ownerDict = PendingDictionary(sourceBytes, objectMap, result, ownerObjectNumber)
            ?? throw new InvalidDataException($"Objeto {ownerObjectNumber} sem dicionario.");

        var isContentStream = ContainsToken(ownerBytes, "stream");

        var resourcesAt = PdfDictionaryText.FindTopLevelKey(ownerDict, "Resources");
        var found = FindResources(sourceBytes, objectMap, ownerDict);

        if (found is null && isContentStream && pageObjectNumber > 0)
        {
            // Form XObject sem /Resources proprio. Ele NAO tem /Parent: por
            // especificacao herda os /Resources da PAGINA onde e desenhado.
            // Sem este passo o XObject ganharia um /Resources do zero e tudo o
            // que ele ja usava deixaria de existir — inclusive o proprio /FX
            // dele. O arquivo salvo abriria e desenharia errado, em silencio.
            var pageDict = objectMap.TryGetValue(pageObjectNumber, out var pageEntry)
                ? sourceBytes.ReadDictionary(pageEntry.offset)
                : null;
            found = pageDict is null ? null : FindResources(sourceBytes, objectMap, pageDict);
        }

        // O numero do objeto so vale quando o /Resources foi declarado PELO
        // dono. Se veio herdado, redefinir o objeto do pai alcancaria todas as
        // paginas que o compartilham; copiar o dicionario para o dono e o que
        // mantem a escrita restrita a quem foi editado.
        return new OwnerResources(
            ownerDict,
            found?.Dict ?? "<< >>",
            resourcesAt >= 0 ? found?.ObjectNumber ?? -1 : -1,
            isContentStream);
    }

    /// <summary>
    /// Insere entradas nomeadas numa sub-lista de <c>/Resources</c> (ex.:
    /// <c>/Font</c>, <c>/XObject</c>) e devolve o <c>/Resources</c> atualizado.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Os nomes sao escolhidos aqui dentro, e de proposito.</b> Um nome livre
    /// depende do conteudo <i>atual</i> da sub-lista, e a sub-lista pode ser um
    /// objeto indireto que o chamador nao tem em maos. Escolher contra uma copia
    /// do lado de fora daria colisao de nome — e colisao de nome de recurso
    /// significa que <b>um</b> dos dois desenhos sai errado, em silencio.
    /// </para>
    /// <para>
    /// <b>A sub-lista indireta e redefinida no proprio objeto.</b> Redefinir
    /// <c>/Resources /Font</c> indireto alcanca todas as paginas que o
    /// compartilham — e por isso que <see cref="LocateOwnerResources"/> devolve
    /// <c>-1</c> quando ele veio herdado, obrigando a copia.
    /// </para>
    /// </remarks>
    /// <param name="objectNumbers">Numero do objeto de cada recurso novo, na ordem.</param>
    /// <param name="onNameChosen">Recebe o indice e o nome escolhido para ele.</param>
    private static string InsertNamedResourceEntries(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet result,
        string resourcesDict,
        string subKey,
        string prefix,
        IReadOnlyList<int> objectNumbers,
        Action<int, string> onNameChosen)
    {
        var subAt = PdfDictionaryText.FindTopLevelKey(resourcesDict, subKey);
        var subDictText = "<< >>";
        var subIsDirect = false;
        var subObjectNumber = -1;

        if (subAt >= 0)
        {
            var valueAt = PdfDictionaryText.SkipWhitespace(resourcesDict, subAt);
            if (PdfDictionaryText.IsDirectDictionary(resourcesDict, valueAt))
            {
                subIsDirect = true;
                subDictText = PdfDictionaryText.ReadBalancedDictionary(resourcesDict, valueAt)
                    ?? throw new InvalidDataException($"/Resources /{subKey} malformado.");
            }
            else
            {
                var reference = PdfDictionaryText.ReadReference(resourcesDict, valueAt);
                if (reference.objNum < 0 || !objectMap.ContainsKey(reference.objNum))
                {
                    throw new InvalidDataException($"/Resources /{subKey} aponta para objeto inexistente.");
                }

                subObjectNumber = reference.objNum;
                subDictText = PendingDictionary(sourceBytes, objectMap, result, subObjectNumber)
                    ?? throw new InvalidDataException($"/{subKey} ({subObjectNumber}) sem dicionario.");
            }
        }

        for (var i = 0; i < objectNumbers.Count; i++)
        {
            var name = PdfDictionaryText.PickFreeName(subDictText, prefix);
            onNameChosen(i, name);
            subDictText = PdfDictionaryText.InsertEntry(
                subDictText,
                PdfDictionaryText.EndOfDictionary(subDictText, 0),
                name,
                objectMap.TryGetValue(objectNumbers[i], out var original)
                    ? $"{objectNumbers[i]} {original.gen} R" : PdfDictionaryText.Reference(objectNumbers[i]));
        }

        if (subObjectNumber >= 0)
        {
            result.DictionaryPatches[subObjectNumber] = subDictText;
            return resourcesDict;
        }

        if (subAt >= 0 && subIsDirect)
        {
            var valueAt = PdfDictionaryText.SkipWhitespace(resourcesDict, subAt);
            return ReplaceRange(
                resourcesDict,
                valueAt,
                PdfDictionaryText.EndOfDictionary(resourcesDict, valueAt),
                subDictText);
        }

        return PdfDictionaryText.InsertEntry(
            resourcesDict,
            PdfDictionaryText.EndOfDictionary(resourcesDict, 0),
            subKey,
            subDictText);
    }

    /// <summary>
    /// Grava o <c>/Resources</c> atualizado no lugar certo do dono.
    /// </summary>
    /// <remarks>
    /// <b>Tres destinos, um so lugar.</b> <c>/Resources</c> indireto: redefinir o
    /// proprio objeto (a pagina fica intacta — e o caminho que preserva o
    /// prefixo). Dono e Form XObject: a redefinicao dele tem de trazer o
    /// dicionario inteiro (<c>/BBox</c>, <c>/Matrix</c>, ...) com o stream novo,
    /// e o <c>/Length</c> antigo sai — dois <c>/Length</c> no mesmo dicionario
    /// deixariam o leitor escolher, e ele pode escolher o errado. Caso geral:
    /// redefinir o dicionario do dono.
    /// </remarks>
    private static void WriteOwnerResources(
        FontPlanSet result,
        OwnerResources owner,
        int ownerObjectNumber,
        string resourcesDict)
    {
        if (owner.ResourcesObjectNumber >= 0)
        {
            result.DictionaryPatches[owner.ResourcesObjectNumber] = resourcesDict;
            return;
        }

        var resourcesAt = PdfDictionaryText.FindTopLevelKey(owner.OwnerDict, "Resources");
        var merged = resourcesAt < 0
            ? PdfDictionaryText.InsertEntry(
                owner.OwnerDict,
                PdfDictionaryText.EndOfDictionary(owner.OwnerDict, 0),
                "Resources",
                resourcesDict)
            : ReplaceRange(
                owner.OwnerDict,
                PdfDictionaryText.SkipWhitespace(owner.OwnerDict, resourcesAt),
                PdfDictionaryText.EndOfDictionary(
                    owner.OwnerDict, PdfDictionaryText.SkipWhitespace(owner.OwnerDict, resourcesAt)),
                resourcesDict);

        if (owner.OwnerIsContentStream)
        {
            var withoutLength = PdfDictionaryText.RemoveEntry(merged, "Length");
            result.ContentDictionaryOverrides[ownerObjectNumber] = PdfDictionaryText.InsertEntry(
                withoutLength,
                PdfDictionaryText.EndOfDictionary(withoutLength, 0),
                "Length",
                LengthPlaceholder);
        }
        else
        {
            result.DictionaryPatches[ownerObjectNumber] = merged;
        }
    }

    /// <summary>
    /// Texto do dicionario de um objeto, considerando as redefinicoes ja
    /// agendadas neste salvamento.
    /// </summary>
    /// <remarks>
    /// <b>S11b.</b> Duas edicoes podem cair no mesmo objeto: a pagina ganha o
    /// <c>/Resources</c> com a fonte nova e, logo depois, o <c>/Contents</c> com
    /// o content stream do bloco inserido. A segunda precisa partir do texto que
    /// a primeira produziu — ler do arquivo devolveria a versao antiga e a
    /// primeira edicao desapareceria do PDF gravado.
    /// </remarks>
    private static string? PendingDictionary(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet result,
        int objectNumber)
    {
        if (result.DictionaryPatches.TryGetValue(objectNumber, out var pending))
        {
            return pending;
        }

        return objectMap.TryGetValue(objectNumber, out var entry)
            ? sourceBytes.ReadDictionary(entry.offset)
            : null;
    }

    /// <summary>
    /// <c>/Resources</c> de um dicionario: o declarado nele ou o herdado pela
    /// cadeia <c>/Parent</c>. Devolve o texto e, quando <b>declarado pelo
    /// proprio</b> e indireto, o numero do objeto; herdado devolve <c>-1</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O <c>-1</c> no herdado e deliberado.</b> Redefinir o objeto de
    /// <c>/Resources</c> do pai alcancaria toda pagina que o compartilha —
    /// editar uma pagina mexeria nas outras. Copiar o dicionario para o dono
    /// mantem a escrita restrita a quem foi editado (armadilha 6 da S15).
    /// </para>
    /// <para>
    /// A heranca por <c>/Parent</c> e o caso do <c>hard-07-recursos-herdados.pdf</c>:
    /// <c>/Resources</c> e herdavel por especificacao, e uma pagina pode nao
    /// declara-lo.
    /// </para>
    /// </remarks>
    private static (string Dict, int ObjectNumber)? FindResources(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        string dictText)
    {
        var visited = new HashSet<int>();

        for (var depth = 0; depth < 32; depth++)
        {
            var at = PdfDictionaryText.FindTopLevelKey(dictText, "Resources");
            if (at >= 0)
            {
                var valueAt = PdfDictionaryText.SkipWhitespace(dictText, at);
                if (PdfDictionaryText.IsDirectDictionary(dictText, valueAt))
                {
                    return (PdfDictionaryText.ReadBalancedDictionary(dictText, valueAt)
                        ?? throw new InvalidDataException("Dicionario /Resources malformado."), -1);
                }

                var reference = PdfDictionaryText.ReadReference(dictText, valueAt);
                if (reference.objNum < 0 || !objectMap.ContainsKey(reference.objNum))
                {
                    throw new InvalidDataException("/Resources aponta para objeto inexistente.");
                }

                var dict = sourceBytes.ReadDictionary(objectMap[reference.objNum].offset)
                    ?? throw new InvalidDataException($"/Resources ({reference.objNum}) sem dicionario.");

                return (dict, depth == 0 ? reference.objNum : -1);
            }

            var parentAt = PdfDictionaryText.FindTopLevelKey(dictText, "Parent");
            if (parentAt < 0)
            {
                return null;
            }

            var parent = PdfDictionaryText.ReadReference(
                dictText, PdfDictionaryText.SkipWhitespace(dictText, parentAt));

            if (parent.objNum < 0 || !visited.Add(parent.objNum) ||
                !objectMap.TryGetValue(parent.objNum, out var entry))
            {
                return null;
            }

            var parentDict = sourceBytes.ReadDictionary(entry.offset);
            if (parentDict is null)
            {
                return null;
            }

            dictText = parentDict;
        }

        return null;
    }

    private static byte[] LoadFontFile(string path, string family)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"O arquivo da fonte '{family}' nao esta mais em '{path}'. " +
                "Reabra o documento e refaca a edicao.", path);
        }

        // Revalida a licenca no momento de gravar: a politica nao pode depender
        // de uma checagem feita minutos antes, em outro objeto.
        var verdict = FontEmbeddingPolicy.Evaluate(path);
        if (!verdict.Allowed)
        {
            throw new NotSupportedException(
                $"A fonte '{family}' nao pode ser embutida: {verdict.Reason}");
        }

        return File.ReadAllBytes(path);
    }

    // ===================================================================
    //  Passo 5b (S11b) — blocos de texto novo
    // ===================================================================

    /// <summary>
    /// Cria um content stream <b>novo</b> para cada bloco de texto novo e o
    /// anexa ao <c>/Contents</c> da pagina.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que um stream novo em vez de anexar ao existente.</b> Anexar
    /// mudaria a definicao do objeto que ja existia — e o DoD da sessao exige que
    /// o conteudo original da pagina continue intacto. Com um objeto novo, os
    /// streams da pagina ficam <b>byte-identicos</b> e a unica coisa redefinida e
    /// o dicionario da pagina, para o <c>/Contents</c> passar a ser um array.
    /// </para>
    /// <para>
    /// <b>O estado grafico atravessa streams.</b> O leitor concatena os streams
    /// de <c>/Contents</c> como se fossem um so: a matriz, a fonte e a cor que o
    /// ultimo stream deixou valendo chegam ao texto novo. Por isso o trecho se
    /// abre com <c>q</c> e define <b>tudo</b> o que usa (<c>Tr</c>, <c>Tz</c>,
    /// <c>Ts</c>, <c>Tc</c>, <c>Tw</c>, <c>Tf</c>, cor, <c>Tm</c>) em vez de
    /// confiar no que estava valendo. <see cref="AddContentReference"/> isola as
    /// transformações e o recorte deixados pelo conteúdo anterior.
    /// </para>
    /// </remarks>
    private static List<InsertionEdit> BuildInsertions(
        IReadOnlyList<TextEditPlan> plans,
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        ObjectNumberAllocator allocator,
        FontPlanSet fonts,
        List<AppendedObject> appended)
    {
        var result = new List<InsertionEdit>();

        foreach (var plan in plans)
        {
            if (plan.Insertion is not { } insertion)
            {
                continue;
            }

            var pageObjectNumber = ResolvePageObjectNumber(sourceBytes, objectMap, insertion.PageIndex);
            if (pageObjectNumber < 0)
            {
                throw new NotSupportedException(
                    $"Nao foi possivel resolver a pagina {insertion.PageIndex} para inserir o texto.");
            }

            var key = InsertionFontKey(pageObjectNumber, insertion);
            if (!fonts.ByKey.TryGetValue(key, out var font))
            {
                throw new InvalidDataException(
                    $"Recurso de fonte nao preparado para '{insertion.FontFilePath}'.");
            }

            var edit = new InsertionEdit
            {
                PageObjectNumber = pageObjectNumber,
                ContentObjectNumber = allocator.Next(),
                Plan = insertion,
                Font = font,
            };

            var displayFrameCm = insertion.LocalToPage is { } m
                ? $"{Num(m.A)} {Num(m.B)} {Num(m.C)} {Num(m.D)} {Num(m.E)} {Num(m.F)} cm"
                : ResolveDisplayFrameCm(sourceBytes, objectMap, pageObjectNumber);
            edit.StreamBytes = BuildInsertionStream(insertion, font, displayFrameCm);
            AddContentReference(sourceBytes, objectMap, fonts, pageObjectNumber, edit.ContentObjectNumber, allocator, appended);
            result.Add(edit);
        }

        return result;
    }

    /// <summary>
    /// Monta o trecho que desenha o bloco novo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Tudo explicito, nada herdado.</b> O trecho define modo de
    /// renderizacao, escala horizontal, <c>Ts</c>, <c>Tc</c>, <c>Tw</c>, fonte,
    /// cor e matriz antes de desenhar. Sem isso, uma pagina que terminasse com
    /// <c>Tr 3</c> faria o texto novo nascer <b>invisivel</b> — e o usuario so
    /// descobriria ao abrir o PDF salvo.
    /// </para>
    /// <para>
    /// <b>Cada linha recebe sua propria <c>Tm</c>.</b> Com matriz absoluta por
    /// linha o alinhamento (centro, direita) e a entrelinha saem direto das
    /// coordenadas, sem depender do avanco acumulado do texto anterior.
    /// </para>
    /// </remarks>
    private static byte[] BuildInsertionStream(
        TextInsertionPlan insertion, FontResource font, string? displayFrameCm = null)
    {
        var sb = new StringBuilder();
        sb.Append("q\n");
        if (displayFrameCm is not null)
        {
            sb.Append(displayFrameCm).Append('\n');
        }
        sb.Append("BT\n");
        sb.Append("0 Tr\n");
        sb.Append("100 Tz\n");
        sb.Append("0 Ts\n");
        sb.Append("0 Tc 0 Tw\n");
        sb.Append('/').Append(font.ResourceName).Append(' ')
            .Append(Num(insertion.RawFontSize)).Append(" Tf\n");
        sb.Append(insertion.FillColor.FillOperator(insertion.ColorSpace)).Append('\n');

        for (var i = 0; i < insertion.Lines.Count; i++)
        {
            var line = insertion.Lines[i];
            var x = insertion.BaselineX + line.XOffsetPt;
            var y = insertion.BaselineY - (i * insertion.LineStepPt);

            if (line.Glyphs is { } glyphs)
            {
                sb.Append("1 0 0 1 ").Append(Num(insertion.BaselineX)).Append(' ').Append(Num(y)).Append(" Tm\n");
                AppendPositionedGlyphs(sb, insertion.RawFontSize, 0, font, line, glyphs);
                continue;
            }

            sb.Append(Num(line.WordSpacingPt)).Append(" Tw\n");
            sb.Append("1 0 0 1 ").Append(Num(x)).Append(' ').Append(Num(y)).Append(" Tm\n");
            if (insertion.UsesUnicodeFont) AppendUnicodeLine(sb, line, insertion.RawFontSize);
            else
            {
                sb.Append('(');
                AppendBytes(sb, line.Encoded);
                sb.Append(") Tj\n");
            }
        }

        sb.Append("ET\n");
        sb.Append("Q\n");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>
    /// Acrescenta a referencia do content stream novo ao <c>/Contents</c> da
    /// pagina, virando referencia unica em array quando necessario.
    /// </summary>
    /// <remarks>
    /// <b>So o dicionario da pagina e redefinido.</b> <c>/Pages/Kids</c> e
    /// <c>/Catalog</c> continuam apontando para o mesmo numero de objeto, entao
    /// nada acima na arvore muda — e o prefixo do arquivo continua
    /// byte-identico, que e a regra de ouro do contrato.
    /// </remarks>
    private static void AddContentReference(PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap, FontPlanSet fonts, int pageObjectNumber,
        int newContentObjectNumber, ObjectNumberAllocator allocator, List<AppendedObject> appended, bool isolateAppearance = false)
    {
        var dict = PendingDictionary(sourceBytes, objectMap, fonts, pageObjectNumber)
            ?? throw new InvalidDataException($"Página {pageObjectNumber} sem dicionário.");
        string contents;
        if (fonts.PreparedContentPages.Add(pageObjectNumber))
        {
            var previous = GetPageContentReferences(sourceBytes, objectMap, dict);
            contents = string.Join(' ', previous.Select(r => $"{r.objNum} {r.gen} R"));
            if (previous.Count > 0 && GraphicsRestoreOperators(sourceBytes, objectMap, previous, isolateAppearance) is { } restore)
                contents = AddOperators("q\n") + " " + contents + " " + AddOperators(restore);
        }
        else
        {
            var at = PdfDictionaryText.FindTopLevelKey(dict, "Contents");
            var start = PdfDictionaryText.SkipWhitespace(dict, at);
            var end = PdfDictionaryText.SkipValue(dict, start);
            contents = dict[(start + 1)..(end - 1)];
        }

        fonts.DictionaryPatches[pageObjectNumber] = SetDictEntryValue(dict, "Contents",
            "[" + contents + " " + PdfDictionaryText.Reference(newContentObjectNumber) + "]");

        string AddOperators(string operators)
        {
            var number = allocator.Next();
            appended.Add(new(number, BuildStreamObject(number, $"<< /Length {LengthPlaceholder} >>", Encoding.ASCII.GetBytes(operators))));
            return PdfDictionaryText.Reference(number);
        }
    }

    /// <summary>Numeros dos content streams de uma pagina, na ordem do <c>/Contents</c>.</summary>
    private static List<int> ContentObjectNumbers(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber)
    {
        if (sourceBytes.PageContents.TryGetValue(pageObjectNumber, out var cached)) return cached;
        var tree = GetSourcePageTree(sourceBytes, objectMap);
        if (!tree.Leaves.TryGetValue(pageObjectNumber, out var page)) return [];
        return sourceBytes.PageContents[pageObjectNumber] =
            GetPageContentReferences(sourceBytes, objectMap, page.Dictionary).Select(r => r.objNum).ToList();
    }

    // ===================================================================
    //  Passo 5 — agrupar planos por content stream e montar os novos bytes
    // ===================================================================

    // ===================================================================
    //  S14b — imagens
    // ===================================================================

    /// <summary>
    /// Chaves de um XObject de imagem que descrevem <b>os pixels</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 3 da S14b.</b> Ao trocar a imagem por uma de dimensoes
    /// diferentes, deixar qualquer uma destas chaves apontando para a imagem
    /// <i>antiga</i> e corrupcao silenciosa: o <c>/SMask</c> orfao faz o leitor
    /// aplicar uma mascara do tamanho errado (a imagem sai invisivel ou como
    /// lixo) e o <c>/Decode</c> antigo reinterpreta os canais novos com a escala
    /// antiga. Nenhum dos dois produz erro de sintaxe — o <c>qpdf --check</c>
    /// passa.
    /// </para>
    /// <para>
    /// A lista e exaustiva de proposito: e o conjunto de chaves de imagem da
    /// ISO 32000-1 (Tabela 89) mais <c>/Length</c>, que e do stream.
    /// </para>
    /// </remarks>
    private static readonly string[] PixelDependentImageKeys =
        ["Width", "Height", "ColorSpace", "BitsPerComponent", "Filter", "Decode",
         "SMask", "SMaskInData", "Mask", "Matte", "ImageMask", "DecodeParms", "Interpolate", "Length",
         "F", "FFilter", "FDecodeParms", "Alternates"];

    /// <summary>
    /// Redefine o XObject da imagem com os bytes novos, preservando o que nao
    /// depende dos pixels.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que redefinir o objeto e a operacao certa para "trocar o logo".</b>
    /// O content stream nao muda em nada — o <c>Do</c>, o <c>cm</c> e o <c>q</c>
    /// que posicionam a imagem continuam intactos, entao <b>posicao e tamanho
    /// ficam preservados de graca</b>, sem recalcular matriz nenhuma.
    /// </para>
    /// <para>
    /// <b>E por isso que e uma operacao global.</b> O objeto e um so: se ele for
    /// desenhado em outra pagina, a troca atinge a outra tambem. Quem decide
    /// isso e o <see cref="ImageEngine.PlanReplacement"/>, contando as
    /// referencias no documento inteiro.
    /// </para>
    /// </remarks>
    private static AppendedObject ImageDefinition(int number, string dictionary, ImageXObjectStream stream,
        ObjectNumberAllocator allocator, List<AppendedObject> appended)
    {
        if (stream.CompressedAlpha is { } alpha)
        {
            var mask = allocator.Next();
            var maskDictionary = $"<< /Type /XObject /Subtype /Image /Width {stream.Width} /Height {stream.Height} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode /Length {LengthPlaceholder} >>";
            appended.Add(new(mask, BuildStreamObject(mask, maskDictionary, alpha)));
            dictionary = SetDictEntryValue(dictionary, "SMask", PdfDictionaryText.Reference(mask));
        }
        return new(number, BuildStreamObject(number, EnsureLengthPlaceholder(dictionary), stream.Data));
    }

    private static int ResolveImageObjectNumber(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        ImageObject image)
    {
        if (!image.InsideFormXObject && !string.IsNullOrWhiteSpace(image.ResourceName))
        {
            var pageObjectNumber = ResolvePageObjectNumber(sourceBytes, objectMap, image.PageIndex);
            if (pageObjectNumber > 0)
            {
                var byName = ResolveXObjectNumber(sourceBytes, objectMap, pageObjectNumber, image.ResourceName);
                if (byName > 0)
                {
                    return byName;
                }
            }
        }

        return (int)image.XObjectObjectNumber;
    }

    /// <summary>
    /// Monta o dicionario do XObject trocado.
    /// </summary>
    /// <remarks>
    /// Estrategia de <b>lista de exclusao</b>, e nao de lista de inclusao: parte
    /// do dicionario antigo e troca so o que depende dos pixels. Assim
    /// <c>/Intent</c>, <c>/Name</c>, <c>/OC</c>, <c>/StructParent</c> e qualquer
    /// chave que esta sessao nem conhece continuam valendo — uma lista de
    /// inclusao os perderia em silencio.
    /// </remarks>
    private static string ReplaceImageDictionary(string oldDictionary, ImageXObjectStream stream)
    {
        var dict = oldDictionary;
        foreach (var key in PixelDependentImageKeys)
        {
            dict = PdfDictionaryText.RemoveEntry(dict, key);
        }

        dict = InsertImageEntry(dict, "Width", Num(stream.Width));
        dict = InsertImageEntry(dict, "Height", Num(stream.Height));
        dict = InsertImageEntry(dict, "ColorSpace", "/" + stream.ColorSpace);
        dict = InsertImageEntry(dict, "BitsPerComponent", "8");
        dict = InsertImageEntry(dict, "Filter", "/" + stream.FilterName);

        // O /Length antigo saiu junto com as chaves de pixel (o valor era da
        // imagem antiga) e TEM de voltar como placeholder: BuildStreamObject e
        // quem preenche. Sem ele o objeto sai sem /Length, e um stream sem
        // /Length nao tem fim conhecido — o leitor simplesmente nao ve a imagem,
        // sem erro de sintaxe e sem aviso.
        return EnsureLengthPlaceholder(dict);
    }

    /// <summary>
    /// Garante que o dicionario termina com o <c>/Length</c> que
    /// <see cref="BuildStreamObject"/> preenche.
    /// </summary>
    /// <remarks>
    /// <b>Um stream sem <c>/Length</c> nao e um stream "quebrado com aviso".</b>
    /// O leitor nao sabe onde os dados terminam e <b>nao ve a imagem</b>:
    /// nenhum erro de sintaxe, nenhum diagnostico, o <c>qpdf --check</c> passa.
    /// Foi medido na primeira execucao dos testes de extracao — o sintoma foi
    /// "0 imagens" em vez de excecao.
    /// </remarks>
    private static string EnsureLengthPlaceholder(string dictionary) =>
        InsertImageEntry(
            PdfDictionaryText.RemoveEntry(dictionary, "Length"), "Length", LengthPlaceholder);

    private static string InsertImageEntry(string dict, string name, string value) =>
        PdfDictionaryText.InsertEntry(dict, PdfDictionaryText.EndOfDictionary(dict, 0), name, value);

    // ===================================================================
    //  Passo 4b/5d (S14b) — blocos de imagem novos
    // ===================================================================

    /// <summary>
    /// Aloca o XObject e o content stream de cada bloco de imagem novo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Duas coisas novas por bloco, e nao uma.</b> A imagem precisa de um
    /// objeto <c>/XObject /Subtype /Image</c>, mas <i>desenhar</i> a imagem
    /// precisa de um operador <c>Do</c> — e o content stream da pagina nao pode
    /// ser tocado (regra de ouro). Entao cada bloco ganha tambem um content
    /// stream proprio, anexado ao <c>/Contents</c> da pagina, exatamente como o
    /// bloco de texto novo da S11b.
    /// </para>
    /// <para>
    /// <b>O estado grafico e conferido antes.</b> O trecho desenha em
    /// coordenadas de pagina, o que so e verdade se a CTM no fim dos streams
    /// existentes for a identidade — ver
    /// <see cref="AddContentReference"/>. Um <c>cm</c> vazado por
    /// outra edicao colocaria a imagem no lugar errado.
    /// </para>
    /// </remarks>
    private static List<ImageInsertionEdit> CollectImageInsertions(
        IReadOnlyList<TextEditPlan> plans,
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        ObjectNumberAllocator allocator)
    {
        var result = new List<ImageInsertionEdit>();

        foreach (var plan in plans)
        {
            if (plan.Image is not { CanApply: true, Kind: ImageEditKind.Insert, Stream: { } stream } imageEdit)
            {
                continue;
            }

            var pageIndex = imageEdit.Image.PageIndex;
            var pageObjectNumber = ResolvePageObjectNumber(sourceBytes, objectMap, pageIndex);
            if (pageObjectNumber < 0)
            {
                throw new NotSupportedException(
                    $"Nao foi possivel resolver a pagina {pageIndex} para inserir a imagem.");
            }

            result.Add(new ImageInsertionEdit
            {
                PageObjectNumber = pageObjectNumber,
                ImageObjectNumber = allocator.Next(),
                ContentObjectNumber = allocator.Next(),
                Stream = stream,
                Placement = imageEdit.LocalToPage ?? ModelMatrix.FromBounds(imageEdit.Image.CurrentBounds),
                DisplayFrameCm = imageEdit.LocalToPage.HasValue ? null : ResolveDisplayFrameCm(sourceBytes, objectMap, pageObjectNumber),
            });
        }

        return result;
    }

    /// <summary>
    /// Acrescenta a referencia do XObject novo ao <c>/Resources /XObject</c> de
    /// cada pagina que recebeu um bloco.
    /// </summary>
    /// <remarks>
    /// <b>Um grupo por pagina.</b> Varios blocos na mesma pagina dividem a mesma
    /// sub-lista <c>/XObject</c>: inserir um por vez contra o texto do arquivo
    /// faria o segundo sobrescrever o primeiro — o mesmo motivo pelo qual o
    /// <c>DictionaryPatches</c> e um dicionario e nao uma lista.
    /// </remarks>
    private static void ApplyImageResourcesToOwners(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet result,
        List<ImageInsertionEdit> insertions)
    {
        if (insertions.Count == 0)
        {
            return;
        }

        foreach (var byPage in insertions.GroupBy(i => i.PageObjectNumber))
        {
            var group = byPage.ToList();
            var owner = LocateOwnerResources(
                sourceBytes, objectMap, result, byPage.Key, byPage.Key);

            var resourcesDict = InsertNamedResourceEntries(
                sourceBytes,
                objectMap,
                result,
                owner.ResourcesDict,
                subKey: "XObject",
                prefix: "PSI",
                [.. group.Select(i => i.ImageObjectNumber)],
                (i, name) => group[i].ResourceName = name);

            WriteOwnerResources(result, owner, byPage.Key, resourcesDict);
        }
    }

    /// <summary>
    /// Monta os bytes do content stream de cada bloco e anexa os objetos.
    /// </summary>
    private static void AppendImageInsertions(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        List<ImageInsertionEdit> insertions,
        ObjectNumberAllocator allocator,
        List<AppendedObject> appended)
    {
        foreach (var insertion in insertions)
        {
            // O content stream novo entra no /Contents da pagina. O
            // AddContentReference ja resolve o caso "referencia unica" -> array,
            // e e o mesmo caminho do bloco de texto novo.
            AddContentReference(
                sourceBytes, objectMap, fonts, insertion.PageObjectNumber, insertion.ContentObjectNumber, allocator, appended);

            appended.Add(ImageDefinition(insertion.ImageObjectNumber, insertion.Stream.Dictionary, insertion.Stream, allocator, appended));

            appended.Add(new AppendedObject(
                insertion.ContentObjectNumber,
                BuildStreamObject(
                    insertion.ContentObjectNumber,
                    $"<< /Length {LengthPlaceholder} >>",
                    BuildImageDrawStream(insertion))));
        }
    }

    /// <summary>
    /// Monta o trecho que desenha o bloco de imagem novo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A imagem e desenhada no quadrado unitario.</b> O <c>cm</c> e o que a
    /// estica ate a caixa que o usuario desenhou; sem ele a imagem sairia com
    /// <b>um ponto</b> de lado, e o sintoma ("inseri e nao apareceu nada") nao
    /// aponta para a matriz.
    /// </para>
    /// <para>
    /// <b>Coordenadas de pagina, direto.</b> O trecho vive num content stream
    /// novo, cuja CTM inicial e a identidade, e
    /// <see cref="AddContentReference"/> ja garantiu que os streams
    /// anteriores nao deixaram matriz pendente. Por isso aqui <b>nao</b> se
    /// aplica o <c>desejado x inverso(CTM)</c> da transformacao: a CTM e a
    /// identidade.
    /// </para>
    /// <para>
    /// <b><c>q</c>/<c>Q</c> em volta.</b> O <c>cm</c> fora de <c>q</c> vazaria
    /// para o resto do stream; dentro, ele morre no <c>Q</c>.
    /// </para>
    /// </remarks>
    private static byte[] BuildImageDrawStream(ImageInsertionEdit insertion)
    {
        var m = insertion.Placement;

        var sb = new StringBuilder();
        sb.Append("q\n");
        if (insertion.DisplayFrameCm is not null)
        {
            sb.Append(insertion.DisplayFrameCm).Append('\n');
        }
        sb.Append(Num(m.A)).Append(' ').Append(Num(m.B)).Append(' ')
            .Append(Num(m.C)).Append(' ').Append(Num(m.D)).Append(' ')
            .Append(Num(m.E)).Append(' ').Append(Num(m.F)).Append(" cm\n");
        sb.Append('/').Append(insertion.ResourceName).Append(" Do\n");
        sb.Append("Q\n");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>
    /// Acrescenta a troca de operador de uma imagem (apagar ou transformar) ao
    /// content stream que a desenha.
    /// </summary>
    private static void AddImageOperatorReplacement(
        Dictionary<int, ContentEdit> editsByContent,
        ImageEditPlan imageEdit, TextEditState state,
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap)
    {
        if (!imageEdit.CanApply || !imageEdit.ReplaceRange.IsValid)
        {
            return;
        }

        var target = ResolveTextTarget(sourceBytes, objectMap, imageEdit.Image.PageIndex, state);

        if (target.ContentObjectNumber < 0)
        {
            throw new InvalidDataException(
                $"Nao foi possivel localizar o content stream '{imageEdit.Image.SourceStreamId}' " +
                $"da imagem {imageEdit.Image.Id}.");
        }

        if (!editsByContent.TryGetValue(target.ContentObjectNumber, out var edit))
        {
            edit = new ContentEdit
            {
                ContentObjectNumber = target.ContentObjectNumber,
                OwnerObjectNumber = target.OwnerObjectNumber,
            };

            editsByContent[target.ContentObjectNumber] = edit;
        }

        // Apagar e substituicao por NADA: o "q ... cm ... Q" que sobra e um
        // no-op que restaura a CTM sozinho. Remover o q/Q junto desbalancearia a
        // pilha e mudaria todo o resto da pagina.
        edit.OperatorReplacements.Add(new OperatorReplacement(
            imageEdit.ReplaceRange.Start,
            imageEdit.ReplaceRange.End,
            imageEdit.ReplacementOperator, WrapOriginalDraw: imageEdit.WrapOriginalDraw));
    }

    private static Dictionary<int, ContentEdit> BuildContentEdits(
        IReadOnlyList<TextEditPlan> plans,
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts, Dictionary<int, ContentEdit> editsByContent, ObjectNumberAllocator allocator, List<AppendedObject> appended)
    {

        foreach (var plan in plans)
        {
            // S11b: bloco novo nao substitui operador nenhum — ele tem um
            // content stream proprio (BuildInsertions) e nao tem OperatorRange.
            if (plan.Insertion is not null)
            {
                continue;
            }

            // S14b: apagar imagem e mover/redimensionar sao troca de operador no
            // content stream — o mesmo mecanismo do texto, com outros bytes.
            // Trocar os BYTES da imagem (Replace) nao passa por aqui: isso e
            // redefinicao de objeto, em BuildImageReplacements.
            if (plan.Image is { } imageEdit)
            {
                if (imageEdit is { Kind: ImageEditKind.Replace, Stream: { } pixels })
                {
                    var image = imageEdit.Image;
                    int? copy = imageEdit.IsolateOccurrence ? allocator.Next() : null;
                    appended.Add(BuildImageReplacement(image, pixels, sourceBytes, objectMap, allocator, appended, copy));
                    var move = image.IsMovedOrResized ? ImageEngine.PlanTransform(image) : null;
                    if (move is { CanApply: false }) throw new InvalidDataException(move.Warning);
                    if (copy is { } local)
                    {
                        int page = ResolvePageObjectNumber(sourceBytes, objectMap, image.PageIndex);
                        var call = PreparePrivateScanImage(sourceBytes, objectMap, fonts, page, image, local);
                        byte[] draw = call.NewOperator;
                        if (move is { WrapOriginalDraw: true })
                        {
                            draw = [.. "q\n"u8, .. move.ReplacementOperator, (byte)'\n', .. draw, .. "\nQ\n"u8];
                            move = null;
                        }
                        AddImageOperatorReplacement(editsByContent, imageEdit with { ReplaceRange = image.Range, ReplacementOperator = draw },
                            plan.State, sourceBytes, objectMap);
                    }
                    if (move is not null) AddImageOperatorReplacement(editsByContent, move, plan.State, sourceBytes, objectMap);
                    continue;
                }
                if (imageEdit.Kind is not (ImageEditKind.Delete or ImageEditKind.Transform))
                {
                    continue;
                }

                AddImageOperatorReplacement(
                    editsByContent, imageEdit, plan.State, sourceBytes, objectMap);
                continue;
            }

            var pageIndex = ParsePageIndex(plan.State.SourceStreamId);
            if (pageIndex < 0)
            {
                throw new NotSupportedException($"SourceStreamId invalido: '{plan.State.SourceStreamId}'.");
            }

            var target = ResolveTextTarget(sourceBytes, objectMap, pageIndex, plan.State);
            if (target.ContentObjectNumber < 0)
            {
                throw new InvalidDataException($"Nao foi possivel localizar o content stream '{plan.State.SourceStreamId}'.");
            }
            if (!objectMap.ContainsKey(target.ContentObjectNumber))
            {
                throw new InvalidDataException($"Content stream {target.ContentObjectNumber} ausente no xref.");
            }

            if (!editsByContent.TryGetValue(target.ContentObjectNumber, out var edit))
            {
                edit = new ContentEdit
                {
                    ContentObjectNumber = target.ContentObjectNumber,
                    OwnerObjectNumber = target.OwnerObjectNumber,
                };

                if (fonts.ContentDictionaryOverrides.TryGetValue(target.ContentObjectNumber, out var dict))
                {
                    edit.DictionaryOverride = dict;
                }

                editsByContent[target.ContentObjectNumber] = edit;
            }

            FontResource? fontResource = null;
            if (plan.VectorPrefix is { } prefix)
            {
                edit.OperatorReplacements.Add(new(plan.State.OperatorRange.Start, plan.State.OperatorRange.End,
                    prefix, WrapOriginalDraw: prefix.Length > 0));
                continue;
            }
            if (plan.EmbeddedFont is not null)
            {
                var key = ReplacementFontKey(target.OwnerObjectNumber, plan);
                fontResource = fonts.ByKey.TryGetValue(key, out var found)
                    ? found
                    : throw new InvalidDataException(
                        $"Recurso de fonte nao preparado para '{plan.EmbeddedFont.FontFilePath}'.");
            }

            var linePrefix = plan.OriginalShowOperator switch
            {
                "'" => "T*\n",
                "\"" => $"{Num(plan.OriginalWordSpacing)} Tw\n{Num(plan.OriginalLetterSpacing)} Tc\nT*\n",
                _ => null
            };
            edit.OperatorReplacements.Add(new OperatorReplacement(
                plan.State.OperatorRange.Start, plan.State.OperatorRange.End,
                plan.Move?.UseOriginalOperator == true ? [] : BuildNewOperator(plan, fontResource),
                plan.Reflow is null ? plan.Move : null,
                plan.Move?.VerticalFont is null ? null : fonts.ByKey[target.OwnerObjectNumber + "|horizontal-position"].ResourceName,
                plan.State.RawFontSize, linePrefix, plan.OriginalQuoteOperand,
                UpdatedText: plan.Move?.UseOriginalOperator == true ? null : plan.NewText));
        }

        // Para cada content stream, decodifica o original e aplica as trocas.
        foreach (var edit in editsByContent.Values)
        {
            string originalDict = edit.DictionaryOverride ?? sourceBytes.ReadDictionary(objectMap[edit.ContentObjectNumber].offset) ?? throw new InvalidDataException("Stream sem dicionário.");
            if (fonts.ContentDictionaryOverrides.TryGetValue(edit.ContentObjectNumber, out var updatedDict))
                originalDict = updatedDict;
            edit.DictionaryOverride = EnsureLengthPlaceholder(PdfDictionaryText.RemoveEntry(
                PdfDictionaryText.RemoveEntry(originalDict, "Filter"), "DecodeParms"));
            var originalStream = ReadDecodedStream(sourceBytes, edit.ContentObjectNumber, objectMap[edit.ContentObjectNumber]);
            edit.NewStreamBytes = ApplyReplacements(originalStream, edit.OperatorReplacements);
        }

        return editsByContent;
    }

    private static byte[] ApplyReplacements(byte[] original, List<OperatorReplacement> replacements)
    {
        UpdateMarkedText(original, replacements);
        if (replacements.Count == 0) return original;
        var slices = new List<(OperatorReplacement Range, byte[] Data)>(replacements.Count);
        long length = original.Length;
        long previousEnd = 0;
        foreach (var r in replacements.OrderBy(r => r.Start))
        {
            if (r.Start < previousEnd || r.End > original.Length || r.End < r.Start)
            {
                throw new InvalidDataException(
                    $"OperatorRange [{r.Start}, {r.End}) inválido ou sobreposto no conteúdo da página de {original.Length} bytes.");
            }

            var replacement = RestoreSwallowedDelimiter(original, r);
            if (r.WrapOriginalDraw)
                replacement = [.. "q\n"u8, .. r.NewOperator, (byte)'\n',
                    .. original.AsSpan((int)r.Start, (int)(r.End - r.Start)), .. "\nQ\n"u8];
            if (r.Move is { } move)
            {
                var show = move.UseOriginalOperator
                    ? r.QuoteOperand is { } bytes ? Encoding.ASCII.GetBytes("<" + Convert.ToHexString(bytes) + "> Tj\n")
                        : original.AsSpan((int)r.Start, (int)(r.End - r.Start)).ToArray() : replacement;
                // A numeric TJ advances along the current font's writing axis. Switch
                // axes without painting glyphs or resetting the current text line matrix.
                string Position(int sign)
                {
                    if (r.PositioningFont is not null)
                    {
                        var size = Num(r.RawFontSize);
                        var source = string.Concat(Encoding.Latin1.GetBytes(move.VerticalFont!).Select(b =>
                            b is >= 33 and <= 126 && !"#()<>[]{}/%".Contains((char)b) ? ((char)b).ToString() : $"#{b:X2}"));
                        return $"/{r.PositioningFont} {size} Tf [{Num(sign * move.HorizontalAdjustment)}] TJ /{source} {size} Tf [{Num(sign * move.VerticalAdjustment)}] TJ";
                    }
                    return sign == 1 ? $"[{Num(move.HorizontalAdjustment)}] TJ\n{Num(move.Rise)} Ts"
                        : $"{Num(move.OriginalRise)} Ts\n[{Num(-move.HorizontalAdjustment)}] TJ";
                }
                var before = Encoding.ASCII.GetBytes(Position(1) + "\n");
                var after = Encoding.ASCII.GetBytes("\n" + Position(-1) + "\n");
                replacement = [.. before, .. show, .. after];
            }
            if (r.LinePrefix is not null) replacement = [.. Encoding.ASCII.GetBytes(r.LinePrefix), .. replacement];

            slices.Add((r, replacement));
            length += replacement.Length - (r.End - r.Start);
            previousEnd = r.End;
        }

        var result = new byte[checked((int)length)];
        int sourceAt = 0, outputAt = 0;
        foreach (var (range, data) in slices)
        {
            var unchanged = (int)range.Start - sourceAt;
            original.AsSpan(sourceAt, unchanged).CopyTo(result.AsSpan(outputAt));
            outputAt += unchanged;
            data.CopyTo(result, outputAt);
            outputAt += data.Length;
            sourceAt = (int)range.End;
        }
        original.AsSpan(sourceAt).CopyTo(result.AsSpan(outputAt));
        return result;
    }

    /// <summary>
    /// Devolve ao texto novo o <b>delimitador</b> que o range do operador
    /// engoliu, quando ele nao termina em delimitador proprio.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>O <see cref="OperatorRange"/> de um operador inclui o branco que o
    /// terminou.</b> O scanner consome o delimitador e registra a posicao
    /// <i>depois</i> dele: no <c>q 100 0 0 50 20 30 cm /Im1 Do Q</c>, o range do
    /// <c>cm</c> e <c>[2,22)</c> — <c>"100 0 0 50 20 30 cm "</c>, com o espaco
    /// final dentro. Medido, nao deduzido.
    /// </para>
    /// <para>
    /// <b>Sem devolver o delimitador, dois tokens se colam.</b> Trocar os
    /// operandos do <c>cm</c> por um texto que <i>nao</i> termina em branco
    /// produz <c>cm/Im1</c> (inofensivo, porque <c>/</c> e delimitador) — mas
    /// produz tambem <c>cm5</c> se o proximo token for um numero, e <c>cm5</c>
    /// nao e operador nenhum: a pagina quebra, e o erro aparece longe da edicao.
    /// </para>
    /// <para>
    /// <b>E e o que torna a gravacao reversivel byte a byte.</b> Quando o texto
    /// novo tem o mesmo comprimento do antigo, devolver o delimitador faz o
    /// content stream voltar <i>identico</i> ao original — o que da um teste
    /// forte: "mover e mover de volta" tem de reconstruir o arquivo, e nao
    /// apenas "parecer igual".
    /// </para>
    /// <para>
    /// <b>Por que aqui, e nao em cada plano.</b> O plano nao le o content stream;
    /// o writer le. E o texto da S11b/S12/S13 ja termina em <c>\n</c> por
    /// construcao (<c>BuildNewOperator</c>), entao a regra e neutra para ele —
    /// fica valendo de uma vez para todo operador que venha a ser reescrito.
    /// </para>
    /// </remarks>
    private static byte[] RestoreSwallowedDelimiter(byte[] current, OperatorReplacement r)
    {
        if (r.NewOperator.Length == 0 || r.End <= r.Start)
        {
            // Substituicao por NADA (apagar imagem): o branco que precede o range
            // continua no lugar e separa os tokens que sobraram.
            return r.NewOperator;
        }

        var swallowed = current[r.End - 1];
        if (!IsPdfWhitespace(swallowed) || IsPdfWhitespace(r.NewOperator[^1]))
        {
            return r.NewOperator;
        }

        var result = new byte[r.NewOperator.Length + 1];
        Array.Copy(r.NewOperator, result, r.NewOperator.Length);
        result[^1] = swallowed;
        return result;
    }

    /// <summary>Branco do PDF (ISO 32000-1 §7.2.2, Tabela 1).</summary>
    private static bool IsPdfWhitespace(byte b) =>
        b is 0x00 or 0x09 or 0x0A or 0x0C or 0x0D or 0x20;

    /// <summary>
    /// Monta o operador de exibicao substituto. O <see cref="TextEditPlan.EncodedBytes"/>
    /// ja traz o operando codificado (escapes para literal, 2 bytes/glifo para
    /// Identity-H); falta apenas delimitar e por o <c>Tj</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>S14 — a troca de fonte.</b> Quando o plano embute uma fonte nova, o
    /// trecho reescrito abre com <c>/PSFn &lt;Tfs&gt; Tf</c> e <b>fecha voltando</b>
    /// para o recurso original. Sem a volta, os operadores seguintes do mesmo
    /// <c>BT</c>/<c>ET</c> desenhariam com a fonte nova — contaminando texto que
    /// o usuario nao editou (armadilha nº 8).
    /// </para>
    /// <para>
    /// O numero do <c>Tf</c> e o <b>cru</b> (<see cref="TextEditState.RawFontSize"/>),
    /// nao o efetivo: a matriz ja esta posicionada, e reemitir o efetivo
    /// aplicaria <c>Tm</c> e o CTM uma segunda vez.
    /// </para>
    /// </remarks>
    private static byte[] BuildNewOperator(TextEditPlan plan, FontResource? fontResource)
    {
        var sb = new StringBuilder();
        var style = plan.Style;

        // Numero do Tf: o novo (troca de corpo, S11b) ou o do arquivo.
        var newRawSize = style?.RawFontSize ?? plan.State.RawFontSize;

        // Recurso do Tf novo: o da fonte embutida quando a familia muda, o
        // proprio recurso do operador quando so o corpo muda (S11b).
        var newResource = fontResource?.ResourceName ?? style?.FontResourceName;

        // Recurso para o qual voltar depois do trecho.
        var restoreResource = fontResource is not null
            ? plan.EmbeddedFont?.OriginalResourceName
            : style?.RestoreFontResourceName;

        if (style?.FillColorOperator is not null)
        {
            sb.Append(style.FillColorOperator).Append('\n');
        }

        if (!string.IsNullOrEmpty(newResource))
        {
            sb.Append('/').Append(newResource).Append(' ')
                .Append(Num(newRawSize)).Append(" Tf\n");
        }

        // Reflow (S13): o bloco vira várias linhas. A primeira fica na baseline
        // original — a matriz de texto ja esta posicionada pelo operador
        // anterior do stream. As seguintes descem um Td.
        if (plan.ShapedLine is { Glyphs: { } glyphs } line && fontResource is not null)
        {
            sb.Append("0 Tc 0 Tw\n");
            AppendPositionedGlyphs(sb, newRawSize, plan.Move?.Rise ?? plan.State.Rise, fontResource, line, glyphs);
            sb.Append(Num(plan.OriginalLetterSpacing)).Append(" Tc ").Append(Num(plan.OriginalWordSpacing)).Append(" Tw\n");
        }
        else if (plan.Reflow is { Lines.Count: > 0 } reflow)
        {
            // Td moves both the text matrix and the line matrix. A TJ offset alone
            // disappears on the second line when its Td resets the text matrix.
            var shiftX = -(plan.Move?.HorizontalAdjustment ?? 0) * plan.State.RawFontSize * plan.State.HorizScale / 100000;
            var shiftY = plan.Move is { } move ? move.Rise - move.OriginalRise : 0;
            if (plan.Move is not null) sb.Append(Num(shiftX)).Append(' ').Append(Num(shiftY)).Append(" Td\n");
            AppendShow(sb, plan, reflow.Lines[0].Encoded);

            if (reflow.Lines.Count > 1)
            {
                var step = reflow.LineStepTextUnits;

                for (var i = 1; i < reflow.Lines.Count; i++)
                {
                    // Desce uma linha. O valor esta em UNIDADES DE TEXTO:
                    // 1 unidade na vertical vale vScale pontos na pagina.
                    sb.Append("0 ").Append(Num(-step)).Append(" Td\n");
                    AppendShow(sb, plan, reflow.Lines[i].Encoded);
                }

                // Volta para a linha original. Sem isto o operador SEGUINTE do
                // content stream herdaria a posicao da ultima linha e todo o
                // resto da pagina se deslocaria — exatamente o que o pixel diff
                // da S13 existe para pegar.
                sb.Append("0 ").Append(Num(step * (reflow.Lines.Count - 1))).Append(" Td\n");
            }
            if (plan.Move is not null) sb.Append(Num(-shiftX)).Append(' ').Append(Num(-shiftY)).Append(" Td\n");
        }
        else if (plan.EncodedSpacing.Count > 0)
        {
            var hex = plan.EncodingKind == TextEncodingKind.HexString;
            sb.Append('[');
            var start = 0;
            foreach (var adjustment in plan.EncodedSpacing)
            {
                AppendSegment(adjustment.Offset);
                sb.Append(' ').Append(Num(adjustment.Amount)).Append(' ');
            }
            AppendSegment(plan.EncodedBytes.Length);
            sb.Append("] TJ\n");

            void AppendSegment(int end)
            {
                if (end == start) return;
                sb.Append(hex ? '<' : '(');
                sb.Append(hex ? Convert.ToHexString(plan.EncodedBytes, start, end - start)
                    : Encoding.Latin1.GetString(plan.EncodedBytes, start, end - start));
                sb.Append(hex ? '>' : ')');
                start = end;
            }
        }
        else
        {
            AppendShow(sb, plan, plan.EncodedBytes);
        }

        // S11b — a volta. A fonte e a cor do trecho seguinte do mesmo
        // BT/ET continuam as do arquivo: sem isto, trocar a cor de um bloco
        // pintaria tudo o que vem depois dele.
        if (!string.IsNullOrEmpty(restoreResource))
        {
            sb.Append('/').Append(restoreResource).Append(' ')
                .Append(Num(plan.State.RawFontSize)).Append(" Tf\n");
        }

        if (style?.RestoreFillColorOperator is not null)
        {
            sb.Append(style.RestoreFillColorOperator).Append('\n');
        }
        if (Math.Abs(plan.ContinuationAdjustment) > 0.000001)
            sb.Append('[').Append(Num(plan.ContinuationAdjustment)).Append("] TJ\n");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>
    /// Emite um operador de exibicao (<c>Tj</c>) com o operando ja codificado.
    /// </summary>
    /// <remarks>
    /// O <see cref="TextEditPlan.EncodedBytes"/> (ou os bytes de cada linha do
    /// reflow) ja trazem os escapes para literal e os 2 bytes por glifo para
    /// <c>Identity-H</c>; falta apenas delimitar e por o <c>Tj</c>.
    /// </remarks>
    private static void AppendShow(StringBuilder sb, TextEditPlan plan, byte[] encoded)
    {
        switch (plan.EncodingKind)
        {
            case TextEncodingKind.HexString:
                sb.Append('<').Append(Convert.ToHexString(encoded));
                sb.Append("> Tj\n");
                break;
            case TextEncodingKind.Literal:
                sb.Append('(');
                AppendBytes(sb, encoded);
                sb.Append(") Tj\n");
                break;
            default:
                throw new NotSupportedException(
                    $"Encoding {plan.EncodingKind} nao suportado pela S12/S13 " +
                    $"para o objeto {plan.State.ObjectId}.");
        }
    }

    /// <summary>
    /// Numero em formato invariante: ponto decimal, sem notacao cientifica nem
    /// separador de milhar (o conteudo do stream e ASCII, nao pt-BR).
    /// </summary>
    private static string Num(double value) =>
        value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    private static void AppendBytes(StringBuilder sb, byte[] bytes)
    {
        // StringBuilder.Append(byte[]) nao existe; anexa byte a byte como char.
        foreach (var b in bytes)
        {
            sb.Append((char)b);
        }
    }

    // ===================================================================
    //  Passo 7 — montar o output (copia + anexos + novo xref/trailer)
    // ===================================================================

    private static void PublishOutput(string outputPath, PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap, List<AppendedObject> appended, long prevXrefOffset)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        string temporary = Path.Combine(directory, $".pdfstudio-{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                WriteOutput(stream, sourceBytes, objectMap, appended, prevXrefOffset);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(outputPath)) SubstituirComReretentativa(temporary, outputPath);
            else File.Move(temporary, outputPath);
        }
        finally { File.Delete(temporary); }
    }

    private static void WriteOutput(Stream ms, PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap, List<AppendedObject> appended, long prevXrefOffset)
    {
        // Copia o arquivo original inteiro (inclui o xref/trailer/%%EOF
        // anteriores, que viram secao interior — valido em incremental update).
        sourceBytes.Stream.Position = 0;
        sourceBytes.Stream.CopyTo(ms);
        if (sourceBytes.Length > 0 && sourceBytes.ByteAt(sourceBytes.Length - 1) is not (10 or 13)) ms.WriteByte(10);

        // Anexa as novas definicoes. Objetos reusados (content streams, /Resources
        // indireto, pagina) e objetos novos de fonte entram na mesma lista.
        var newOffsets = new Dictionary<int, (long offset, int gen)>();
        foreach (var item in appended)
        {
            var generation = objectMap.TryGetValue(item.ObjectNumber, out var previous) ? previous.gen : 0;
            newOffsets[item.ObjectNumber] = (ms.Position, generation);
            if (generation == 0) ms.Write(item.Body);
            else
            {
                var firstLine = Array.IndexOf(item.Body, (byte)'\n');
                if (firstLine < 0) throw new InvalidDataException("Cabeçalho de objeto PDF inválido.");
                ms.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{item.ObjectNumber} {generation} obj")));
                ms.Write(item.Body.AsSpan(firstLine));
            }
        }

        // Novo xref cobrindo todos os objetos; os editados apontam para o novo offset.
        var newXrefOffset = ms.Position;
        var maxObject = WriteNewXref(ms, objectMap, newOffsets, sourceBytes.HighestObject);

        // Novo trailer com /Prev = startxref anterior.
        WriteNewTrailer(ms, sourceBytes, maxObject, newXrefOffset, prevXrefOffset);
    }

    private static byte[] BuildContentStreamObject(ContentEdit edit)
    {
        var dict = edit.DictionaryOverride is null
            ? $"<< /Length {LengthPlaceholder} >>"
            : edit.DictionaryOverride;

        return BuildStreamObject(edit.ContentObjectNumber, dict, edit.NewStreamBytes);
    }

    /// <summary>
    /// Objeto <c>/FontFile2</c>: o arquivo da fonte inteiro, comprimido.
    /// </summary>
    /// <remarks>
    /// <c>/Length1</c> e o tamanho <b>descomprimido</b> — e o que o leitor usa
    /// para validar que o programa da fonte saiu inteiro. Sem ele, alguns
    /// leitores recusam o arquivo embutido.
    /// </remarks>
    private static byte[] BuildFontFileObject(int objectNumber, byte[] fontBytes)
    {
        var compressed = Deflate(fontBytes);

        // Se a compressao nao compensar, grava cru — o PDF continua valido e o
        // /Length1 so faz sentido com /FlateDecode.
        var useFlate = compressed.Length < fontBytes.Length;
        var data = useFlate ? compressed : fontBytes;

        var dict = useFlate
            ? $"<< /Length {LengthPlaceholder} /Filter /FlateDecode /Length1 {fontBytes.Length} >>"
            : $"<< /Length {LengthPlaceholder} /Length1 {fontBytes.Length} >>";

        return BuildStreamObject(objectNumber, dict, data);
    }

    /// <summary>Objeto cujo corpo e apenas um dicionario (sem stream).</summary>
    private static byte[] BuildDictionaryObject(int objectNumber, string dictionary)
    {
        var header = Encoding.ASCII.GetBytes($"{objectNumber} 0 obj\n");
        var footer = Encoding.ASCII.GetBytes("\nendobj\n");
        var dictBytes = Encoding.Latin1.GetBytes(dictionary);

        var output = new byte[header.Length + dictBytes.Length + footer.Length];
        Array.Copy(header, 0, output, 0, header.Length);
        Array.Copy(dictBytes, 0, output, header.Length, dictBytes.Length);
        Array.Copy(footer, 0, output, header.Length + dictBytes.Length, footer.Length);
        return output;
    }

    private static byte[] BuildStreamObject(int objectNumber, string dictionary, byte[] data)
    {
        var resolved = dictionary.Replace(
            LengthPlaceholder,
            data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
            StringComparison.Ordinal);

        var header = Encoding.Latin1.GetBytes($"{objectNumber} 0 obj\n{resolved}\nstream\n");
        var footer = Encoding.ASCII.GetBytes("\nendstream\nendobj\n");
        var output = new byte[header.Length + data.Length + footer.Length];
        Array.Copy(header, 0, output, 0, header.Length);
        Array.Copy(data, 0, output, header.Length, data.Length);
        Array.Copy(footer, 0, output, header.Length + data.Length, footer.Length);
        return output;
    }

    private static byte[] Deflate(byte[] data)
    {
        try
        {
            using var output = new MemoryStream();
            using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(data, 0, data.Length);
            }

            return output.ToArray();
        }
        catch (Exception)
        {
            return data;
        }
    }

    /// <summary>
    /// Escreve o novo xref e devolve o maior numero de objeto coberto.
    /// </summary>
    private static int WriteNewXref(
        Stream ms,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        Dictionary<int, (long offset, int gen)> newOffsets, int maxObj)
    {
        if (newOffsets.Count > 0)
        {
            maxObj = Math.Max(maxObj, newOffsets.Keys.Max());
        }

        var count = maxObj + 1;
        var header = Encoding.ASCII.GetBytes("xref\n");
        ms.Write(header, 0, header.Length);
        var sub = Encoding.ASCII.GetBytes($"0 {count}\n");
        ms.Write(sub, 0, sub.Length);

        for (var i = 0; i < count; i++)
        {
            string entry;
            if (i == 0)
            {
                entry = "0000000000 65535 f \n";
            }
            else if (newOffsets.TryGetValue(i, out var no))
            {
                entry = $"{no.offset:D10} {no.gen:D5} n \n";
            }
            else if (objectMap.TryGetValue(i, out var oo))
            {
                entry = $"{oo.offset:D10} {oo.gen:D5} n \n";
            }
            else
            {
                entry = "0000000000 65535 f \n";
            }

            var entryBytes = Encoding.ASCII.GetBytes(entry);
            if (entryBytes.Length != 20)
            {
                throw new InvalidOperationException($"Entrada de xref com tamanho invalido ({entryBytes.Length} bytes): {entry}");
            }

            ms.Write(entryBytes, 0, entryBytes.Length);
        }

        return maxObj;
    }

    private static void WriteNewTrailer(
        Stream ms, PatchSource sourceBytes, int maxObject,
        long newXrefOffset, long prevXrefOffset)
    {
        var previousTrailer = ReadTrailerDictionary(sourceBytes);
        var rootAt = PdfDictionaryText.FindTopLevelKey(previousTrailer, "Root");
        if (rootAt < 0) throw new InvalidDataException("O trailer do PDF não contém o catálogo.");
        var root = PdfDictionaryText.ReadReference(previousTrailer, rootAt);
        var idArray = ParseIDArray(previousTrailer);
        // /Size e o numero de entradas do xref: tem de cobrir os objetos NOVOS
        // da S14, senao o leitor descarta as fontes embutidas.
        var size = maxObject + 1;

        var sb = new StringBuilder();
        sb.Append("trailer\n<<\n");
        sb.Append("  /Size ").Append(size).Append('\n');
        sb.Append("  /Root ").Append(PdfDictionaryText.ReferenceWithGeneration(root.objNum, root.gen)).Append('\n');
        var infoAt = PdfDictionaryText.FindTopLevelKey(previousTrailer, "Info");
        if (infoAt >= 0 && PdfDictionaryText.ReadReference(previousTrailer, infoAt) is { objNum: > 0 } info)
            sb.Append("  /Info ").Append(PdfDictionaryText.ReferenceWithGeneration(info.objNum, info.gen)).Append('\n');
        if (idArray is not null)
        {
            sb.Append("  /ID [").Append(idArray).Append("]\n");
        }

        sb.Append("  /Prev ").Append(prevXrefOffset).Append('\n');
        sb.Append(">>\n");
        sb.Append("startxref\n").Append(newXrefOffset).Append('\n');
        sb.Append("%%EOF\n");

        var trailerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        ms.Write(trailerBytes, 0, trailerBytes.Length);
    }

    // ===================================================================
    //  Parse do PDF
    // ===================================================================

    /// <summary>Offset do ultimo xref (valor apos o ultimo <c>startxref</c>).</summary>
    private static long FindLastTrailerOffset(PatchSource bytes)
    {
        var eof = bytes.Find("%%EOF", 0, bytes.Length, backwards: true);
        if (eof < 0) throw new InvalidDataException("PDF sem %%EOF.");
        var startxref = bytes.Find("startxref", 0, eof, backwards: true);
        if (startxref < 0) throw new InvalidDataException("PDF sem startxref antes de %%EOF.");
        long start = startxref + "startxref".Length;
        while (start < eof && IsWs((byte)bytes.ByteAt(start))) start++;
        var digits = ParseDigits(bytes.Read(start, Math.Min(32, eof - start)), 0);
        if (digits < 0) throw new InvalidDataException("startxref sem offset numerico.");
        return digits;
    }

    private static void RejectUnsupportedFeatures(PatchSource bytes, bool permitirPerdaDeAssinatura = false)
    {
        // A REGRA NAO MORA AQUI (S26b). A varredura dos marcadores e o veredito
        // ficam em SuporteDeGravacao: a abertura consulta a MESMA medida para
        // oferecer a copia editavel antes de o usuario editar. Duas listas de
        // marcadores divergiriam no primeiro marcador novo, e o sintoma seria a
        // tela prometer gravacao que o Ctrl+S recusa.
        bytes.Stream.Position = 0;
        var suporte = SuporteDeGravacao.Avaliar(bytes.Stream, permitirPerdaDeAssinatura);

        if (!suporte.PodeGravar)
        {
            throw new NotSupportedException(suporte.Mensagem);
        }
    }

    private static bool ContainsToken(byte[] bytes, string token) =>
        SuporteDeGravacao.Contem(bytes, token);

    private static Dictionary<int, (long offset, int gen)> BuildObjectMap(PatchSource bytes, long lastXrefOffset)
    {
        var map = new Dictionary<int, (long offset, int gen)>();
        var current = lastXrefOffset;
        // Percorre a cadeia /Prev. O ultimo xref e lido primeiro; as secoes
        // anteriores so preenchem o que faltar (objeto ja presente nao e
        // sobrescrito), entao a definicao MAIS RECENTE vence — correto para
        // incrementais encadeados.
        var visited = new HashSet<long>();
        var seenObjects = new HashSet<int>();
        while (current >= 0)
        {
            if (current >= bytes.Length || !visited.Add(current))
                throw new InvalidDataException("A cadeia de referências cruzadas contém um deslocamento inválido ou um ciclo.");
            var trailerStart = bytes.Find("trailer", current, bytes.Length);
            if (trailerStart < 0) throw new InvalidDataException("Trailer ausente na tabela de referências cruzadas.");
            ParseXrefSection(bytes.Read(current, trailerStart - current), 0, map, seenObjects);
            var startxrefPos = bytes.Find("startxref", trailerStart, bytes.Length);
            if (startxrefPos < 0) throw new InvalidDataException("Fim da tabela de referências cruzadas ausente.");
            current = ParsePrevOffset(Encoding.Latin1.GetString(bytes.Read(trailerStart, startxrefPos - trailerStart)));
        }

        bytes.HighestObject = seenObjects.Count > 0 ? seenObjects.Max() : 0;
        return map;
    }

    /// <summary>
    /// Le as subsecoes do xref a partir de <paramref name="start"/> (que pode
    /// apontar para a palavra "xref" ou para o primeiro cabecalho de
    /// subsecao). Para cada objeto 'n', registra o offset apenas se ainda nao
    /// estiver no mapa — assim a secao mais recente (lida primeiro) prevalece.
    /// Tolerante a entradas de 19 ou 20 bytes.
    /// </summary>
    private static void ParseXrefSection(byte[] bytes, int start, Dictionary<int, (long offset, int gen)> map,
        HashSet<int> seenObjects)
    {
        var p = start;
        // Pula a palavra "xref" caso o offset aponte para ela.
        if (p + 4 <= bytes.Length && bytes[p] == (byte)'x' && bytes[p + 1] == (byte)'r'
            && bytes[p + 2] == (byte)'e' && bytes[p + 3] == (byte)'f')
        {
            p += 4;
            while (p < bytes.Length && IsWs(bytes[p])) p++;
        }

        while (p < bytes.Length)
        {
            while (p < bytes.Length && IsWs(bytes[p])) p++;
            if (p >= bytes.Length) break;

            var firstStart = p;
            while (p < bytes.Length && bytes[p] >= (byte)'0' && bytes[p] <= (byte)'9') p++;
            if (p == firstStart) break;
            var first = int.Parse(Encoding.ASCII.GetString(bytes, firstStart, p - firstStart));

            while (p < bytes.Length && IsWs(bytes[p])) p++;
            var countStart = p;
            while (p < bytes.Length && bytes[p] >= (byte)'0' && bytes[p] <= (byte)'9') p++;
            if (p == countStart) break;
            var count = int.Parse(Encoding.ASCII.GetString(bytes, countStart, p - countStart));

            for (var i = 0; i < count; i++)
            {
                while (p < bytes.Length && IsWs(bytes[p])) p++;
                if (p + 10 > bytes.Length) return;

                // offset: 10 digitos.
                var offset = long.Parse(Encoding.ASCII.GetString(bytes, p, 10));
                p += 10;
                if (p >= bytes.Length || bytes[p] != (byte)' ') return;
                p++; // espaco apos offset

                // geracao: 5 digitos.
                if (p + 5 > bytes.Length) return;
                var gen = int.Parse(Encoding.ASCII.GetString(bytes, p, 5));
                p += 5;
                if (p >= bytes.Length || bytes[p] != (byte)' ') return;
                p++; // espaco apos geracao

                // tipo 'n' ou 'f'.
                if (p >= bytes.Length) return;
                var kind = (char)bytes[p];
                p++;

                // EOL (1 ou 2 bytes).
                if (p < bytes.Length && bytes[p] == (byte)'\r') p++;
                if (p < bytes.Length && bytes[p] == (byte)'\n') p++;

                int key = checked(first + i);
                if (kind is 'f' or 'n' && seenObjects.Add(key) && kind == 'n') map.Add(key, (offset, gen));
            }
        }
    }

    private static long ParsePrevOffset(string trailerText)
    {
        int keyEnd = PdfDictionaryText.FindTopLevelKey(trailerText, "Prev");
        if (keyEnd < 0) return -1;
        int i = PdfDictionaryText.SkipWhitespace(trailerText, keyEnd);
        var start = i;
        while (i < trailerText.Length && trailerText[i] >= '0' && trailerText[i] <= '9') i++;
        if (i == start) return -1;
        return long.Parse(trailerText.AsSpan(start, i - start), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Resolve quem desenha o texto e qual e o content stream dele.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>p{page}/c{n}</c> → o dono e a pagina e o stream e <c>/Contents</c>.
    /// </para>
    /// <para>
    /// <c>p{page}/c{n}/{Nome}</c> → o texto esta dentro de um <b>Form XObject</b>:
    /// o dono e o proprio XObject (e o <c>/Resources</c> dele que precisa do
    /// recurso novo — armadilha nº 7) e o content stream <b>e o mesmo objeto</b>,
    /// porque o stream do XObject e o conteudo dele.
    /// </para>
    /// <para>
    /// <b>Antes da S14 este caminho nao existia e o XObject caia no stream da
    /// pagina</b>: o <c>OperatorRange</c> (medido no stream do XObject) era
    /// aplicado no stream errado. Os intervalos quase nunca coincidem, entao o
    /// resultado pratico era uma excecao ou — pior — bytes trocados no lugar
    /// errado. Agora ou resolve, ou recusa.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Quem desenha o texto (dono do <c>/Resources</c>), qual content stream e
    /// em que pagina — as tres informacoes que o passo de fontes precisa.
    /// </summary>
    /// <remarks>
    /// A pagina e necessaria mesmo quando o dono e um Form XObject: o XObject
    /// nao tem <c>/Parent</c> e herda os <c>/Resources</c> <b>da pagina</b>.
    /// </remarks>
    private static (int OwnerObjectNumber, int ContentObjectNumber, int PageObjectNumber) ResolveTarget(
        PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageIndex,
        string streamId)
    {
        var pageObjectNumber = ResolvePageObjectNumber(bytes, objectMap, pageIndex);
        if (pageObjectNumber < 0)
        {
            return (-1, -1, -1);
        }

        var xObjectName = XObjectNameOf(streamId);
        if (xObjectName is null)
        {
            var content = ResolvePageContentObjectNumber(bytes, objectMap, pageObjectNumber, streamId);
            return (pageObjectNumber, content, pageObjectNumber);
        }

        var xObjectNumber = ResolveXObjectNumber(bytes, objectMap, pageObjectNumber, xObjectName);
        return xObjectNumber < 0
            ? (-1, -1, -1)
            : (xObjectNumber, xObjectNumber, pageObjectNumber);
    }

    private static int ResolvePageObjectNumber(
        PatchSource bytes, IReadOnlyDictionary<int, (long offset, int gen)> objectMap, int pageIndex)
    {
        if (pageIndex < 0) return -1;
        var pages = GetSourcePageTree(bytes, objectMap).PageOrder;
        return pageIndex < pages.Count ? pages[pageIndex] : -1;
    }

    private static PdfPageTree GetSourcePageTree(PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> map) =>
        bytes.PageTree ??= PdfPageTree.Read(ReadPagesRoot(bytes, map), new SourceObjectReader(bytes, map, null));

    /// <summary>
    /// Monta o operador <c>cm</c> que transforma coordenadas do espaco exibido
    /// da pagina (com <c>/Rotate</c> e <c>/CropBox</c> ja aplicados, onde o
    /// usuario arrasta na tela) para o espaco nativo do content stream. Devolve
    /// <c>null</c> quando a pagina tem rotacao 0 e origem (0, 0), preservando o
    /// stream sem bytes extras.
    /// </summary>
    private static int AddMarkupAppearance(PdfAnnotationItem annotation, ModelBounds rectangle, string? displayFrameCm,
        int fontNumber, ObjectNumberAllocator allocator, List<AppendedObject> appended)
    {
        var number = allocator.Next();
        var bounds = $"{Num(rectangle.Left)} {Num(rectangle.Bottom)} {Num(rectangle.Right)} {Num(rectangle.Top)}";
        var opacity = Num(Math.Clamp(annotation.Opacity, 0, 1));
        var blend = annotation.Kind == PdfAnnotationKind.Highlight ? " /BM /Multiply" : "";
        var state = $"<< /Type /ExtGState /CA {opacity} /ca {opacity}{blend} >>";
        var resources = $"<< /Font << /F {fontNumber} 0 R >> /ExtGState << /Ink {state} >> >>";
        byte[] paint;
        if (annotation.StampImageData is { } data)
        {
            var image = ImageStreamBuilder.BuildFromBytes(data, annotation.Text);
            if (!image.CanApply) throw new InvalidDataException(image.Warning);
            var imageNumber = allocator.Next();
            appended.Add(ImageDefinition(imageNumber, image.Dictionary, image, allocator, appended));
            resources = SetDictEntryValue(resources, "XObject", $"<< /Picture {imageNumber} 0 R >>");
            var box = annotation.Bounds;
            paint = Encoding.ASCII.GetBytes($"q\n{displayFrameCm}\n{Num(box.Width)} 0 0 {Num(box.Height)} {Num(box.Left)} {Num(box.Bottom)} cm /Picture Do\nQ\n");
        }
        else paint = PdfAnnotationEngine.BuildOverlayContentStream([annotation], "F", "Ink", "Ink", displayFrameCm);
        appended.Add(new(number, BuildStreamObject(number,
            $"<< /Type /XObject /Subtype /Form /BBox [{bounds}] /Resources {resources} /Length {LengthPlaceholder} >>",
            [.. "/Ink gs\n"u8, .. paint])));
        return number;
    }

    private static string? ResolveDisplayFrameCm(
        PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber)
    {
        var (rotation, box) = ResolvePageRotationAndBox(bytes, objectMap, pageObjectNumber);
        if (rotation == 0 && Math.Abs(box.Left) < 1e-6 && Math.Abs(box.Bottom) < 1e-6)
        {
            return null;
        }

        var m = ModelMatrix.DisplayToPage(box, rotation);
        return $"{Num(m.A)} {Num(m.B)} {Num(m.C)} {Num(m.D)} {Num(m.E)} {Num(m.F)} cm";
    }

    private static (int Rotation, ModelBounds Box) ResolvePageRotationAndBox(
        PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber)
    {
        int? rotation = null;
        ModelBounds? cropBox = null;
        ModelBounds? mediaBox = null;

        var current = pageObjectNumber;
        var visited = new HashSet<int>();
        var guard = 0;

        while (current > 0 && visited.Add(current) && guard++ < 32 && objectMap.TryGetValue(current, out var entry))
        {
            var dict = bytes.ReadDictionary(entry.offset);
            if (dict is null)
            {
                break;
            }

            rotation ??= PdfPageTree.ReadInt(dict, "/Rotate");
            cropBox ??= ReadBoxEntry(bytes, objectMap, dict, "CropBox");
            mediaBox ??= ReadBoxEntry(bytes, objectMap, dict, "MediaBox");

            current = ParseDictRef(dict, "/Parent");
        }

        var normRot = rotation is { } r ? (((r % 360) + 360) % 360) : 0;
        if (normRot is not (0 or 90 or 180 or 270))
        {
            normRot = 0;
        }

        var media = mediaBox is { IsEmpty: false } mb ? mb : cropBox ?? new ModelBounds(0, 0, 595.28, 841.89);
        var effectiveBox = media.VisibleCrop(cropBox);

        return (normRot, effectiveBox);
    }

    private static ModelBounds? ReadBoxEntry(
        PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        string dict,
        string key)
    {
        return ReadNumericArray(bytes, objectMap, dict, key) is [var l, var b, var r, var t]
            ? ModelBounds.FromEdges(l, b, r, t) : null;
    }

    private static List<double>? ReadNumericArray(PatchSource bytes, IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        var valueAt = PdfDictionaryText.SkipWhitespace(dict, at);
        if (valueAt >= dict.Length) return null;
        string arrayText;
        if (dict[valueAt] == '[')
        {
            var end = PdfDictionaryText.SkipValue(dict, valueAt);
            arrayText = dict[valueAt..end];
        }
        else
        {
            var reference = PdfDictionaryText.ReadReference(dict, valueAt);
            if (reference.objNum <= 0 || !objectMap.TryGetValue(reference.objNum, out var entry))
            {
                return null;
            }

            var objText = Encoding.Latin1.GetString(ReadObjectBytes(bytes, entry.offset));
            var lb = objText.IndexOf('[');
            var rb = lb >= 0 ? objText.IndexOf(']', lb) : -1;
            if (lb < 0 || rb < 0)
            {
                return null;
            }

            arrayText = objText[lb..(rb + 1)];
        }

        return ParseRealArray(arrayText);
    }

    private static List<double> ParseRealArray(string arrayText)
    {
        var list = new List<double>(4);
        var inner = arrayText.Trim('[', ']', ' ', '\t', '\r', '\n');
        foreach (var part in inner.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(
                    part,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var value))
            {
                list.Add(value);
            }
        }

        return list;
    }

    private static int ResolvePageContentObjectNumber(
        PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber,
        string streamId)
    {
        if (!objectMap.ContainsKey(pageObjectNumber)) return -1;
        var refs = ContentObjectNumbers(bytes, objectMap, pageObjectNumber);
        var index = ParseContentIndex(streamId);
        return index >= 0 && index < refs.Count ? refs[index] : -1;
    }

    /// <summary>Numero do objeto do Form XObject chamado <paramref name="name"/>.</summary>
    private static int ResolveXObjectNumber(
        PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber,
        string name)
    {
        if (!objectMap.TryGetValue(pageObjectNumber, out var entry)) return -1;
        var pageDict = bytes.ReadDictionary(entry.offset);
        if (pageDict is null) return -1;

        var resourcesDict = FindResources(bytes, objectMap, pageDict)?.Dict;
        if (resourcesDict is null) return -1;

        var xObjectAt = PdfDictionaryText.FindTopLevelKey(resourcesDict, "XObject");
        if (xObjectAt < 0) return -1;

        var valueAt = PdfDictionaryText.SkipWhitespace(resourcesDict, xObjectAt);
        string xObjectDict;
        if (PdfDictionaryText.IsDirectDictionary(resourcesDict, valueAt))
        {
            xObjectDict = PdfDictionaryText.ReadBalancedDictionary(resourcesDict, valueAt) ?? string.Empty;
        }
        else
        {
            var reference = PdfDictionaryText.ReadReference(resourcesDict, valueAt);
            if (reference.objNum < 0 || !objectMap.ContainsKey(reference.objNum)) return -1;
            xObjectDict = bytes.ReadDictionary(objectMap[reference.objNum].offset) ?? string.Empty;
        }

        var entryAt = PdfDictionaryText.FindTopLevelKey(xObjectDict, name);
        if (entryAt < 0) return -1;
        return PdfDictionaryText.ReadReference(xObjectDict, PdfDictionaryText.SkipWhitespace(xObjectDict, entryAt)).objNum;
    }

    /// <summary>Nome do Form XObject em <c>p0/c0/Fm1</c>, ou <c>null</c>.</summary>
    private static string? XObjectNameOf(string sourceStreamId)
    {
        var first = sourceStreamId.IndexOf('/', StringComparison.Ordinal);
        if (first < 0) return null;
        var second = sourceStreamId.IndexOf('/', first + 1);
        if (second < 0) return null;
        var name = sourceStreamId[(second + 1)..];
        return name.Length == 0 ? null : name;
    }

    private static int ParsePageIndex(string sourceStreamId)
    {
        if (string.IsNullOrEmpty(sourceStreamId) || sourceStreamId[0] != 'p') return -1;
        var i = 1;
        while (i < sourceStreamId.Length && sourceStreamId[i] >= '0' && sourceStreamId[i] <= '9') i++;
        return i == 1 ? -1 : int.Parse(sourceStreamId[1..i]);
    }

    private static int ParseContentIndex(string sourceStreamId)
    {
        var i = sourceStreamId.IndexOf("/c", StringComparison.Ordinal);
        if (i < 0) return -1;
        i += 2;
        var s = i;
        while (i < sourceStreamId.Length && sourceStreamId[i] >= '0' && sourceStreamId[i] <= '9') i++;
        return i == s ? -1 : int.Parse(sourceStreamId[s..i]);
    }

    /// <summary>Texto do dicionario <c>&lt;&lt; ... &gt;&gt;</c> de um objeto.</summary>
    private static string? ExtractDictionary(byte[] objectBytes)
    {
        var text = Encoding.Latin1.GetString(objectBytes);
        var start = text.IndexOf("<<", StringComparison.Ordinal);
        return start < 0 ? null : PdfDictionaryText.ReadBalancedDictionary(text, start);
    }

    private static string ReplaceRange(string text, int start, int end, string replacement) =>
        string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(end));

    private static byte[] ReadObjectBytes(PatchSource allBytes, long offset)
    {
        if (offset < 0 || offset >= allBytes.Length) throw new InvalidDataException($"Offset invalido: {offset}");
        var end = allBytes.Find("endobj", offset, allBytes.Length);
        if (end < 0) throw new InvalidDataException("endobj nao encontrado.");
        var marker = allBytes.Find("stream", offset, end);
        if (marker >= 0 && marker + 6 < end && allBytes.ByteAt(marker + 6) is 10 or 13)
        {
            var candidate = allBytes.Read(offset, marker - offset);
            var dictionary = ExtractDictionary(candidate);
            if (dictionary is not null)
            {
                var at = PdfDictionaryText.FindTopLevelKey(dictionary, "Length");
                if (at >= 0)
                {
                    int v = PdfDictionaryText.SkipWhitespace(dictionary, at);
                    if (int.TryParse(dictionary.AsSpan(v, PdfDictionaryText.SkipValue(dictionary, v) - v),
                        System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int length))
                    {
                        var start = marker + 6;
                        if (allBytes.ByteAt(start) == 13) start++;
                        if (start < allBytes.Length && allBytes.ByteAt(start) == 10) start++;
                        if (length > allBytes.Length - start) throw new InvalidDataException("Stream PDF incompleto.");
                        if (start + length > end)
                        {
                            end = allBytes.Find("endobj", start + length, allBytes.Length);
                            if (end < 0) throw new InvalidDataException("Objeto PDF incompleto.");
                        }
                    }
                }
            }
        }
        return allBytes.Read(offset, end + "endobj".Length - offset);
    }

    /// <summary>Le e decodifica o stream de um objeto (sem filtro ou /FlateDecode).</summary>
    private static byte[] ReadDecodedStream(PatchSource allBytes, int number, (long offset, int gen) entry)
    {
        var stream = ExtractRawStream(ReadObjectBytes(allBytes, entry.offset))
            ?? throw new InvalidDataException("Objeto sem stream.");
        var at = PdfDictionaryText.FindTopLevelKey(stream.Dictionary, "Filter");
        if (at < 0)
        {
            LimitedPdfDecoder.CheckSize(stream.Data.Length, PdfStreamDecoder.DefaultLimit);
            return stream.Data;
        }
        var start = PdfDictionaryText.SkipWhitespace(stream.Dictionary, at);
        var filter = stream.Dictionary[start..PdfDictionaryText.SkipValue(stream.Dictionary, start)].Trim();
        if (filter.StartsWith('[') && filter.EndsWith(']')) filter = filter[1..^1].Trim();
        if (filter is "/FlateDecode" or "/Fl" && PdfDictionaryText.FindTopLevelKey(stream.Dictionary, "DecodeParms") < 0)
            return PdfStreamDecoder.Inflate(stream.Data);
        allBytes.Stream.Position = 0;
        using var document = UglyToad.PdfPig.PdfDocument.Open(allBytes.Stream, PdfReadOptions.Create());
        var token = document.Structure.GetObject(new(number, entry.gen))?.Data as UglyToad.PdfPig.Tokens.StreamToken ??
            throw new InvalidDataException("O conteúdo da página não é um stream.");
        if (PdfStreamDecoder.TryDecode(document, token, out var decoded, out var error)) return decoded;
        throw new NotSupportedException($"Não foi possível decodificar o conteúdo do objeto {number}: {error}");
    }

    private static (int rootObjNum, string? idArray) ReadRootAndInfo(PatchSource allBytes)
    {
        var trailer = ReadTrailerDictionary(allBytes);
        return (ParseDictRef(trailer, "/Root"), ParseIDArray(trailer));
    }

    private static string ReadTrailerDictionary(PatchSource allBytes)
    {
        if (allBytes.Trailer is { } cached) return cached;
        var lastXrefOffset = FindLastTrailerOffset(allBytes);
        var trailerStart = allBytes.Find("trailer", lastXrefOffset, allBytes.Length);
        if (trailerStart < 0) throw new InvalidDataException("trailer nao encontrado apos o xref.");
        var startxrefPos = allBytes.Find("startxref", trailerStart, allBytes.Length);
        if (startxrefPos < 0) throw new InvalidDataException("startxref nao encontrado apos o trailer.");
        var trailerText = Encoding.Latin1.GetString(allBytes.Read(trailerStart, startxrefPos - trailerStart));
        var at = trailerText.IndexOf("<<", StringComparison.Ordinal);
        return allBytes.Trailer = at >= 0 && PdfDictionaryText.ReadBalancedDictionary(trailerText, at) is { } dict ? dict :
            throw new InvalidDataException("O dicionário do trailer do PDF está incompleto.");
    }

    private static int ParseDictRef(string text, string key)
    {
        var idx = text.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0) return -1;
        var i = idx + key.Length;
        while (i < text.Length && IsWsChar(text[i])) i++;
        var s = i;
        while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
        if (i == s) return -1;
        return int.Parse(text[s..i]);
    }

    private static string? ParseIDArray(string text)
    {
        var idx = text.IndexOf("/ID", StringComparison.Ordinal);
        if (idx < 0) return null;
        var i = idx + 3;
        while (i < text.Length && IsWsChar(text[i])) i++;
        if (i >= text.Length || text[i] != '[') return null;
        i++;
        var start = i;
        var depth = 1;
        while (i < text.Length && depth > 0)
        {
            if (text[i] == '[') depth++;
            else if (text[i] == ']') depth--;
            i++;
        }

        return text[start..(i - 1)];
    }

    // ===================================================================
    //  Helpers de parsing de dicionario/array (bytes Latin-1)
    // ===================================================================

    private static (int objNum, int gen) ReadDictRef(byte[] dictBytes, string key)
    {
        var text = Encoding.Latin1.GetString(dictBytes);
        var idx = text.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0) return (-1, 0);
        var i = idx + key.Length;
        while (i < text.Length && IsWsChar(text[i])) i++;
        var s = i;
        while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
        if (i == s) return (-1, 0);
        var objNum = int.Parse(text[s..i]);
        while (i < text.Length && IsWsChar(text[i])) i++;
        var gStart = i;
        while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
        var gen = gStart < i ? int.Parse(text[gStart..i]) : 0;
        return (objNum, gen);
    }

    // ===================================================================
    //  Token finders
    // ===================================================================

    private static int FindToken(byte[] bytes, string token) => FindTokenAt(bytes, token, 0, bytes.Length);


    private static int FindLastToken(byte[] bytes, string token) => FindLastTokenBefore(bytes, token, bytes.Length);

    private static int FindLastTokenBefore(byte[] bytes, string token, int endPos)
    {
        var needle = Encoding.Latin1.GetBytes(token);
        var last = -1;
        var p = 0;
        while (p < endPos)
        {
            var found = IndexOf(bytes, needle, p, endPos);
            if (found < 0) break;
            last = found;
            p = found + 1;
        }

        return last;
    }

    private static int FindTokenAt(byte[] bytes, string token, int start, int end)
    {
        var needle = Encoding.Latin1.GetBytes(token);
        return IndexOf(bytes, needle, start, end);
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start, int end)
    {
        var n = needle.Length;
        var last = end - n;
        for (var i = start; i <= last; i++)
        {
            var match = true;
            for (var j = 0; j < n; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }

            if (match) return i;
        }

        return -1;
    }

    private static long ParseDigits(byte[] bytes, int start)
    {
        while (start < bytes.Length && IsWs(bytes[start])) start++;
        var s = start;
        while (start < bytes.Length && bytes[start] >= (byte)'0' && bytes[start] <= (byte)'9') start++;
        return start == s ? -1 : long.Parse(Encoding.ASCII.GetString(bytes, s, start - s));
    }

    private static bool IsWs(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;
    private static bool IsWsChar(char c) => c is '\0' or '\t' or '\n' or '\f' or '\r' or ' ';

    // ===================================================================
    //  Tipos auxiliares
    // ===================================================================

    /// <summary>Uma definicao de objeto a anexar ao final do arquivo.</summary>
    private sealed record AppendedObject(int ObjectNumber, byte[] Body);

    /// <summary>Aloca numeros de objeto acima do maior existente.</summary>
    private sealed class ObjectNumberAllocator(int maxExisting)
    {
        private int _next = maxExisting + 1;

        public int Next() => _next++;
    }

    /// <summary>Um bloco de imagem novo: o XObject, o content stream e o nome do recurso.</summary>
    /// <remarks>
    /// <see cref="ResourceName"/> e preenchido depois da alocacao
    /// (<see cref="ApplyImageResourcesToOwners"/>), porque so faz sentido contra
    /// a sub-lista <c>/XObject</c> existente — e o
    /// <see cref="BuildImageDrawStream"/> depende dele.
    /// </remarks>
    private sealed class ImageInsertionEdit
    {
        public int PageObjectNumber;
        public int ImageObjectNumber;
        public int ContentObjectNumber;
        public string ResourceName = string.Empty;
        public ImageXObjectStream Stream = null!;
        public ModelMatrix Placement;
        public string? DisplayFrameCm;
    }

    /// <summary>Uma fonte embutida, com os tres objetos que ela ocupa.</summary>
    private sealed class FontResource
    {
        public bool PositioningOnly;
        public SortedSet<int> UnicodeCodes { get; } = [];
        public Dictionary<(ushort GlyphId, string Text), ushort> ShapedCids { get; } = [];
        public void AddInsertionLines(IReadOnlyList<TextInsertionLine> lines)
        {
            foreach (var line in lines)
            {
                if (line.Glyphs is null) AddUnicodeText(line.Text);
                else foreach (var glyph in line.Glyphs)
                {
                    var key = (glyph.GlyphId, glyph.ClusterText);
                    if (!ShapedCids.ContainsKey(key))
                        ShapedCids.Add(key, checked((ushort)(ShapedCids.Count + 1)));
                }
            }
        }
        public void AddUnicodeText(string value) => UnicodeCodes.UnionWith(value.EnumerateRunes()
            .Select(r => r.Value).Where(s => s is not (10 or 13)));
        private TrueTypeFontProgram? _program;
        public TrueTypeFontProgram Program => _program ??= TrueTypeFontProgram.Load(Font.FontFile)
            ?? throw new InvalidDataException("Fonte TrueType inválida.");
        public int DescendantNumber;
        public int CidMapNumber;
        public int ToUnicodeNumber;
        public int OwnerObjectNumber;

        /// <summary>Pagina onde o texto esta. Um Form XObject herda os /Resources dela.</summary>
        public int PageObjectNumber;
        public string ResourceName = string.Empty;
        public string Family = string.Empty;
        public string FontFilePath = string.Empty;
        public int FontObjectNumber;
        public int DescriptorObjectNumber;
        public int FontFileObjectNumber;
        public EmbeddedSimpleFont Font = null!;
    }

    /// <summary>Resultado do preparo das fontes novas de um salvamento.</summary>
    private sealed class FontPlanSet
    {
        public HashSet<int> PreparedContentPages { get; } = [];
        public Dictionary<string, FontResource> ByKey { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Redefinicoes de dicionario, por numero de objeto
        /// (<c>/Resources</c> da pagina, <c>/Font</c> indireto, pagina com o
        /// <c>/Contents</c> novo).
        /// </summary>
        /// <remarks>
        /// <b>Dictionary, nao List — S11b.</b> Um mesmo objeto pode precisar de
        /// duas edicoes no mesmo salvamento: a pagina que recebe a fonte nova
        /// (<c>/Resources</c> direto) <b>e</b> o content stream novo
        /// (<c>/Contents</c>). Com uma lista, as duas definicoes iriam para o
        /// arquivo e o xref apontaria para a ultima — a outra edicao sumiria em
        /// silencio. Com o dicionario, a segunda edicao parte do texto ja
        /// alterado pela primeira.
        /// </remarks>
        public Dictionary<int, string> DictionaryPatches { get; } = [];

        /// <summary>
        /// Dicionarios de Form XObject que precisa ser reescrito junto com o
        /// stream (o objeto e os dois ao mesmo tempo).
        /// </summary>
        public Dictionary<int, string> ContentDictionaryOverrides { get; } = [];
    }

    /// <summary>Um bloco novo a gravar: content stream proprio e pagina de destino.</summary>
    private sealed class InsertionEdit
    {
        public int PageObjectNumber;
        public int ContentObjectNumber;
        public TextInsertionPlan Plan = null!;
        public FontResource Font = null!;
        public byte[] StreamBytes = [];
    }

    private sealed class ContentEdit
    {
        public int ContentObjectNumber;
        public int OwnerObjectNumber;
        public string? DictionaryOverride;
        public List<OperatorReplacement> OperatorReplacements { get; } = new();
        public byte[] NewStreamBytes { get; set; } = Array.Empty<byte>();
    }

    private readonly record struct OperatorReplacement(long Start, long End, byte[] NewOperator, TextMovePlan? Move = null,
        string? PositioningFont = null, double RawFontSize = 0, string? LinePrefix = null, byte[]? QuoteOperand = null,
        bool WrapOriginalDraw = false, string? UpdatedText = null);

    // ===================================================================
    //  S15 — arvore de paginas: leitura e gravacao
    // ===================================================================

    /// <summary>
    /// Le a arvore de paginas de um arquivo. Publico porque a UI precisa saber
    /// quantas paginas existem e qual objeto cada uma ocupa antes de salvar.
    /// </summary>
    public static PdfPageTree ReadPageTree(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        using var bytes = new PatchSource(pdfPath);
        var map = BuildObjectMap(bytes, FindLastTrailerOffset(bytes));
        var pagesObjectNumber = ReadPagesRoot(bytes, map);
        return PdfPageTree.Read(pagesObjectNumber, new SourceObjectReader(bytes, map, null));
    }

    /// <summary>Numero do objeto <c>/Pages</c> raiz (via <c>/Root</c> do trailer).</summary>
    private static int ReadPagesRoot(
        PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> map)
    {
        var (rootObjNum, _) = ReadRootAndInfo(bytes);
        if (rootObjNum <= 0 || !map.TryGetValue(rootObjNum, out var catalogEntry))
        {
            throw new InvalidDataException("Nao foi possivel localizar o catalogo do PDF.");
        }

        var catalog = bytes.ReadDictionary(catalogEntry.offset);
        if (catalog is null)
        {
            throw new InvalidDataException("Catalogo sem dicionario legivel.");
        }

        var pages = ParseDictRef(catalog, "/Pages");
        if (pages <= 0)
        {
            throw new InvalidDataException("Catalogo sem /Pages.");
        }

        return pages;
    }

    /// <summary>
    /// Monta o plano da arvore de paginas dentro do <c>Apply</c>.
    /// </summary>
    /// <remarks>
    /// <b>Por que recebe os dicionarios ja remendados.</b> O <c>/Resources</c> de
    /// uma pagina pode morar no proprio objeto da pagina — e a o passe de fontes
    /// (S14/S11b) remenda o <b>mesmo</b> objeto que o plano de pagina remenda
    /// para escrever <c>/Rotate</c>. Se o plano lesse o dicionario original, um
    /// dos dois remendos seria perdido: o ultimo objeto anexado e o que o xref
    /// aponta. Lendo o remendo anterior, o plano o preserva.
    /// </remarks>
    private static PageTreePlan BuildPageTreePlan(
        PatchSource sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        PageSequence pages,
        ObjectNumberAllocator allocator,
        IReadOnlyDictionary<int, string> overrides)
    {
        var rootObjectNumber = ReadPagesRoot(sourceBytes, objectMap);
        var reader = new SourceObjectReader(sourceBytes, objectMap, overrides);
        var tree = PdfPageTree.Read(rootObjectNumber, reader);
        return PageTreePlanner.Build(pages, tree, reader, allocator.Next, ReadRootAndInfo(sourceBytes).rootObjNum);
    }

    /// <summary>
    /// Leitura de objetos por numero, sobre os bytes do arquivo.
    /// </summary>
    private sealed class SourceObjectReader(
        PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> map,
        IReadOnlyDictionary<int, string>? overrides)
        : IPdfObjectReader
    {
        public string? ObjectBodyOf(int objectNumber)
        {
            if (overrides is not null && overrides.TryGetValue(objectNumber, out var value)) return value;
            if (!map.TryGetValue(objectNumber, out var entry)) return null;
            var text = Encoding.Latin1.GetString(ReadObjectBytes(bytes, entry.offset));
            var header = text.IndexOf("obj", StringComparison.Ordinal);
            if (header < 0) return null;
            var start = PdfDictionaryText.SkipWhitespace(text, header + 3);
            return text[start..PdfDictionaryText.SkipValue(text, start)];
        }

        public string? DictionaryOf(int objectNumber)
        {
            if (overrides is not null && overrides.TryGetValue(objectNumber, out var patched))
            {
                return patched;
            }

            return map.TryGetValue(objectNumber, out var entry)
                ? bytes.ReadDictionary(entry.offset)
                : null;
        }

        public (string Dictionary, byte[] Data)? RawStreamOf(int objectNumber)
        {
            if (!map.TryGetValue(objectNumber, out var entry))
            {
                return null;
            }

            return ExtractRawStream(ReadObjectBytes(bytes, entry.offset));
        }
    }

    /// <summary>
    /// Dicionario e bytes <b>crus</b> do stream de um objeto (sem decodificar).
    /// </summary>
    /// <remarks>
    /// Crus de proposito: a duplicata da S15 copia o content stream byte a byte,
    /// com o filtro que ele ja tinha. Decodificar e recodificar mudaria os bytes
    /// de toda pagina duplicada sem necessidade.
    /// </remarks>
    private static (string Dictionary, byte[] Data)? ExtractRawStream(byte[] objectBytes)
    {
        var dictionary = ExtractDictionary(objectBytes);
        if (dictionary is null) return null;
        var dictStart = FindToken(objectBytes, "<<");
        int keyword = dictStart + dictionary.Length;
        while (keyword < objectBytes.Length && IsWs(objectBytes[keyword])) keyword++;
        if (!objectBytes.AsSpan(keyword).StartsWith("stream"u8)) return null;
        int start = keyword + 6;
        if (start < objectBytes.Length && objectBytes[start] == '\r') start++;
        if (start < objectBytes.Length && objectBytes[start] == '\n') start++;

        int lengthAt = PdfDictionaryText.FindTopLevelKey(dictionary, "Length");
        if (lengthAt >= 0)
        {
            int v = PdfDictionaryText.SkipWhitespace(dictionary, lengthAt);
            if (int.TryParse(dictionary.AsSpan(v, PdfDictionaryText.SkipValue(dictionary, v) - v),
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int length))
            {
                if (length > objectBytes.Length - start) throw new InvalidDataException("Stream PDF incompleto.");
                return (dictionary, objectBytes.AsSpan(start, length).ToArray());
            }
        }

        int end = FindLastToken(objectBytes, "endstream");
        if (end < start) throw new InvalidDataException("Fim do stream PDF ausente.");
        if (end > start && objectBytes[end - 1] == '\n') end--;
        if (end > start && objectBytes[end - 1] == '\r') end--;
        return (dictionary, objectBytes.AsSpan(start, end - start).ToArray());
    }
}
