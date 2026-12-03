namespace PDFStudio.Core.Editing;

/// <summary>
/// Uma pagina da sessao de edicao.
/// </summary>
/// <remarks>
/// <b>S15.</b> A <see cref="PageEntry"/> e a unidade de identidade do gerenciador
/// de paginas — nao o indice. Um <c>Move</c> muda a posicao e <c>Id</c> fica; um
/// <c>Delete</c> <b>marca</b> em vez de remover, para o <c>Undo</c> devolver a
/// pagina a posicao exata sem precisar guardar o indice antigo.
/// </remarks>
public sealed class PageEntry
{
    /// <summary>Identidade estavel da pagina na sessao. Nunca muda, nunca reusa.</summary>
    public required int Id { get; init; }

    /// <summary>
    /// Indice da pagina <b>no arquivo</b> de onde esta veio; <c>-1</c> para pagina
    /// criada na sessao (em branco).
    /// </summary>
    /// <remarks>
    /// <b>Armadilha nº 13 da S15.</b> O <c>EditableDocument</c> continua indexado
    /// pela ordem do <b>arquivo</b>. Reordenar nao remapeia texto: a ordem exibida
    /// e daqui, a identidade do texto e de la.
    /// </remarks>
    public required int SourceIndex { get; init; }

    /// <summary>Quartos de volta acumulados pelo usuario (0..3), somados a rotacao do arquivo.</summary>
    public int RotationDelta { get; set; }

    /// <summary>Marcada como excluida: sai da ordem visivel, volta no <c>Undo</c>.</summary>
    public bool IsDeleted { get; set; }

    /// <summary>Recorte (/CropBox) aplicado na sessão em pontos PDF nativos (Fase 4).</summary>
    public PDFStudio.DocumentModel.ModelBounds? CropBoxOverride { get; set; }

    /// <summary>
    /// <c>Id</c> da pagina da qual esta e copia; <c>-1</c> quando nao e duplicata.
    /// </summary>
    public int DuplicateOf { get; init; } = -1;

    /// <summary>Pagina em branco criada na sessao (sem conteudo no arquivo).</summary>
    public bool IsBlank => SourceIndex < 0;

    public PageEntry Clone() => new()
    {
        Id = Id,
        SourceIndex = SourceIndex,
        RotationDelta = RotationDelta,
        IsDeleted = IsDeleted,
        CropBoxOverride = CropBoxOverride,
        DuplicateOf = DuplicateOf,
    };
}

/// <summary>
/// Estado mutavel das paginas na sessao de edicao.
/// </summary>
/// <remarks>
/// <para>
/// <b>S15.</b> O <c>PdfDocumentModel</c> da S07 e imutavel e o
/// <c>EditableDocument</c> da S10 so conhece texto. Nenhum dos dois guarda
/// "quais paginas existem e em que ordem" — que e exatamente o que o gerenciador
/// precisa mutar.
/// </para>
/// <para>
/// <b>Undo por memento</b>, como na S10: <see cref="Snapshot"/> / <see cref="Restore"/>
/// sobre a lista inteira. 500 entradas por comando e barato (cada uma e um
/// <c>record</c> de 5 campos), e e a unica forma de garantir que o undo de um
/// <c>Move</c> devolva a ordem exata — nao o inverso do movimento.
/// </para>
/// </remarks>
public sealed class PageSequence
{
    private readonly List<PageEntry> _entries;
    private int _nextId;

    public PageSequence(int pageCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageCount);
        _entries = new List<PageEntry>(pageCount);
        for (var i = 0; i < pageCount; i++)
        {
            _entries.Add(new PageEntry { Id = ++_nextId, SourceIndex = i });
        }
    }

    private PageSequence(IEnumerable<PageEntry> entries, int nextId)
    {
        _entries = entries.Select(e => e.Clone()).ToList();
        _nextId = nextId;
    }

    /// <summary>Todas as entradas, inclusive as excluidas (ordem da sessao).</summary>
    public IReadOnlyList<PageEntry> All => _entries;

    /// <summary>Entradas na ordem visivel (excluidas fora).</summary>
    public IReadOnlyList<PageEntry> Visible => _entries.Where(e => !e.IsDeleted).ToList();

    public int VisibleCount => _entries.Count(e => !e.IsDeleted);

    public bool HasChanges => _entries.Any(e =>
        e.IsDeleted || e.RotationDelta != 0 || e.CropBoxOverride.HasValue || e.IsBlank || e.DuplicateOf >= 0)
        || !_entries.Where(e => !e.IsDeleted).Select(e => e.SourceIndex)
            .SequenceEqual(Enumerable.Range(0, _entries.Count(e => !e.IsDeleted)));

    public PageEntry? ById(int id) => _entries.FirstOrDefault(e => e.Id == id);

    public IReadOnlyList<PageEntry> Snapshot() => _entries.Select(e => e.Clone()).ToList();

    public void Restore(IReadOnlyList<PageEntry> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _entries.Clear();
        _entries.AddRange(snapshot.Select(e => e.Clone()));
        _nextId = Math.Max(_nextId, _entries.Count == 0 ? 0 : _entries.Max(e => e.Id));
    }

    // ==================================================================
    //  Operacoes (mutam o estado; os comandos e que fazem o memento)
    // ==================================================================

    /// <summary>Move a pagina para a posicao <paramref name="targetVisibleIndex"/> da ordem visivel.</summary>
    public void ApplyMove(int id, int targetVisibleIndex)
        => ApplyMove([id], targetVisibleIndex);

    public void ApplyMove(IReadOnlyList<int> orderedIds, int targetVisibleIndex)
    {
        var selected = orderedIds.ToHashSet();
        var visible = _entries.Where(e => !e.IsDeleted && selected.Contains(e.Id)).ToDictionary(e => e.Id);
        if (visible.Count != orderedIds.Count) throw new ArgumentException("Seleção de páginas inválida.", nameof(orderedIds));
        _entries.RemoveAll(e => selected.Contains(e.Id));
        var position = IndexOfVisiblePosition(Math.Clamp(targetVisibleIndex, 0, VisibleCount));
        _entries.InsertRange(position, orderedIds.Select(id => visible[id]));
    }

    /// <summary>Marca paginas como excluidas.</summary>
    public void ApplyDelete(IEnumerable<int> ids)
    {
        var set = ids.ToHashSet();
        if (set.Count == 0)
        {
            return;
        }

        foreach (var entry in _entries.Where(e => set.Contains(e.Id)))
        {
            entry.IsDeleted = true;
        }
    }

    /// <summary>Soma quartos de volta (normalizado em 0..3).</summary>
    public void ApplyRotate(IEnumerable<int> ids, int quarters)
    {
        var set = ids.ToHashSet();
        foreach (var entry in _entries.Where(e => set.Contains(e.Id)))
        {
            entry.RotationDelta = Normalize(entry.RotationDelta + quarters);
        }
    }

    /// <summary>Define ou limpa o recorte (<c>/CropBox</c>) nas páginas escolhidas.</summary>
    public void ApplyCrop(IEnumerable<int> ids, PDFStudio.DocumentModel.ModelBounds? cropBox)
    {
        var set = ids.ToHashSet();
        foreach (var entry in _entries.Where(e => set.Contains(e.Id)))
        {
            entry.CropBoxOverride = cropBox;
        }
    }

    /// <summary>
    /// Duplica a pagina, inserindo a copia <b>logo depois</b> da original.
    /// </summary>
    public int ApplyDuplicate(int sourceId)
    {
        var source = ById(sourceId) ?? throw new ArgumentOutOfRangeException(nameof(sourceId));
        var copy = new PageEntry
        {
            Id = ++_nextId,
            SourceIndex = source.SourceIndex,
            RotationDelta = source.RotationDelta,
            CropBoxOverride = source.CropBoxOverride,
            DuplicateOf = source.Id,
        };

        _entries.Insert(_entries.IndexOf(source) + 1, copy);
        return copy.Id;
    }

    /// <summary>Insere uma pagina em branco depois de <paramref name="afterId"/> (no fim se &lt; 0).</summary>
    public int ApplyInsertBlank(int afterId)
    {
        var blank = new PageEntry { Id = ++_nextId, SourceIndex = -1 };
        var anchor = afterId >= 0 ? ById(afterId) : null;
        var at = anchor is null ? _entries.Count : _entries.IndexOf(anchor) + 1;
        _entries.Insert(at, blank);
        return blank.Id;
    }

    private static int Normalize(int quarters)
    {
        var mod = quarters % 4;
        return mod < 0 ? mod + 4 : mod;
    }

    /// <summary>
    /// Indice real (na lista com excluidas) da posicao <paramref name="visiblePosition"/>
    /// contada so entre as visiveis.
    /// </summary>
    private int IndexOfVisiblePosition(int visiblePosition)
    {
        var seen = 0;
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].IsDeleted)
            {
                continue;
            }

            if (seen == visiblePosition)
            {
                return i;
            }

            seen++;
        }

        return _entries.Count;
    }
}
