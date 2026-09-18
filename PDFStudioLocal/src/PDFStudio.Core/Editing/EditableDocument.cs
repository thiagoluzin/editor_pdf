using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Representacao mutavel do documento para a sessao de edicao.
/// </summary>
/// <remarks>
/// <para>
/// <b>S10.</b> O <c>PdfDocumentModel</c> da S07 e imutavel (init-only). Para
/// editar sem re-analisar o PDF a cada comando, a sessao usa um
/// <see cref="EditableDocument"/> que possui listas mutaveis de objetos.
/// </para>
/// <para>
/// O snapshot do estado inicial (para mementos e recovery) e feito via
/// <see cref="SnapshotPages"/> + <see cref="RestorePages"/>.
/// </para>
/// </remarks>
public sealed class EditableDocument
{
    private readonly List<List<TextObject>> _pages;

    public EditableDocument(IEnumerable<IReadOnlyList<TextObject>> initialPages)
    {
        ArgumentNullException.ThrowIfNull(initialPages);
        _pages = initialPages
            .Select(p => p.ToList())
            .ToList();
    }

    /// <summary>Numero de paginas.</summary>
    public int PageCount => _pages.Count;

    /// <summary>Quantos objetos de texto na pagina.</summary>
    public int TextCount(int pageIndex) =>
        pageIndex < 0 || pageIndex >= _pages.Count
            ? throw new ArgumentOutOfRangeException(nameof(pageIndex))
            : _pages[pageIndex].Count;

    /// <summary>Le um objeto de texto da pagina.</summary>
    public TextObject GetText(int pageIndex, int objectIndex)
    {
        Validate(pageIndex, objectIndex);
        return _pages[pageIndex][objectIndex];
    }

    /// <summary>Substitui um objeto de texto na pagina (usado por Move).</summary>
    public void ReplaceText(int pageIndex, int objectIndex, TextObject replacement)
    {
        Validate(pageIndex, objectIndex);
        _pages[pageIndex][objectIndex] = replacement;
    }

    /// <summary>Remove um objeto de texto da pagina.</summary>
    public void RemoveText(int pageIndex, int objectIndex)
    {
        Validate(pageIndex, objectIndex);
        _pages[pageIndex].RemoveAt(objectIndex);
    }

    /// <summary>Insere um objeto de texto na pagina (Undo de Remove).</summary>
    public void InsertText(int pageIndex, int objectIndex, TextObject text)
    {
        Validate(pageIndex, objectIndex, allowEnd: true);
        _pages[pageIndex].Insert(objectIndex, text);
    }

    /// <summary>
    /// Copia das paginas atuais (para o memento do comando ou para um snapshot
    /// do autosave).
    /// </summary>
    /// <remarks>
    /// Cada <see cref="TextObject"/> e clonado via <c>TextObject.Clone()</c>
    /// (shallow copy suficiente: os campos do TextObject sao value-type ou
    /// imutaveis). Sem o clone, uma mudanca em <c>CurrentText</c> no objeto
    /// "vivo" vaza para o snapshot e desfaz a serventia do memento.
    /// </remarks>
    public IReadOnlyList<IReadOnlyList<TextObject>> SnapshotPages() =>
        _pages
            .Select(p => (IReadOnlyList<TextObject>)p.Select(t => t.Clone()).ToList())
            .ToList();

    /// <summary>
    /// Restaura as paginas para um snapshot (usado por Undo e recovery).
    /// </summary>
    public void RestorePages(IReadOnlyList<IReadOnlyList<TextObject>> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _pages.Clear();
        foreach (var page in snapshot)
        {
            _pages.Add(page.ToList());
        }
    }

    private void Validate(int pageIndex, int objectIndex, bool allowEnd = false)
    {
        if (pageIndex < 0 || pageIndex >= _pages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }

        var max = _pages[pageIndex].Count;
        if (objectIndex < 0 || objectIndex > max || (!allowEnd && objectIndex == max))
        {
            throw new ArgumentOutOfRangeException(nameof(objectIndex));
        }
    }
}