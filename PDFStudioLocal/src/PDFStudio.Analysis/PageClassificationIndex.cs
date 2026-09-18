using PDFStudio.DocumentModel;

namespace PDFStudio.Analysis;

/// <summary>
/// Classifica as paginas de um documento e <b>memoriza</b> o resultado por
/// pagina.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 10 da S08.</b> Classificar 500 paginas na abertura trava a
/// UI; classificar a cada rolagem faz a barra de status piscar. O cache resolve
/// os dois: a classificacao de uma pagina so muda se o documento mudar, e o
/// documento (nesta fase) e somente leitura.
/// </para>
/// <para>
/// O classificador em si e puro (<see cref="PageClassifier"/>), entao o cache
/// nao muda o resultado — so evita repetir a conta. Se a pagina for editada
/// (Fase 3), chame <see cref="Invalidate"/>.
/// </para>
/// </remarks>
public sealed class PageClassificationIndex
{
    private readonly IPageClassifier _classifier;
    private readonly Dictionary<int, PageClassification> _cache = [];

    public PageClassificationIndex(IPageClassifier? classifier = null) =>
        _classifier = classifier ?? new PageClassifier();

    /// <summary>Quantas paginas ja foram classificadas (para diagnostico/teste).</summary>
    public int Count => _cache.Count;

    /// <summary>Classifica (ou devolve do cache) uma pagina.</summary>
    public PageClassification Get(PageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (_cache.TryGetValue(page.PageIndex, out var cached))
        {
            return cached;
        }

        var classification = _classifier.Classify(page);
        _cache[page.PageIndex] = classification;
        return classification;
    }

    /// <summary>Classifica todas as paginas do documento, na ordem.</summary>
    public IReadOnlyList<PageClassification> ClassifyAll(
        PdfDocumentModel document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        var results = new List<PageClassification>(document.Pages.Count);
        foreach (var page in document.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(Get(page));
        }

        return results;
    }

    /// <summary>Descarta a classificacao de uma pagina (depois de edita-la).</summary>
    public void Invalidate(int pageIndex) => _cache.Remove(pageIndex);

    /// <summary>Descarta tudo (documento trocado).</summary>
    public void Clear() => _cache.Clear();
}
