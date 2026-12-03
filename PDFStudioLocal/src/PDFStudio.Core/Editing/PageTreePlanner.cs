using System.Globalization;

namespace PDFStudio.Core.Editing;

/// <summary>Um objeto novo a anexar no salvamento.</summary>
/// <param name="ObjectNumber">Numero ja alocado acima do maior existente.</param>
/// <param name="Dictionary">Dicionario pronto (com <c>/Length</c> ja correto quando ha stream).</param>
/// <param name="Data">Bytes crus do stream, ou nulo para objeto sem stream.</param>
public sealed record PageTreeNewObject(int ObjectNumber, string Dictionary, byte[]? Data);

/// <summary>
/// O que a gravacao incremental tem de escrever para aplicar as operacoes de pagina.
/// </summary>
public sealed class PageTreePlan
{
    /// <summary>Dicionarios redefinidos: numero do objeto -&gt; texto do dicionario.</summary>
    public required IReadOnlyDictionary<int, string> DictionaryPatches { get; init; }

    /// <summary>Objetos novos (pagina duplicada, content stream copiado, pagina em branco).</summary>
    public required IReadOnlyList<PageTreeNewObject> NewObjects { get; init; }

    /// <summary>Total de paginas do documento salvo.</summary>
    public required int PageCount { get; init; }

    /// <summary>Descricao humana (vai para a barra de status).</summary>
    public required string Description { get; init; }

    /// <summary>Avisos que nao impedem a gravacao (ex.: arvore achatada).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Converte o estado da sessao (<see cref="PageSequence"/>) numa diferenca da
/// arvore de paginas do arquivo (<see cref="PdfPageTree"/>).
/// </summary>
/// <remarks>
/// <b>S15.</b> Todas as operacoes de pagina sao expressas como <b>uma</b> ordem
/// final de paginas mais as rotacoes. Nao existe "plano de mover" separado de
/// "plano de excluir": o usuario mexe nas paginas livremente e o salvamento
/// escreve a ordem resultante de uma vez — o mesmo desenho da S12 para content
/// streams, e pela mesma razao (duas operacoes na mesma sessao nao podem se
/// atropelar em cima de ranges que mudam a cada gravacao).
/// </remarks>
public static partial class PageTreePlanner
{
    /// <summary>
    /// Monta o plano. <paramref name="allocate"/> devolve numeros de objeto novos
    /// (acima do maior existente) — e o writer quem sabe qual e o maior.
    /// </summary>
    public static PageTreePlan Build(
        PageSequence sequence,
        PdfPageTree tree,
        IPdfObjectReader reader,
        Func<int> allocate, int catalogNumber = 0)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(allocate);

        if (tree.PageCount == 0)
        {
            throw new InvalidDataException("O documento nao tem paginas para gerenciar.");
        }

        var visible = sequence.Visible;
        if (visible.Count == 0)
        {
            throw new InvalidOperationException(
                "Nao e possivel salvar: todas as paginas foram excluidas.");
        }

        var patches = new Dictionary<int, string>();
        var newObjects = new List<PageTreeNewObject>();
        var warnings = new List<string>();

        var isFlat = tree.Leaves.Values.All(p => p.ParentObjectNumber == tree.RootObjectNumber);
        if (!isFlat)
        {
            // Arvore aninhada: reordenar o /Kids de um pai imediato deixaria o
            // /Count dos ancestrais inconsistente (armadilha 4). Achata-se no no
            // raiz — mas antes cada pagina recebe copia do que herdava, senao o
            // achatamento perderia /Resources, /MediaBox e /Rotate (armadilha 16).
            warnings.Add(
                "A arvore de paginas era aninhada e foi achatada; os atributos " +
                "herdados foram copiados para cada pagina.");
        }

        var context = new BuildContext(tree, reader, patches, newObjects, allocate, warnings, isFlat, catalogNumber);

        // 1. Cada entrada visivel vira o objeto de pagina que a representa:
        //    o do arquivo, uma copia (duplicata) ou um novo (em branco).
        var finalOrder = new List<int>(visible.Count);
        foreach (var entry in visible)
        {
            finalOrder.Add(ResolvePageObject(entry, context));
        }
        context.Tags?.WriteParentTree();

        // 2. Rotacao: sempre na pagina, nunca no ancestral.
        ApplyRotations(visible, tree, finalOrder, patches, newObjects);

        // 2b. Recorte (/CropBox): aplica overrides da Fase 4 direto na pagina.
        ApplyCrops(visible, tree, finalOrder, patches, newObjects);

        // 3. Remonta o /Kids da raiz na ordem final e corrige o /Count.
        var root = tree.Interior[tree.RootObjectNumber];
        patches[tree.RootObjectNumber] = SetEntry(
            SetEntry(root.Dictionary, "/Kids", KidsValue(finalOrder)),
            "/Count",
            finalOrder.Count.ToString(CultureInfo.InvariantCulture));

        var removed = sequence.All.Count(e => e.IsDeleted);
        return new PageTreePlan
        {
            DictionaryPatches = patches,
            NewObjects = newObjects,
            PageCount = finalOrder.Count,
            Description = Describe(sequence, removed),
            Warnings = warnings,
        };
    }

    private sealed record BuildContext(
        PdfPageTree Tree,
        IPdfObjectReader Reader,
        Dictionary<int, string> Patches,
        List<PageTreeNewObject> NewObjects,
        Func<int> Allocate,
        List<string> Warnings,
        bool IsFlat, int CatalogNumber)
    {
        public Dictionary<int, int> OriginalWidgets { get; } = [];
        public StructureCopies? Tags { get; set; }
        public string Dictionary(int number) => Patches.GetValueOrDefault(number) ?? Reader.DictionaryOf(number)
            ?? throw new InvalidDataException($"Dicionário PDF ausente no objeto {number}.");
    }

    private static int ResolvePageObject(PageEntry entry, BuildContext context)
    {
        if (entry.IsBlank)
        {
            return BuildBlankPage(context);
        }

        var sourceNumber = context.Tree.PageOrder[entry.SourceIndex];

        // Pagina que ja existe no arquivo: reaproveita o objeto. Se a arvore vai
        // ser achatada, materializa antes o que ela herdava.
        if (entry.DuplicateOf < 0)
        {
            if (!context.IsFlat)
            {
                context.Patches[sourceNumber] = MaterializeInherited(
                    context.Patches.GetValueOrDefault(sourceNumber, context.Tree.Leaves[sourceNumber].Dictionary), sourceNumber, context.Tree);
            }

            return sourceNumber;
        }

        return BuildDuplicate(sourceNumber, context);
    }

    /// <summary>
    /// Duplicata: objeto de pagina novo e <b>content stream proprio</b>.
    /// </summary>
    /// <remarks>
    /// Duplicar e barato justamente porque as duas apontariam para o mesmo
    /// content stream — e e exatamente por isso que editar o texto de uma
    /// mudaria as duas (armadilha 1). Copiar o stream custa o tamanho dele e
    /// compra a garantia. <c>/Resources</c> pode continuar compartilhado: recurso
    /// so e acrescentado, e acrescentar nas duas e inofensivo.
    /// </remarks>
    private static int BuildDuplicate(int sourceNumber, BuildContext context)
    {
        var source = context.Tree.Leaves[sourceNumber];
        var pageNumber = context.Allocate();

        var contents = new List<int>();
        foreach (var contentNumber in source.ContentObjectNumbers)
        {
            var raw = context.Reader.RawStreamOf(contentNumber);
            if (raw is null)
            {
                throw new NotSupportedException($"O conteúdo {contentNumber} não pode ser copiado com segurança. Desfaça a duplicação; nenhum resultado foi publicado.");
            }

            var copy = context.Allocate();
            context.NewObjects.Add(new PageTreeNewObject(copy, raw.Value.Dictionary, raw.Value.Data));
            contents.Add(copy);
        }

        var dictionary = SetEntry(source.Dictionary, "/Parent", Reference(context.Tree.RootObjectNumber));
        if (source.HasAnnots)
            dictionary = SetEntry(dictionary, "/Annots", CopyPageAnnotations(source, pageNumber, context));
        if (EntryValue(dictionary, "StructParents") is { } pageKey)
            dictionary = SetEntry(dictionary, "/StructParents", (context.Tags ??= new(context)).CopyPage(pageKey, pageNumber));
        dictionary = contents.Count > 0
            ? SetEntry(dictionary, "/Contents", contents.Count == 1
                ? Reference(contents[0])
                : KidsValue(contents))
            : RemoveEntry(dictionary, "/Contents");

        if (!context.IsFlat)
        {
            dictionary = MaterializeInherited(dictionary, sourceNumber, context.Tree);
        }

        context.NewObjects.Add(new PageTreeNewObject(pageNumber, dictionary, null));
        return pageNumber;
    }

    private static int BuildBlankPage(BuildContext context)
    {
        var pageNumber = context.Allocate();
        var contents = context.Allocate();

        var mediaBox = context.Tree.PageCount > 0
            ? ReadMediaBox(context.Tree.Leaves[context.Tree.PageOrder[0]].Dictionary)
                ?? "[0 0 595.276 841.89]"
            : "[0 0 595.276 841.89]";

        // /Contents e opcional para pagina vazia, mas alguns leitores reclamam
        // da ausencia; um stream de zero byte resolve e custa 40 bytes.
        context.NewObjects.Add(new PageTreeNewObject(contents, "<< /Length 0 >>", []));
        context.NewObjects.Add(new PageTreeNewObject(
            pageNumber,
            $"<< /Type /Page /Parent {Reference(context.Tree.RootObjectNumber)} " +
            $"/MediaBox {mediaBox} /Contents {Reference(contents)} >>",
            null));

        return pageNumber;
    }

    /// <summary>
    /// Escreve a rotacao resultante em cada pagina que o usuario girou.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Armadilha nº 3 da S15.</b> O <c>RotationDelta</c> e o total acumulado
    /// (0..3), nao uma lista de giros. Girar quatro vezes volta a zero, e com
    /// delta zero nada e escrito — o dicionario da pagina sai <b>inalterado</b>,
    /// inclusive "/Rotate ausente continua ausente".
    /// </para>
    /// <para>
    /// A gravacao e sempre na <b>pagina</b>. Escrever no <c>/Pages</c> mudaria a
    /// rotacao de paginas que o usuario nao pediu para girar.
    /// </para>
    /// </remarks>
    private static void ApplyRotations(
        IReadOnlyList<PageEntry> visible,
        PdfPageTree tree,
        List<int> finalOrder,
        Dictionary<int, string> patches,
        List<PageTreeNewObject> newObjects)
    {
        for (var i = 0; i < visible.Count; i++)
        {
            var entry = visible[i];
            if (entry.RotationDelta == 0)
            {
                continue;
            }

            var pageNumber = finalOrder[i];
            var newIndex = newObjects.FindIndex(item => item.ObjectNumber == pageNumber);
            var current = patches.TryGetValue(pageNumber, out var patched)
                ? patched
                : newIndex >= 0 ? newObjects[newIndex].Dictionary : tree.Leaves[pageNumber].Dictionary;

            // Rotacao de partida: a do arquivo (ja com heranca resolvida). Para
            // duplicata, a da pagina de origem — o dicionario copiado ja a traz.
            var sourceNumber = entry.SourceIndex >= 0 && entry.SourceIndex < tree.PageOrder.Count
                ? tree.PageOrder[entry.SourceIndex]
                : -1;

            var baseRotation = sourceNumber > 0 && tree.Leaves.ContainsKey(sourceNumber)
                ? tree.EffectiveRotation(sourceNumber)
                : 0;

            if (entry.IsBlank)
            {
                baseRotation = 0;
            }

            var target = Normalize(baseRotation + (entry.RotationDelta * 90));
            var declared = PdfPageTree.ReadInt(current, "/Rotate");

            if (declared == target)
            {
                continue;
            }

            // Nenhum "/Rotate redundante" e escrito aqui: quem garante isso e o
            // `continue` do delta zero, acima. Testar `target == baseRotation`
            // neste ponto era codigo morto — com delta != 0 o alvo nunca e igual
            // a rotacao de partida, e a mutacao P04 provou (sobreviveu porque
            // nenhuma entrada chega aqui com os dois iguais).

            var rotated = SetEntry(
                current,
                "/Rotate",
                target.ToString(CultureInfo.InvariantCulture));
            if (newIndex >= 0)
                newObjects[newIndex] = newObjects[newIndex] with { Dictionary = rotated };
            else
                patches[pageNumber] = rotated;
        }
    }

    /// <summary>
    /// Copia para a pagina os atributos que ela herdava dos nos interiores.
    /// </summary>
    /// <remarks>
    /// So chamado quando a arvore vai ser achatada: sem o ancestral, a heranca
    /// desapareceria e a pagina sairia sem <c>/Resources</c> ou sem
    /// <c>/MediaBox</c> — corrupcao silenciosa, o pior desfecho.
    /// </remarks>
    private static string MaterializeInherited(string dictionary, int pageNumber, PdfPageTree tree)
    {
        var inherited = new[] { "/Resources", "/MediaBox", "/CropBox", "/Rotate" };
        foreach (var key in inherited)
        {
            if (PdfDictionaryText.FindTopLevelKey(dictionary, key.TrimStart('/')) >= 0)
            {
                continue;
            }

            var parent = tree.Leaves[pageNumber].ParentObjectNumber;
            var guard = 0;
            while (parent > 0 && tree.Interior.TryGetValue(parent, out var node) && guard++ < 64)
            {
                var pos = PdfDictionaryText.FindTopLevelKey(node.Dictionary, key.TrimStart('/'));
                if (pos >= 0)
                {
                    var valueStart = PdfDictionaryText.SkipWhitespace(node.Dictionary, pos);
                    var valueEnd = PdfDictionaryText.SkipValue(node.Dictionary, valueStart);
                    dictionary = SetEntry(dictionary, key, node.Dictionary[valueStart..valueEnd].Trim());
                    break;
                }

                parent = node.ParentObjectNumber;
            }
        }

        return dictionary;
    }

    private static string? ReadMediaBox(string dictionary)
    {
        var pos = PdfDictionaryText.FindTopLevelKey(dictionary, "MediaBox");
        if (pos < 0)
        {
            return null;
        }

        var start = PdfDictionaryText.SkipWhitespace(dictionary, pos);
        var end = PdfDictionaryText.SkipValue(dictionary, start);
        return end > start ? dictionary[start..end].Trim() : null;
    }

    private static string Describe(PageSequence sequence, int removed)
    {
        var parts = new List<string>();
        if (removed > 0)
        {
            parts.Add(removed == 1 ? "1 pagina excluida" : $"{removed} paginas excluidas");
        }

        var added = sequence.All.Count(e => e.DuplicateOf >= 0 || e.IsBlank);
        if (added > 0)
        {
            parts.Add(added == 1 ? "1 pagina adicionada" : $"{added} paginas adicionadas");
        }

        var rotated = sequence.All.Count(e => e.RotationDelta != 0);
        if (rotated > 0)
        {
            parts.Add(rotated == 1 ? "1 pagina girada" : $"{rotated} paginas giradas");
        }

        var cropped = sequence.All.Count(e => e.CropBoxOverride.HasValue);
        if (cropped > 0)
        {
            parts.Add(cropped == 1 ? "1 pagina recortada" : $"{cropped} paginas recortadas");
        }

        if (parts.Count == 0)
        {
            parts.Add("ordem das paginas alterada");
        }

        return string.Join(", ", parts) + $" — {sequence.VisibleCount} pagina(s) no arquivo";
    }

    private static void ApplyCrops(
        IReadOnlyList<PageEntry> visible,
        PdfPageTree tree,
        List<int> finalOrder,
        Dictionary<int, string> patches,
        List<PageTreeNewObject> newObjects)
    {
        for (var i = 0; i < visible.Count; i++)
        {
            if (visible[i].CropBoxOverride is not { } cropBox)
            {
                continue;
            }

            var pageNumber = finalOrder[i];
            var newIndex = newObjects.FindIndex(item => item.ObjectNumber == pageNumber);
            var current = patches.TryGetValue(pageNumber, out var patched)
                ? patched
                : newIndex >= 0 ? newObjects[newIndex].Dictionary : tree.Leaves[pageNumber].Dictionary;

            var value = string.Create(
                CultureInfo.InvariantCulture,
                $"[{cropBox.Left:0.###} {cropBox.Bottom:0.###} {cropBox.Right:0.###} {cropBox.Top:0.###}]");

            var updated = SetEntry(current, "/CropBox", value);
            if (newIndex >= 0)
                newObjects[newIndex] = newObjects[newIndex] with { Dictionary = updated };
            else
                patches[pageNumber] = updated;
        }
    }

    private static int Normalize(int degrees)
    {
        var mod = degrees % 360;
        return mod < 0 ? mod + 360 : mod;
    }

    private static string Reference(int objectNumber) => $"{objectNumber} 0 R";

    private static string KidsValue(IEnumerable<int> objectNumbers) =>
        "[ " + string.Join(' ', objectNumbers.Select(o => $"{o} 0 R")) + " ]";

    /// <summary>
    /// Substitui a entrada <paramref name="key"/>; se nao existe, acrescenta no fim.
    /// </summary>
    private static string SetEntry(string dictionary, string key, string value)
    {
        var pos = PdfDictionaryText.FindTopLevelKey(dictionary, key.TrimStart('/'));
        if (pos < 0)
        {
            var end = PdfDictionaryText.EndOfDictionary(dictionary, 0);
            return PdfDictionaryText.InsertEntry(
                dictionary, end < 0 ? dictionary.Length : end, key.TrimStart('/'), value);
        }

        var valueStart = PdfDictionaryText.SkipWhitespace(dictionary, pos);
        var valueEnd = PdfDictionaryText.SkipValue(dictionary, valueStart);
        return string.Concat(
            dictionary.AsSpan(0, valueStart),
            value,
            dictionary.AsSpan(valueEnd));
    }

    private static string RemoveEntry(string dictionary, string key) =>
        PdfDictionaryText.RemoveEntry(dictionary, key.TrimStart('/'));
}
