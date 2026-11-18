using System.IO.Compression;
using System.Text;
using PDFStudio.Core.Annotations;
using PDFStudio.Core.Forms;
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
public sealed class IncrementalPatchWriter : IPatchWriter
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

        var sourceBytes = File.ReadAllBytes(sourcePath);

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

        // 4. S14/S11b: fontes novas. Aloca numeros de objeto acima do maior
        //    existente e descobre onde cada recurso novo entra. Cobre as duas
        //    origens: troca de fonte de um trecho e bloco de texto novo.
        var allocator = new ObjectNumberAllocator(objectMap.Keys.Max());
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
        var editsByContent = BuildContentEdits(plans, sourceBytes, objectMap, fonts);

        // 5b. S11b: blocos de texto novo. Cada um ganha um content stream
        //     proprio, anexado ao /Contents da pagina — nenhum operador
        //     existente e tocado.
        var insertions = BuildInsertions(plans, sourceBytes, objectMap, allocator, fonts);

        // 5c. S14b: troca de imagem. Redefine o proprio objeto do XObject com os
        //     bytes novos — o content stream nao muda, entao posicao e tamanho
        //     ficam preservados sem recalcular matriz nenhuma.
        var imageReplacements = BuildImageReplacements(plans, sourceBytes, objectMap);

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
        var appended = new List<AppendedObject>();
        foreach (var edit in editsByContent.Values)
        {
            appended.Add(new AppendedObject(edit.ContentObjectNumber, BuildContentStreamObject(edit)));
        }

        appended.AddRange(imageReplacements);
        AppendImageInsertions(sourceBytes, objectMap, fonts, imageInsertions, appended);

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
            appended.Add(new AppendedObject(
                font.FontFileObjectNumber, BuildFontFileObject(font.FontFileObjectNumber, font.Font.FontFile)));
            appended.Add(new AppendedObject(
                font.DescriptorObjectNumber,
                BuildDictionaryObject(
                    font.DescriptorObjectNumber,
                    font.Font.BuildDescriptorDictionary(font.FontFileObjectNumber))));
            appended.Add(new AppendedObject(
                font.FontObjectNumber,
                BuildDictionaryObject(
                    font.FontObjectNumber,
                    font.Font.BuildFontDictionary(font.DescriptorObjectNumber))));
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
        var output = BuildOutput(sourceBytes, objectMap, appended, lastXrefOffset);

        // 8. Gravacao atomica: .tmp + replace/move.
        var tmpPath = outputPath + ".tmp";
        File.WriteAllBytes(tmpPath, output);
        if (File.Exists(outputPath))
        {
            SubstituirComReretentativa(tmpPath, outputPath);
        }
        else
        {
            File.Move(tmpPath, outputPath);
        }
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

        var targetPages = pages.Where(p => p.Annotations.Count > 0 || p.FormFields.Any(f => f.IsModified)).ToList();
        if (targetPages.Count == 0 && !writeOutlines)
        {
            return;
        }

        var sourceBytes = File.ReadAllBytes(sourcePath);
        var lastXrefOffset = FindLastTrailerOffset(sourceBytes);
        RejectUnsupportedFeatures(sourceBytes, permitirPerdaDeAssinatura);

        var objectMap = BuildObjectMap(sourceBytes, lastXrefOffset);
        if (objectMap.Count == 0)
        {
            throw new InvalidDataException("Nao foi possivel construir o mapa de objetos do PDF.");
        }

        var allocator = new ObjectNumberAllocator(objectMap.Keys.Max());
        var fonts = new FontPlanSet();
        var appended = new List<AppendedObject>();
        var newAcroFormFieldObjNumbers = new List<int>();
        var flattenedWidgetObjNumbers = new HashSet<int>();
        var helvFontObjForAcroForm = -1;

        if (targetPages.Count > 0)
        {
            var fontObjectNumber = allocator.Next();
            helvFontObjForAcroForm = fontObjectNumber;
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
                var needsContentStream = page.Annotations.Count > 0 || flattenedFields.Count > 0;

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

                    if (page.Annotations.Count > 0)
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

                    WriteOwnerResources(fonts, owner, pageObjectNumber, resourcesDict);

                    if (page.Annotations.Count > 0)
                    {
                        var overlayBytes = PdfAnnotationEngine.BuildOverlayContentStream(
                            page.Annotations,
                            fontName,
                            hlGsName,
                            wmGsName,
                            displayFrameCm);

                        var contentObjectNumber = allocator.Next();
                        appended.Add(new AppendedObject(
                            contentObjectNumber,
                            BuildStreamObject(contentObjectNumber, $"<< /Length {LengthPlaceholder} >>", overlayBytes)));
                        AddContentReference(sourceBytes, objectMap, fonts, pageObjectNumber, contentObjectNumber);
                    }

                    if (flattenedFields.Count > 0)
                    {
                        var flatBytes = AcroFormEngine.BuildFlattenedContentStream(
                            flattenedFields,
                            fontName,
                            displayFrameCm);
                        var flatContentObj = allocator.Next();
                        appended.Add(new AppendedObject(
                            flatContentObj,
                            BuildStreamObject(flatContentObj, $"<< /Length {LengthPlaceholder} >>", flatBytes)));
                        AddContentReference(sourceBytes, objectMap, fonts, pageObjectNumber, flatContentObj);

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
                foreach (var ann in page.Annotations)
                {
                    var annDict = PdfAnnotationEngine.BuildAnnotationDictionary(ann);
                    if (annDict is null)
                    {
                        continue;
                    }

                    var annObjNum = allocator.Next();
                    appended.Add(new AppendedObject(annObjNum, BuildDictionaryObject(annObjNum, annDict)));
                    pageAnnotNumbers.Add(annObjNum);
                }

                foreach (var field in modifiedInteractive)
                {
                    var (apDict, apBytes) = AcroFormEngine.BuildWidgetAppearanceStream(field);
                    var apObjNum = allocator.Next();
                    appended.Add(new AppendedObject(apObjNum, BuildStreamObject(apObjNum, apDict, apBytes)));

                    if (field.IsNew)
                    {
                        var widgetObjNum = allocator.Next();
                        var widgetDict = AcroFormEngine.BuildNewWidgetDictionary(field, pageObjectNumber, apObjNum);
                        appended.Add(new AppendedObject(widgetObjNum, BuildDictionaryObject(widgetObjNum, widgetDict)));
                        pageAnnotNumbers.Add(widgetObjNum);
                        newAcroFormFieldObjNumbers.Add(widgetObjNum);
                    }
                    else if (objectMap.ContainsKey(field.WidgetObjectNumber))
                    {
                        var wDict = PendingDictionary(sourceBytes, objectMap, fonts, field.WidgetObjectNumber);
                        if (wDict is not null)
                        {
                            wDict = SetDictEntryValue(wDict, "AP", $"<< /N {PdfDictionaryText.Reference(apObjNum)} >>");
                            if (field.Kind == PdfFormFieldKind.CheckBox)
                            {
                                var state = field.IsChecked ? "/Yes" : "/Off";
                                wDict = SetDictEntryValue(wDict, "AS", state);
                                if (field.ParentFieldObjectNumber <= 0)
                                {
                                    wDict = SetDictEntryValue(wDict, "V", state);
                                }
                            }
                            else if (field.ParentFieldObjectNumber <= 0)
                            {
                                wDict = SetDictEntryValue(wDict, "V", $"({PdfAnnotationEngine.EscapePdfString(field.Value)})");
                            }

                            fonts.DictionaryPatches[field.WidgetObjectNumber] = wDict;
                        }

                        if (field.ParentFieldObjectNumber > 0 && objectMap.ContainsKey(field.ParentFieldObjectNumber))
                        {
                            var pDict = PendingDictionary(sourceBytes, objectMap, fonts, field.ParentFieldObjectNumber);
                            if (pDict is not null)
                            {
                                var vTok = field.Kind == PdfFormFieldKind.CheckBox
                                    ? (field.IsChecked ? "/Yes" : "/Off")
                                    : $"({PdfAnnotationEngine.EscapePdfString(field.Value)})";
                                fonts.DictionaryPatches[field.ParentFieldObjectNumber] = SetDictEntryValue(pDict, "V", vTok);
                            }
                        }
                    }
                }

                if (pageAnnotNumbers.Count > 0)
                {
                    AddAnnotReferences(sourceBytes, objectMap, fonts, pageObjectNumber, pageAnnotNumbers);
                }

                if (flattenedFields.Any(f => f.WidgetObjectNumber > 0))
                {
                    RemoveAnnotReferences(
                        sourceBytes,
                        objectMap,
                        fonts,
                        pageObjectNumber,
                        flattenedFields.Where(f => f.WidgetObjectNumber > 0).Select(f => f.WidgetObjectNumber).ToHashSet());
                }
            }
        }

        if (newAcroFormFieldObjNumbers.Count > 0 || flattenedWidgetObjNumbers.Count > 0)
        {
            PatchCatalogAcroForm(
                sourceBytes,
                objectMap,
                fonts,
                newAcroFormFieldObjNumbers,
                flattenedWidgetObjNumbers,
                helvFontObjForAcroForm);
        }

        if (writeOutlines)
        {
            var pagesRoot = ReadPagesRoot(sourceBytes, objectMap);
            var tree = PdfPageTree.Read(pagesRoot, new SourceObjectReader(sourceBytes, objectMap, null));
            var (outlinesRootObj, outlineObjects) = PdfOutlineEngine.BuildOutlines(
                bookmarks ?? [],
                tree.PageOrder,
                allocator.Next);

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

        var output = BuildOutput(sourceBytes, objectMap, appended, lastXrefOffset);
        var tmpPath = outputPath + ".tmp";
        File.WriteAllBytes(tmpPath, output);
        if (File.Exists(outputPath))
        {
            SubstituirComReretentativa(tmpPath, outputPath);
        }
        else
        {
            File.Move(tmpPath, outputPath);
        }
    }

    private static void AddAnnotReferences(
        byte[] sourceBytes,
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
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        int pageObjectNumber,
        HashSet<int> objNumsToRemove)
    {
        var dict = PendingDictionary(sourceBytes, objectMap, fonts, pageObjectNumber);
        if (dict is null) return;

        var at = PdfDictionaryText.FindTopLevelKey(dict, "Annots");
        if (at < 0) return;

        var valueAt = PdfDictionaryText.SkipWhitespace(dict, at);
        var valueEnd = PdfDictionaryText.SkipValue(dict, valueAt);
        var existing = dict[valueAt..valueEnd].Trim();

        string arrayText = existing;
        if (!existing.StartsWith('['))
        {
            var indirect = PdfDictionaryText.ReadReference(dict, valueAt);
            if (indirect.objNum > 0 && objectMap.TryGetValue(indirect.objNum, out var entry))
            {
                var raw = Encoding.Latin1.GetString(ReadObjectBytes(sourceBytes, entry.offset));
                var lb = raw.IndexOf('[');
                var rb = raw.LastIndexOf(']');
                if (lb >= 0 && rb > lb)
                {
                    arrayText = raw[lb..(rb + 1)];
                }
            }
        }

        var refs = System.Text.RegularExpressions.Regex.Matches(arrayText, @"(\d+)\s+\d+\s+R")
            .Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .Where(n => !objNumsToRemove.Contains(n))
            .Select(n => PdfDictionaryText.Reference(n))
            .ToList();

        var updated = ReplaceRange(dict, valueAt, valueEnd, "[" + string.Join(' ', refs) + "]");
        fonts.DictionaryPatches[pageObjectNumber] = updated;
    }

    private static void PatchCatalogAcroForm(
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        IReadOnlyList<int> newFieldObjNumbers,
        HashSet<int> flattenedObjNumbers,
        int helvFontObjNumber)
    {
        var (rootObjNum, _) = ReadRootAndInfo(sourceBytes);
        if (rootObjNum <= 0 || !objectMap.ContainsKey(rootObjNum))
        {
            return;
        }

        var catalogDict = PendingDictionary(sourceBytes, objectMap, fonts, rootObjNum);
        if (catalogDict is null) return;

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

        var currentRefs = new List<int>();
        var fieldsAt = PdfDictionaryText.FindTopLevelKey(acroDict, "Fields");
        if (fieldsAt >= 0)
        {
            var fValAt = PdfDictionaryText.SkipWhitespace(acroDict, fieldsAt);
            var fValEnd = PdfDictionaryText.SkipValue(acroDict, fValAt);
            var fText = acroDict[fValAt..fValEnd];
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(fText, @"(\d+)\s+\d+\s+R"))
            {
                var n = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (!flattenedObjNumbers.Contains(n))
                {
                    currentRefs.Add(n);
                }
            }
        }

        foreach (var n in newFieldObjNumbers)
        {
            if (!currentRefs.Contains(n))
            {
                currentRefs.Add(n);
            }
        }

        acroDict = SetDictEntryValue(
            acroDict,
            "Fields",
            "[" + string.Join(' ', currentRefs.Select(n => PdfDictionaryText.Reference(n))) + "]");
        acroDict = SetDictEntryValue(acroDict, "NeedAppearances", "true");
        if (helvFontObjNumber > 0 && PdfDictionaryText.FindTopLevelKey(acroDict, "DR") < 0)
        {
            acroDict = SetDictEntryValue(acroDict, "DR", $"<< /Font << /Helv {PdfDictionaryText.Reference(helvFontObjNumber)} >> >>");
        }

        if (acroObjNum > 0)
        {
            fonts.DictionaryPatches[acroObjNum] = acroDict;
        }
        else
        {
            fonts.DictionaryPatches[rootObjNum] = SetDictEntryValue(catalogDict, "AcroForm", acroDict);
        }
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
        IReadOnlyList<SearchablePageText> pages)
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

        var sourceBytes = File.ReadAllBytes(sourcePath);
        var lastXrefOffset = FindLastTrailerOffset(sourceBytes);
        RejectUnsupportedFeatures(sourceBytes);

        var objectMap = BuildObjectMap(sourceBytes, lastXrefOffset);
        if (objectMap.Count == 0)
        {
            throw new InvalidDataException("Nao foi possivel construir o mapa de objetos do PDF.");
        }

        var allocator = new ObjectNumberAllocator(objectMap.Keys.Max());
        var fonts = new FontPlanSet();
        var appended = new List<AppendedObject>();

        // Uma fonte para o documento inteiro.
        var fontObjectNumber = allocator.Next();

        foreach (var pagina in comTexto)
        {
            var pageObjectNumber = ResolvePageObjectNumber(sourceBytes, objectMap, pagina.PageIndex);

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
                    $"Nao foi possivel escolher nome de recurso para a fonte na pagina {pagina.PageIndex}.");
            }

            var conteudo = SearchableTextLayerBuilder.BuildContentStream(pagina.Lines, nome);
            var contentObjectNumber = allocator.Next();
            appended.Add(new AppendedObject(
                contentObjectNumber,
                BuildStreamObject(contentObjectNumber, $"<< /Length {LengthPlaceholder} >>", conteudo)));

            AddContentReference(sourceBytes, objectMap, fonts, pageObjectNumber, contentObjectNumber);
        }

        appended.Add(new AppendedObject(
            fontObjectNumber, BuildDictionaryObject(fontObjectNumber, SearchableFontDictionary)));

        foreach (var patch in fonts.DictionaryPatches)
        {
            appended.Add(new AppendedObject(patch.Key, BuildDictionaryObject(patch.Key, patch.Value)));
        }

        var output = BuildOutput(sourceBytes, objectMap, appended, lastXrefOffset);

        var tmpPath = outputPath + ".tmp";
        File.WriteAllBytes(tmpPath, output);
        if (File.Exists(outputPath))
        {
            SubstituirComReretentativa(tmpPath, outputPath);
        }
        else
        {
            File.Move(tmpPath, outputPath);
        }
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

        var sourceBytes = File.ReadAllBytes(sourcePath);
        var lastXrefOffset = FindLastTrailerOffset(sourceBytes);
        RejectUnsupportedFeatures(sourceBytes, permitirPerdaDeAssinatura);

        var objectMap = BuildObjectMap(sourceBytes, lastXrefOffset);
        if (objectMap.Count == 0)
        {
            throw new InvalidDataException("Nao foi possivel construir o mapa de objetos do PDF.");
        }

        var allocator = new ObjectNumberAllocator(objectMap.Keys.Max());
        var fonts = new FontPlanSet();
        var appended = new List<AppendedObject>();

        // Agrupa por pagina: a camada e um content stream por pagina, e duas
        // regioes editadas na mesma pagina nao podem virar duas camadas.
        var porPagina = patches
            .GroupBy(p => p.PageIndex)
            .Select(g => new
            {
                PageIndex = g.Key,
                Images = g.SelectMany(p => p.Images).ToArray(),
                Layer = g.Select(p => p.Layer).LastOrDefault(l => l is { Count: > 0 }),
            })
            .ToArray();

        var temCamada = porPagina.Any(p => p.Layer is not null);
        var fontObjectNumber = temCamada ? allocator.Next() : 0;

        foreach (var pagina in porPagina)
        {
            foreach (var troca in pagina.Images)
            {
                RequireReplaceable(troca.Image, patches);

                if (!troca.Stream.CanApply)
                {
                    throw new InvalidOperationException(
                        $"Nao foi possivel converter a imagem nova da regiao: {troca.Stream.Warning}");
                }

                appended.Add(BuildImageReplacement(troca.Image, troca.Stream, sourceBytes, objectMap));
            }

            if (pagina.Layer is not { Count: > 0 } linhas)
            {
                continue;
            }

            var pageObjectNumber = ResolvePageObjectNumber(sourceBytes, objectMap, pagina.PageIndex);
            if (pageObjectNumber <= 0)
            {
                throw new InvalidDataException(
                    $"Nao foi possivel localizar a pagina {pagina.PageIndex} no arquivo.");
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

            var conteudo = SearchableTextLayerBuilder.BuildContentStream(linhas, nome);
            var contentObjectNumber = allocator.Next();
            appended.Add(new AppendedObject(
                contentObjectNumber,
                BuildStreamObject(contentObjectNumber, $"<< /Length {LengthPlaceholder} >>", conteudo)));

            // A ordem importa: /Resources primeiro, /Contents depois. Os dois
            // passam por PendingDictionary, que le o remendo ja agendado — trocar
            // a ordem faria o segundo escrever por cima do primeiro.
            var manter = ContentObjectNumbers(sourceBytes, objectMap, pageObjectNumber)
                .Where(numero => !IsOcrLayerObject(sourceBytes, objectMap, numero))
                .Append(contentObjectNumber)
                .ToArray();

            SetContentReferences(sourceBytes, objectMap, fonts, pageObjectNumber, manter);
        }

        if (temCamada)
        {
            appended.Add(new AppendedObject(
                fontObjectNumber, BuildDictionaryObject(fontObjectNumber, SearchableFontDictionary)));
        }

        foreach (var patch in fonts.DictionaryPatches)
        {
            appended.Add(new AppendedObject(patch.Key, BuildDictionaryObject(patch.Key, patch.Value)));
        }

        var output = BuildOutput(sourceBytes, objectMap, appended, lastXrefOffset);

        var tmpPath = outputPath + ".tmp";
        File.WriteAllBytes(tmpPath, output);
        if (File.Exists(outputPath))
        {
            SubstituirComReretentativa(tmpPath, outputPath);
        }
        else
        {
            File.Move(tmpPath, outputPath);
        }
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
    private static void RequireReplaceable(ImageObject image, IReadOnlyList<ScannedEditPatch> patches)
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

        var compartilhada = patches
            .SelectMany(p => p.Images)
            .Any(p => ReferenceEquals(p.Image, image) || p.Image.Id == image.Id)
            && patches.Any(p => p.SharedReferenceCount > 1 && !p.AllowShared);

        if (compartilhada)
        {
            var quantas = patches.Where(p => p.SharedReferenceCount > 1).Max(p => p.SharedReferenceCount);
            throw new NotSupportedException(
                $"A imagem {image.Id} e desenhada {quantas} vezes no documento (pagina duplicada): " +
                "gravar a regiao aqui mudaria tambem a outra pagina. Confirme para prosseguir.");
        }
    }

    /// <summary>
    /// Redefine o XObject de uma imagem com os bytes novos.
    /// </summary>
    /// <remarks>
    /// Faz o mesmo que <see cref="BuildImageReplacements"/> faz para um plano da
    /// S14b. É separado porque aquele caminho percorre uma lista de
    /// <see cref="TextEditPlan"/> e este recebe a imagem e o stream já resolvidos —
    /// montar um <see cref="TextEditPlan"/> de mentira só para reusar o laço
    /// exigiria preencher onze campos que esta sessão não tem, e um plano falso é
    /// pior que quatro linhas de código a mais.
    /// </remarks>
    private static AppendedObject BuildImageReplacement(
        ImageObject image,
        ImageXObjectStream stream,
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap)
    {
        var objectNumber = ResolveImageObjectNumber(sourceBytes, objectMap, image);
        if (objectNumber <= 0 || !objectMap.TryGetValue(objectNumber, out var entry))
        {
            throw new InvalidDataException(
                $"O XObject da imagem {image.Id} (objeto {objectNumber}) nao esta no xref.");
        }

        var oldDictionary = ExtractDictionary(ReadObjectBytes(sourceBytes, entry.offset))
            ?? throw new InvalidDataException($"O XObject {objectNumber} nao tem dicionario.");

        var dictionary = ReplaceImageDictionary(oldDictionary, stream);

        return new AppendedObject(objectNumber, BuildStreamObject(objectNumber, dictionary, stream.Data));
    }

    /// <summary>
    /// Verdadeiro quando o objeto é uma camada pesquisável nossa.
    /// </summary>
    /// <remarks>
    /// <b>A checagem do filtro vem antes da decodificação, e não é otimização.</b>
    /// A camada que nós escrevemos é <b>sem filtro</b>; um content stream original
    /// pode estar em <c>LZWDecode</c> ou <c>CCITTFaxDecode</c>, que
    /// <c>ReadDecodedStream</c> não decodifica e <b>lança</b> ao encontrar. Sem
    /// esta linha, salvar uma edição numa página cujo conteúdo original usa um
    /// filtro desses falharia com uma exceção sobre um stream que não tem nada a
    /// ver com a edição.
    /// </remarks>
    private static bool IsOcrLayerObject(
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int objectNumber)
    {
        if (!objectMap.TryGetValue(objectNumber, out var entry))
        {
            return false;
        }

        var bytes = ReadObjectBytes(sourceBytes, entry.offset);
        var streamAt = FindToken(bytes, "stream");
        if (streamAt < 0)
        {
            return false;
        }

        var dictText = Encoding.Latin1.GetString(bytes, 0, streamAt);
        if (dictText.Contains("/Filter", StringComparison.Ordinal))
        {
            return false;
        }

        return SearchableTextLayerBuilder.IsOcrLayer(ReadDecodedStream(sourceBytes, entry.offset));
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
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        int pageObjectNumber,
        IReadOnlyList<int> contentObjectNumbers)
    {
        var dict = PendingDictionary(sourceBytes, objectMap, fonts, pageObjectNumber)
            ?? throw new InvalidDataException($"Pagina {pageObjectNumber} sem dicionario.");

        var valor = "[" + string.Join(' ', contentObjectNumbers.Select(PdfDictionaryText.Reference)) + "]";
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
        byte[] sourceBytes,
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

            if (plan.EmbeddedFont is null)
            {
                continue;
            }

            var pageIndex = ParsePageIndex(plan.State.SourceStreamId);
            if (pageIndex < 0)
            {
                throw new NotSupportedException($"SourceStreamId invalido: '{plan.State.SourceStreamId}'.");
            }

            var target = ResolveTarget(sourceBytes, objectMap, pageIndex, plan.State.SourceStreamId);

            var key = target.OwnerObjectNumber + "|" + plan.EmbeddedFont.FontFilePath;
            if (result.ByKey.ContainsKey(key))
            {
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
        }
    }

    /// <summary>
    /// Fonte de um bloco novo: o dono do <c>/Resources</c> e a propria pagina.
    /// </summary>
    private static void CollectInsertionFont(
        TextInsertionPlan insertion,
        byte[] sourceBytes,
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

        var key = pageObjectNumber + "|" + insertion.FontFilePath;
        if (result.ByKey.ContainsKey(key))
        {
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
    }

    /// <summary>
    /// Escolhe o nome de recurso de cada fonte nova e registra a redefinicao de
    /// <c>/Resources</c> de quem desenha o texto.
    /// </summary>
    private static void ApplyFontResourcesToOwners(
        byte[] sourceBytes,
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
        byte[] sourceBytes,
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
        byte[] sourceBytes,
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
                ? ExtractDictionary(ReadObjectBytes(sourceBytes, pageEntry.offset))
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
        byte[] sourceBytes,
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
                subDictText = ExtractDictionary(
                    ReadObjectBytes(sourceBytes, objectMap[subObjectNumber].offset))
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
                PdfDictionaryText.Reference(objectNumbers[i]));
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
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet result,
        int objectNumber)
    {
        if (result.DictionaryPatches.TryGetValue(objectNumber, out var pending))
        {
            return pending;
        }

        return objectMap.TryGetValue(objectNumber, out var entry)
            ? ExtractDictionary(ReadObjectBytes(sourceBytes, entry.offset))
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
        byte[] sourceBytes,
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

                var dict = ExtractDictionary(ReadObjectBytes(sourceBytes, objectMap[reference.objNum].offset))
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

            var parentDict = ExtractDictionary(ReadObjectBytes(sourceBytes, entry.offset));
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
    /// confiar no que estava valendo — e por isso a gravacao <b>recusa</b> a
    /// pagina cujo estado no fim nao e o inicial (ver
    /// <see cref="EnsurePredictableGraphicsState"/>).
    /// </para>
    /// </remarks>
    private static List<InsertionEdit> BuildInsertions(
        IReadOnlyList<TextEditPlan> plans,
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        ObjectNumberAllocator allocator,
        FontPlanSet fonts)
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

            EnsurePredictableGraphicsState(sourceBytes, objectMap, pageObjectNumber);

            var key = pageObjectNumber + "|" + insertion.FontFilePath;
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

            var displayFrameCm = ResolveDisplayFrameCm(sourceBytes, objectMap, pageObjectNumber);
            edit.StreamBytes = BuildInsertionStream(insertion, font, displayFrameCm);
            AddContentReference(sourceBytes, objectMap, fonts, pageObjectNumber, edit.ContentObjectNumber);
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
        sb.Append(ColorOperator(insertion.FillColor)).Append('\n');

        for (var i = 0; i < insertion.Lines.Count; i++)
        {
            var line = insertion.Lines[i];
            var x = insertion.BaselineX + line.XOffsetPt;
            var y = insertion.BaselineY - (i * insertion.LineStepPt);

            sb.Append(Num(line.WordSpacingPt)).Append(" Tw\n");
            sb.Append("1 0 0 1 ").Append(Num(x)).Append(' ').Append(Num(y)).Append(" Tm\n");
            sb.Append('(');
            AppendBytes(sb, line.Encoded);
            sb.Append(") Tj\n");
        }

        sb.Append("ET\n");
        sb.Append("Q\n");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>Operador de cor de preenchimento, cinza quando os canais sao iguais.</summary>
    private static string ColorOperator(ModelColor color)
    {
        static string N(byte b) =>
            (b / 255.0).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

        return color.IsGray
            ? $"{N(color.R)} g"
            : $"{N(color.R)} {N(color.G)} {N(color.B)} rg";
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
    private static void AddContentReference(
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        int pageObjectNumber,
        int newContentObjectNumber)
    {
        var dict = PendingDictionary(sourceBytes, objectMap, fonts, pageObjectNumber)
            ?? throw new InvalidDataException($"Pagina {pageObjectNumber} sem dicionario.");

        var at = PdfDictionaryText.FindTopLevelKey(dict, "Contents");
        var reference = PdfDictionaryText.Reference(newContentObjectNumber);

        string updated;
        if (at < 0)
        {
            updated = PdfDictionaryText.InsertEntry(
                dict, PdfDictionaryText.EndOfDictionary(dict, 0), "Contents", reference);
        }
        else
        {
            var valueAt = PdfDictionaryText.SkipWhitespace(dict, at);
            var valueEnd = PdfDictionaryText.SkipValue(dict, valueAt);
            var existing = dict[valueAt..valueEnd].Trim();

            var newValue = existing.StartsWith('[')
                ? existing[..existing.LastIndexOf(']')].TrimEnd() + " " + reference + " ]"
                : "[" + existing + " " + reference + "]";

            updated = ReplaceRange(dict, valueAt, valueEnd, newValue);
        }

        fonts.DictionaryPatches[pageObjectNumber] = updated;
    }

    /// <summary>
    /// Recusa a insercao quando o estado grafico no fim dos content streams da
    /// pagina <b>nao</b> e o inicial.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que isto e uma recusa e nao um aviso.</b> O texto novo e desenhado
    /// com <c>Tm</c> em coordenadas de pagina. Se o stream anterior deixou uma
    /// matriz escalada (um <c>cm</c> fora de <c>q</c>/<c>Q</c>) ou um
    /// <c>q</c> sem o <c>Q</c> correspondente, o texto nasce <b>no lugar
    /// errado</b> — deslocado ou em outra escala. Nao ha operador em PDF que
    /// devolva a matriz ao estado inicial; a unica resposta honesta e recusar.
    /// </para>
    /// <para>
    /// <b>q/Q desbalanceado e o caso comum.</b> Um stream que abre <c>q</c> e
    /// nunca fecha e valido, e aparece em produtores reais; nesse caso a matriz
    /// efetiva no fim e a que o <c>q</c> deixou, e nao a identidade.
    /// </para>
    /// </remarks>
    private static void EnsurePredictableGraphicsState(
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber)
    {
        foreach (var contentNumber in ContentObjectNumbers(sourceBytes, objectMap, pageObjectNumber))
        {
            if (!objectMap.TryGetValue(contentNumber, out var entry))
            {
                continue;
            }

            var stream = ReadDecodedStream(sourceBytes, entry.offset);
            if (!IsGraphicsStateNeutral(stream))
            {
                throw new NotSupportedException(
                    "O conteudo da pagina deixa o estado grafico alterado no fim " +
                    "(q/Q desbalanceado ou cm fora de q/Q). A posicao do texto inserido " +
                    "nao seria previsivel — insira em outra pagina ou trate o arquivo antes.");
            }
        }
    }

    /// <summary>
    /// Verdadeiro quando o stream termina com o estado grafico inicial: <c>q</c>
    /// fechados, nenhum <c>cm</c> de nivel zero e nenhum <c>BT</c> aberto.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Varredura de tokens, nao <c>IndexOf</c>.</b> As letras <c>q</c>,
    /// <c>Q</c> e <c>cm</c> aparecem dentro de strings literais, hexstrings,
    /// comentarios e — o pior caso — dos bytes de uma imagem inline. Procurar o
    /// texto solto acusaria pagina saudavel (falso positivo que desliga a
    /// insercao) e deixaria passar pagina doente. Dai o pulo explicito de
    /// string, comentario, hexstring e imagem inline.
    /// </para>
    /// <para>
    /// <b>O que fica fora:</b> conteudo dentro de Form XObject. O estado que o
    /// XObject deixa para a pagina e sempre o inicial, por especificacao (o
    /// <c>Do</c> e envolvido por <c>q</c>/<c>Q</c> implicito). Nao ha o que
    /// verificar.
    /// </para>
    /// </remarks>
    private static bool IsGraphicsStateNeutral(byte[] stream)
    {
        var qDepth = 0;
        var btDepth = 0;
        var i = 0;

        while (i < stream.Length)
        {
            var b = stream[i];

            if (IsWs(b))
            {
                i++;
                continue;
            }

            if (b == (byte)'%')
            {
                while (i < stream.Length && stream[i] != (byte)'\n' && stream[i] != (byte)'\r')
                {
                    i++;
                }

                continue;
            }

            if (b == (byte)'(')
            {
                i = SkipLiteral(stream, i);
                continue;
            }

            if (b == (byte)'<' && i + 1 < stream.Length && stream[i + 1] == (byte)'<')
            {
                i += 2;
                continue;
            }

            if (b == (byte)'>' && i + 1 < stream.Length && stream[i + 1] == (byte)'>')
            {
                i += 2;
                continue;
            }

            if (b == (byte)'<' || b == (byte)'>' || b == (byte)'[' || b == (byte)']')
            {
                i++;
                continue;
            }

            if (b == (byte)'/')
            {
                i++;
                while (i < stream.Length && !IsDelimiter(stream[i]))
                {
                    i++;
                }

                continue;
            }

            var start = i;
            while (i < stream.Length && !IsDelimiter(stream[i]))
            {
                i++;
            }

            var token = Encoding.Latin1.GetString(stream, start, i - start);

            switch (token)
            {
                case "q":
                    qDepth++;
                    break;
                case "Q":
                    qDepth--;
                    if (qDepth < 0)
                    {
                        return false;
                    }

                    break;
                case "cm" when qDepth == 0:
                    // Um cm fora de q/Q altera a matriz para sempre: a matriz no
                    // fim do stream deixa de ser a identidade.
                    return false;
                case "BT":
                    btDepth++;
                    break;
                case "ET":
                    btDepth--;
                    break;
                case "BI":
                    i = SkipInlineImage(stream, i);
                    break;
            }
        }

        return qDepth == 0 && btDepth == 0;
    }

    /// <summary>
    /// Pula uma string literal, respeitando escapes e o aninhamento de
    /// parenteses da especificacao.
    /// </summary>
    private static int SkipLiteral(byte[] stream, int start)
    {
        var i = start + 1;
        var depth = 1;

        while (i < stream.Length && depth > 0)
        {
            var b = stream[i];
            if (b == (byte)'\\')
            {
                i += 2;
                continue;
            }

            if (b == (byte)'(')
            {
                depth++;
            }
            else if (b == (byte)')')
            {
                depth--;
            }

            i++;
        }

        return i;
    }

    /// <summary>
    /// Pula uma imagem inline: do <c>BI</c> ate depois do <c>EI</c>.
    /// </summary>
    /// <remarks>
    /// Os bytes da imagem sao binarios e podem conter as letras <c>q</c>,
    /// <c>Q</c> e <c>cm</c> em qualquer posicao. O delimitador <c>EI</c> e
    /// reconhecido cercado de espaco, como fazem os leitores.
    /// </remarks>
    private static int SkipInlineImage(byte[] stream, int start)
    {
        var i = start + 2;
        while (i < stream.Length)
        {
            if (stream[i] == (byte)'E' && i + 1 < stream.Length && stream[i + 1] == (byte)'I' &&
                (i == 0 || IsWs(stream[i - 1])) &&
                (i + 2 >= stream.Length || IsDelimiter(stream[i + 2])))
            {
                return i + 2;
            }

            i++;
        }

        return stream.Length;
    }

    private static bool IsDelimiter(byte b) =>
        IsWs(b) || b is (byte)'/' or (byte)'[' or (byte)']' or (byte)'<' or (byte)'>'
            or (byte)'(' or (byte)')' or (byte)'{' or (byte)'}';

    /// <summary>Numeros dos content streams de uma pagina, na ordem do <c>/Contents</c>.</summary>
    private static List<int> ContentObjectNumbers(
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber)
    {
        var result = new List<int>();
        if (!objectMap.TryGetValue(pageObjectNumber, out var entry))
        {
            return result;
        }

        var pageBytes = ReadObjectBytes(sourceBytes, entry.offset);
        var single = ReadDictRef(pageBytes, "/Contents");
        if (single.objNum >= 0)
        {
            result.Add(single.objNum);
            return result;
        }

        foreach (var (objNum, _) in ReadDictArray(pageBytes, "/Contents"))
        {
            result.Add(objNum);
        }

        return result;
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
         "SMask", "Mask", "Interpolate", "Length"];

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
    private static List<AppendedObject> BuildImageReplacements(
        IReadOnlyList<TextEditPlan> plans,
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap)
    {
        var result = new List<AppendedObject>();

        foreach (var plan in plans)
        {
            if (plan.Image is not { CanApply: true, Kind: ImageEditKind.Replace, Stream: { } stream } imageEdit)
            {
                continue;
            }

            var objectNumber = ResolveImageObjectNumber(sourceBytes, objectMap, imageEdit.Image);
            if (objectNumber <= 0 || !objectMap.TryGetValue(objectNumber, out var entry))
            {
                throw new InvalidDataException(
                    $"O XObject da imagem {imageEdit.Image.Id} (objeto {objectNumber}) nao esta no xref.");
            }

            var oldDictionary = ExtractDictionary(ReadObjectBytes(sourceBytes, entry.offset))
                ?? throw new InvalidDataException($"O XObject {objectNumber} nao tem dicionario.");

            var dictionary = ReplaceImageDictionary(oldDictionary, stream);

            result.Add(new AppendedObject(
                objectNumber,
                BuildStreamObject(objectNumber, dictionary, stream.Data)));
        }

        return result;
    }

    private static int ResolveImageObjectNumber(
        byte[] sourceBytes,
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
    /// <see cref="EnsurePredictableGraphicsState"/>. Um <c>cm</c> vazado por
    /// outra edicao colocaria a imagem no lugar errado.
    /// </para>
    /// </remarks>
    private static List<ImageInsertionEdit> CollectImageInsertions(
        IReadOnlyList<TextEditPlan> plans,
        byte[] sourceBytes,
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

            EnsurePredictableGraphicsState(sourceBytes, objectMap, pageObjectNumber);

            result.Add(new ImageInsertionEdit
            {
                PageObjectNumber = pageObjectNumber,
                ImageObjectNumber = allocator.Next(),
                ContentObjectNumber = allocator.Next(),
                Stream = stream,
                Box = imageEdit.Image.CurrentBounds,
                DisplayFrameCm = ResolveDisplayFrameCm(sourceBytes, objectMap, pageObjectNumber),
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
        byte[] sourceBytes,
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
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts,
        List<ImageInsertionEdit> insertions,
        List<AppendedObject> appended)
    {
        foreach (var insertion in insertions)
        {
            // O content stream novo entra no /Contents da pagina. O
            // AddContentReference ja resolve o caso "referencia unica" -> array,
            // e e o mesmo caminho do bloco de texto novo.
            AddContentReference(
                sourceBytes, objectMap, fonts, insertion.PageObjectNumber, insertion.ContentObjectNumber);

            appended.Add(new AppendedObject(
                insertion.ImageObjectNumber,
                BuildStreamObject(
                    insertion.ImageObjectNumber,
                    EnsureLengthPlaceholder(insertion.Stream.Dictionary),
                    insertion.Stream.Data)));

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
    /// <see cref="EnsurePredictableGraphicsState"/> ja garantiu que os streams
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
        var m = ModelMatrix.FromBounds(insertion.Box);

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
        ImageEditPlan imageEdit,
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap)
    {
        if (!imageEdit.CanApply || !imageEdit.ReplaceRange.IsValid)
        {
            return;
        }

        var target = ResolveTarget(
            sourceBytes, objectMap, imageEdit.Image.PageIndex, imageEdit.Image.SourceStreamId);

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
            imageEdit.ReplacementOperator));
    }

    private static Dictionary<int, ContentEdit> BuildContentEdits(
        IReadOnlyList<TextEditPlan> plans,
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        FontPlanSet fonts)
    {
        var editsByContent = new Dictionary<int, ContentEdit>();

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
                if (imageEdit.Kind is not (ImageEditKind.Delete or ImageEditKind.Transform))
                {
                    continue;
                }

                AddImageOperatorReplacement(
                    editsByContent, imageEdit, sourceBytes, objectMap);
                continue;
            }

            var pageIndex = ParsePageIndex(plan.State.SourceStreamId);
            if (pageIndex < 0)
            {
                throw new NotSupportedException($"SourceStreamId invalido: '{plan.State.SourceStreamId}'.");
            }

            var target = ResolveTarget(sourceBytes, objectMap, pageIndex, plan.State.SourceStreamId);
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
            if (plan.EmbeddedFont is not null)
            {
                var key = target.OwnerObjectNumber + "|" + plan.EmbeddedFont.FontFilePath;
                fontResource = fonts.ByKey.TryGetValue(key, out var found)
                    ? found
                    : throw new InvalidDataException(
                        $"Recurso de fonte nao preparado para '{plan.EmbeddedFont.FontFilePath}'.");
            }

            edit.OperatorReplacements.Add(new OperatorReplacement(
                plan.State.OperatorRange.Start, plan.State.OperatorRange.End,
                BuildNewOperator(plan, fontResource)));
        }

        // Para cada content stream, decodifica o original e aplica as trocas.
        foreach (var edit in editsByContent.Values)
        {
            var originalStream = ReadDecodedStream(sourceBytes, objectMap[edit.ContentObjectNumber].offset);
            edit.NewStreamBytes = ApplyReplacements(originalStream, edit.OperatorReplacements);
        }

        return editsByContent;
    }

    private static byte[] ApplyReplacements(byte[] original, List<OperatorReplacement> replacements)
    {
        // Aplica do fim para o inicio para que os offsets anteriores continuem
        // validos (os intervalos sao disjuntos).
        var ordered = replacements.OrderByDescending(r => r.Start).ToList();
        var current = original;
        foreach (var r in ordered)
        {
            if (r.Start < 0 || r.End > current.Length || r.End < r.Start)
            {
                throw new InvalidDataException(
                    $"OperatorRange invalido: [{r.Start}, {r.End}) em stream de {current.Length} bytes.");
            }

            var replacement = RestoreSwallowedDelimiter(current, r);

            var result = new byte[current.Length - (r.End - r.Start) + replacement.Length];
            Array.Copy(current, 0, result, 0, (int)r.Start);
            Array.Copy(replacement, 0, result, (int)r.Start, replacement.Length);
            Array.Copy(current, (int)r.End, result, (int)r.Start + replacement.Length, current.Length - (int)r.End);
            current = result;
        }

        return current;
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
        if (plan.Reflow is { Lines.Count: > 0 } reflow)
        {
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
                sb.Append('<');
                AppendBytes(sb, encoded);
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

    private static byte[] BuildOutput(
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        List<AppendedObject> appended,
        long prevXrefOffset)
    {
        using var ms = new MemoryStream();
        // Copia o arquivo original inteiro (inclui o xref/trailer/%%EOF
        // anteriores, que viram secao interior — valido em incremental update).
        ms.Write(sourceBytes, 0, sourceBytes.Length);

        // Anexa as novas definicoes. Objetos reusados (content streams, /Resources
        // indireto, pagina) e objetos novos de fonte entram na mesma lista.
        var newOffsets = new Dictionary<int, (long offset, int gen)>();
        foreach (var item in appended)
        {
            newOffsets[item.ObjectNumber] = (ms.Position, 0);
            ms.Write(item.Body, 0, item.Body.Length);
        }

        // Novo xref cobrindo todos os objetos; os editados apontam para o novo offset.
        var newXrefOffset = ms.Position;
        var maxObject = WriteNewXref(ms, objectMap, newOffsets);

        // Novo trailer com /Prev = startxref anterior.
        WriteNewTrailer(ms, sourceBytes, maxObject, newXrefOffset, prevXrefOffset);

        return ms.ToArray();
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

        var header = Encoding.ASCII.GetBytes($"{objectNumber} 0 obj\n{resolved}\nstream\n");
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
        MemoryStream ms,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        Dictionary<int, (long offset, int gen)> newOffsets)
    {
        var maxObj = objectMap.Count == 0 ? 0 : objectMap.Keys.Max();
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
        MemoryStream ms, byte[] sourceBytes, int maxObject,
        long newXrefOffset, long prevXrefOffset)
    {
        var (rootObjNum, idArray) = ReadRootAndInfo(sourceBytes);
        // /Size e o numero de entradas do xref: tem de cobrir os objetos NOVOS
        // da S14, senao o leitor descarta as fontes embutidas.
        var size = maxObject + 1;

        var sb = new StringBuilder();
        sb.Append("trailer\n<<\n");
        sb.Append("  /Size ").Append(size).Append('\n');
        sb.Append("  /Root ").Append(rootObjNum).Append(" 0 R\n");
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
    private static long FindLastTrailerOffset(byte[] bytes)
    {
        var eof = FindLastToken(bytes, "%%EOF");
        if (eof < 0) throw new InvalidDataException("PDF sem %%EOF.");
        var startxref = FindLastTokenBefore(bytes, "startxref", eof);
        if (startxref < 0) throw new InvalidDataException("PDF sem startxref antes de %%EOF.");
        var digits = ParseDigits(bytes, startxref + "startxref".Length);
        if (digits < 0) throw new InvalidDataException("startxref sem offset numerico.");
        return digits;
    }

    private static void RejectUnsupportedFeatures(byte[] bytes, bool permitirPerdaDeAssinatura = false)
    {
        // A REGRA NAO MORA AQUI (S26b). A varredura dos marcadores e o veredito
        // ficam em SuporteDeGravacao: a abertura consulta a MESMA medida para
        // oferecer a copia editavel antes de o usuario editar. Duas listas de
        // marcadores divergiriam no primeiro marcador novo, e o sintoma seria a
        // tela prometer gravacao que o Ctrl+S recusa.
        var suporte = SuporteDeGravacao.Avaliar(bytes);
        if (!suporte.PodeGravar && permitirPerdaDeAssinatura && suporte.Recusa == RecusaDeGravacao.Assinado)
        {
            suporte = SuporteDeGravacao.Avaliar(bytes, permitirPerdaDeAssinatura: true);
        }

        if (!suporte.PodeGravar)
        {
            throw new NotSupportedException(suporte.Mensagem);
        }
    }

    private static bool ContainsToken(byte[] bytes, string token) =>
        SuporteDeGravacao.Contem(bytes, token);

    private static Dictionary<int, (long offset, int gen)> BuildObjectMap(byte[] bytes, long lastXrefOffset)
    {
        var map = new Dictionary<int, (long offset, int gen)>();
        var current = lastXrefOffset;
        // Percorre a cadeia /Prev. O ultimo xref e lido primeiro; as secoes
        // anteriores so preenchem o que faltar (objeto ja presente nao e
        // sobrescrito), entao a definicao MAIS RECENTE vence — correto para
        // incrementais encadeados.
        while (current >= 0)
        {
            ParseXrefSection(bytes, (int)current, map);
            var trailerStart = FindTokenAfter(bytes, "trailer", (int)current);
            if (trailerStart < 0) break;
            var startxrefPos = FindTokenAfter(bytes, "startxref", trailerStart);
            if (startxrefPos < 0) break;
            var trailerText = Encoding.Latin1.GetString(bytes, trailerStart, startxrefPos - trailerStart);
            var prev = ParsePrevOffset(trailerText);
            current = prev;
        }

        return map;
    }

    /// <summary>
    /// Le as subsecoes do xref a partir de <paramref name="start"/> (que pode
    /// apontar para a palavra "xref" ou para o primeiro cabecalho de
    /// subsecao). Para cada objeto 'n', registra o offset apenas se ainda nao
    /// estiver no mapa — assim a secao mais recente (lida primeiro) prevalece.
    /// Tolerante a entradas de 19 ou 20 bytes.
    /// </summary>
    private static void ParseXrefSection(byte[] bytes, int start, Dictionary<int, (long offset, int gen)> map)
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

                if (kind == 'n')
                {
                    var key = first + i;
                    if (!map.ContainsKey(key)) map[key] = (offset, gen);
                }
            }
        }
    }

    private static long ParsePrevOffset(string trailerText)
    {
        var idx = trailerText.IndexOf("/Prev", StringComparison.Ordinal);
        if (idx < 0) return -1;
        var i = idx + 5;
        while (i < trailerText.Length && IsWsChar(trailerText[i])) i++;
        var start = i;
        while (i < trailerText.Length && trailerText[i] >= '0' && trailerText[i] <= '9') i++;
        if (i == start) return -1;
        return long.Parse(trailerText[start..i]);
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
        byte[] bytes,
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
        byte[] bytes, IReadOnlyDictionary<int, (long offset, int gen)> objectMap, int pageIndex)
    {
        if (pageIndex < 0) return -1;
        var (rootObjNum, _) = ReadRootAndInfo(bytes);
        if (!objectMap.ContainsKey(rootObjNum)) return -1;
        var catalogBytes = ReadObjectBytes(bytes, objectMap[rootObjNum].offset);
        var pagesRef = ReadDictRef(catalogBytes, "/Pages");
        if (pagesRef.objNum < 0) return -1;
        if (!objectMap.ContainsKey(pagesRef.objNum)) return -1;

        var tree = PdfPageTree.Read(pagesRef.objNum, new SourceObjectReader(bytes, objectMap, null));
        return pageIndex < tree.PageOrder.Count ? tree.PageOrder[pageIndex] : -1;
    }

    /// <summary>
    /// Monta o operador <c>cm</c> que transforma coordenadas do espaco exibido
    /// da pagina (com <c>/Rotate</c> e <c>/CropBox</c> ja aplicados, onde o
    /// usuario arrasta na tela) para o espaco nativo do content stream. Devolve
    /// <c>null</c> quando a pagina tem rotacao 0 e origem (0, 0), preservando o
    /// stream sem bytes extras.
    /// </summary>
    private static string? ResolveDisplayFrameCm(
        byte[] bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber)
    {
        var (rotation, box) = ResolvePageRotationAndBox(bytes, objectMap, pageObjectNumber);
        if (rotation == 0 && Math.Abs(box.Left) < 1e-6 && Math.Abs(box.Bottom) < 1e-6)
        {
            return null;
        }

        var l = box.Left;
        var b = box.Bottom;
        var w = box.Width;
        var h = box.Height;

        return rotation switch
        {
            0 => $"1 0 0 1 {Num(l)} {Num(b)} cm",
            90 => $"0 1 -1 0 {Num(l + w)} {Num(b)} cm",
            180 => $"-1 0 0 -1 {Num(l + w)} {Num(b + h)} cm",
            270 => $"0 -1 1 0 {Num(l)} {Num(b + h)} cm",
            _ => null,
        };
    }

    private static (int Rotation, ModelBounds Box) ResolvePageRotationAndBox(
        byte[] bytes,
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
            var dict = ExtractDictionary(ReadObjectBytes(bytes, entry.offset));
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

        var effectiveBox = cropBox is { Width: > 0, Height: > 0 } cb
            ? cb
            : mediaBox is { Width: > 0, Height: > 0 } mb
                ? mb
                : new ModelBounds(0, 0, 595.28, 841.89);

        return (normRot, effectiveBox);
    }

    private static ModelBounds? ReadBoxEntry(
        byte[] bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        string dict,
        string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0)
        {
            return null;
        }

        var valueAt = PdfDictionaryText.SkipWhitespace(dict, at);
        if (valueAt >= dict.Length)
        {
            return null;
        }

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

        var numbers = ParseRealArray(arrayText);
        if (numbers.Count < 4)
        {
            return null;
        }

        return ModelBounds.FromEdges(numbers[0], numbers[1], numbers[2], numbers[3]);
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
        byte[] bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber,
        string streamId)
    {
        if (!objectMap.ContainsKey(pageObjectNumber)) return -1;
        var pageBytes = ReadObjectBytes(bytes, objectMap[pageObjectNumber].offset);

        var contentsRef = ReadDictRef(pageBytes, "/Contents");
        if (contentsRef.objNum >= 0)
        {
            return contentsRef.objNum;
        }

        var contentsArr = ReadDictArray(pageBytes, "/Contents");
        if (contentsArr.Count == 0) return -1;
        var cIdx = ParseContentIndex(streamId);
        if (cIdx < 0 || cIdx >= contentsArr.Count) return -1;
        return contentsArr[cIdx].objNum;
    }

    /// <summary>Numero do objeto do Form XObject chamado <paramref name="name"/>.</summary>
    private static int ResolveXObjectNumber(
        byte[] bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        int pageObjectNumber,
        string name)
    {
        if (!objectMap.TryGetValue(pageObjectNumber, out var entry)) return -1;
        var pageDict = ExtractDictionary(ReadObjectBytes(bytes, entry.offset));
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
            xObjectDict = ExtractDictionary(ReadObjectBytes(bytes, objectMap[reference.objNum].offset)) ?? string.Empty;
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

    private static byte[] ReadObjectBytes(byte[] allBytes, long offset)
    {
        if (offset < 0 || offset >= allBytes.Length) throw new InvalidDataException($"Offset invalido: {offset}");
        var end = FindTokenAfter(allBytes, "endobj", (int)offset);
        if (end < 0) throw new InvalidDataException("endobj nao encontrado.");
        var len = end + "endobj".Length - (int)offset;
        var slice = new byte[len];
        Array.Copy(allBytes, (int)offset, slice, 0, len);
        return slice;
    }

    /// <summary>Le e decodifica o stream de um objeto (sem filtro ou /FlateDecode).</summary>
    private static byte[] ReadDecodedStream(byte[] allBytes, long streamObjOffset)
    {
        var objBytes = ReadObjectBytes(allBytes, streamObjOffset);
        var streamKeyword = FindToken(objBytes, "stream");
        if (streamKeyword < 0) throw new InvalidDataException("Objeto sem 'stream'.");
        var dataStart = streamKeyword + "stream".Length;
        if (dataStart < objBytes.Length && objBytes[dataStart] == (byte)'\r') dataStart++;
        if (dataStart < objBytes.Length && objBytes[dataStart] == (byte)'\n') dataStart++;
        var endstream = FindToken(objBytes, "endstream");
        if (endstream < 0) throw new InvalidDataException("Objeto sem 'endstream'.");
        var dataEnd = endstream;
        if (dataEnd > dataStart && objBytes[dataEnd - 1] == (byte)'\n') dataEnd--;
        if (dataEnd > dataStart && objBytes[dataEnd - 1] == (byte)'\r') dataEnd--;
        var data = new byte[dataEnd - dataStart];
        Array.Copy(objBytes, dataStart, data, 0, data.Length);

        var dictText = Encoding.Latin1.GetString(objBytes, 0, streamKeyword);
        if (dictText.Contains("/FlateDecode", StringComparison.Ordinal))
        {
            data = Inflate(data);
        }

        return data;
    }

    private static byte[] Inflate(byte[] data)
    {
        using var input = new ZLibStream(
            new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static (int rootObjNum, string? idArray) ReadRootAndInfo(byte[] allBytes)
    {
        var lastXrefOffset = FindLastTrailerOffset(allBytes);
        var trailerStart = FindTokenAfter(allBytes, "trailer", (int)lastXrefOffset);
        if (trailerStart < 0) throw new InvalidDataException("trailer nao encontrado apos o xref.");
        var startxrefPos = FindTokenAfter(allBytes, "startxref", trailerStart);
        if (startxrefPos < 0) throw new InvalidDataException("startxref nao encontrado apos o trailer.");
        var trailerText = Encoding.Latin1.GetString(allBytes, trailerStart, startxrefPos - trailerStart);
        return (ParseDictRef(trailerText, "/Root"), ParseIDArray(trailerText));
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

    private static List<(int objNum, int gen)> ReadDictArray(byte[] dictBytes, string key)
    {
        var result = new List<(int, int)>();
        var text = Encoding.Latin1.GetString(dictBytes);
        var idx = text.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0) return result;
        var i = idx + key.Length;
        while (i < text.Length && IsWsChar(text[i])) i++;
        if (i >= text.Length || text[i] != '[') return result;
        i++;
        while (i < text.Length && text[i] != ']')
        {
            while (i < text.Length && (IsWsChar(text[i]) || text[i] == ',')) i++;
            if (i >= text.Length || text[i] == ']') break;
            var s = i;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
            if (i == s) break;
            var objNum = int.Parse(text[s..i]);
            while (i < text.Length && IsWsChar(text[i])) i++;
            var gStart = i;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
            var gen = gStart < i ? int.Parse(text[gStart..i]) : 0;
            result.Add((objNum, gen));

            // O 'R' de "N G R" nao e digito nem branco: sem consumi-lo, o laco
            // parava no primeiro filho e "/Kids [3 0 R 4 0 R 5 0 R]" devolvia
            // so [3] — toda pagina alem da primeira ficava inacessivel. So nao
            // apareceu antes porque o corpus e de 1 pagina (medido na S15).
            while (i < text.Length && IsWsChar(text[i])) i++;
            if (i < text.Length && text[i] == 'R')
            {
                i++;
            }
        }

        return result;
    }

    // ===================================================================
    //  Token finders
    // ===================================================================

    private static int FindToken(byte[] bytes, string token) => FindTokenAt(bytes, token, 0, bytes.Length);
    private static int FindTokenAfter(byte[] bytes, string token, int start) => FindTokenAt(bytes, token, start, bytes.Length);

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

    private static bool IsWs(byte b) => b is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t';
    private static bool IsWsChar(char c) => c is ' ' or '\n' or '\r' or '\t';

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
        public ModelBounds Box;
        public string? DisplayFrameCm;
    }

    /// <summary>Uma fonte embutida, com os tres objetos que ela ocupa.</summary>
    private sealed class FontResource
    {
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

    private readonly record struct OperatorReplacement(long Start, long End, byte[] NewOperator);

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
        var bytes = File.ReadAllBytes(pdfPath);
        var map = BuildObjectMap(bytes, FindLastTrailerOffset(bytes));
        var pagesObjectNumber = ReadPagesRoot(bytes, map);
        return PdfPageTree.Read(pagesObjectNumber, new SourceObjectReader(bytes, map, null));
    }

    /// <summary>Numero do objeto <c>/Pages</c> raiz (via <c>/Root</c> do trailer).</summary>
    private static int ReadPagesRoot(
        byte[] bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> map)
    {
        var (rootObjNum, _) = ReadRootAndInfo(bytes);
        if (rootObjNum <= 0 || !map.TryGetValue(rootObjNum, out var catalogEntry))
        {
            throw new InvalidDataException("Nao foi possivel localizar o catalogo do PDF.");
        }

        var catalog = ExtractDictionary(ReadObjectBytes(bytes, catalogEntry.offset));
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
        byte[] sourceBytes,
        IReadOnlyDictionary<int, (long offset, int gen)> objectMap,
        PageSequence pages,
        ObjectNumberAllocator allocator,
        IReadOnlyDictionary<int, string> overrides)
    {
        var rootObjectNumber = ReadPagesRoot(sourceBytes, objectMap);
        var reader = new SourceObjectReader(sourceBytes, objectMap, overrides);
        var tree = PdfPageTree.Read(rootObjectNumber, reader);
        return PageTreePlanner.Build(pages, tree, reader, allocator.Next);
    }

    /// <summary>
    /// Leitura de objetos por numero, sobre os bytes do arquivo.
    /// </summary>
    private sealed class SourceObjectReader(
        byte[] bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> map,
        IReadOnlyDictionary<int, string>? overrides)
        : IPdfObjectReader
    {
        public string? DictionaryOf(int objectNumber)
        {
            if (overrides is not null && overrides.TryGetValue(objectNumber, out var patched))
            {
                return patched;
            }

            return map.TryGetValue(objectNumber, out var entry)
                ? ExtractDictionary(ReadObjectBytes(bytes, entry.offset))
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
        var streamKeyword = FindToken(objectBytes, "stream");
        if (streamKeyword < 0)
        {
            return null;
        }

        var dataStart = streamKeyword + "stream".Length;
        if (dataStart < objectBytes.Length && objectBytes[dataStart] == (byte)'\r') dataStart++;
        if (dataStart < objectBytes.Length && objectBytes[dataStart] == (byte)'\n') dataStart++;

        var endstream = FindToken(objectBytes, "endstream");
        if (endstream < 0 || endstream < dataStart)
        {
            return null;
        }

        var dataEnd = endstream;
        if (dataEnd > dataStart && objectBytes[dataEnd - 1] == (byte)'\n') dataEnd--;
        if (dataEnd > dataStart && objectBytes[dataEnd - 1] == (byte)'\r') dataEnd--;

        var data = new byte[dataEnd - dataStart];
        Array.Copy(objectBytes, dataStart, data, 0, data.Length);

        return (ExtractDictionary(objectBytes) ?? "<< >>", data);
    }
}
