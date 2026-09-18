using PDFStudio.Core;
using PDFStudio.Core.Pdf;
using PDFStudio.Storage;

namespace PDFStudio.Analysis;

/// <summary>
/// Busca no documento: construcao do indice em background + consulta.
/// </summary>
/// <remarks>
/// <para>
/// O indice e construido uma vez por documento e guardado em disco sob a chave
/// de conteudo (<see cref="DocumentFingerprint"/>). Reabrir o mesmo arquivo
/// reaproveita o que ja foi indexado — o usuario nao paga duas vezes.
/// </para>
/// <para>
/// A construcao roda pagina por pagina e cede a vez entre elas: e o que permite
/// cancelar (fechar o documento no meio) e o que mantem a janela respondendo.
/// </para>
/// </remarks>
public sealed class DocumentSearchService : IPageTextProvider, IDisposable
{
    private readonly PageTextCache _cache;
    private readonly SearchIndex _index;
    private readonly int _pageCount;
    private readonly object _gate = new();

    private int _indexedPages;
    private bool _disposed;

    /// <param name="extractor">Extrator de texto (PdfPig). Passa a ser dono dele.</param>
    /// <param name="index">Indice FTS5 do documento.</param>
    /// <param name="pageCount">Total de paginas, conforme o PDFium.</param>
    public DocumentSearchService(IPageTextExtractor extractor, SearchIndex index, int pageCount)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentOutOfRangeException.ThrowIfNegative(pageCount);

        _pageCount = pageCount;
        _cache = new PageTextCache(extractor);
        _index = index;

        // Se o banco ja tem o documento inteiro, nao ha o que construir.
        _indexedPages = index.IndexedPageCount;
    }

    public int PageCount => _pageCount;

    /// <summary>Paginas ja indexadas.</summary>
    public int IndexedPages
    {
        get
        {
            lock (_gate)
            {
                return _indexedPages;
            }
        }
    }

    /// <summary>O indice cobre o documento inteiro?</summary>
    public bool IsReady => IndexedPages >= _pageCount;

    public PageText GetPageText(int pageIndex) => _cache.GetPageText(pageIndex);

    /// <summary>
    /// Indexa as paginas que faltam. Idempotente e cancelavel: chamar de novo
    /// continua de onde parou.
    /// </summary>
    /// <param name="progress">Chamado com (paginas feitas, total).</param>
    public async Task BuildIndexAsync(
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var start = IndexedPages;
        if (start >= _pageCount)
        {
            progress?.Report((_pageCount, _pageCount));
            return;
        }

        for (var page = start; page < _pageCount; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Extrai e indexa fora da UI. O extrator e protegido por lock
            // internamente; o indice e exclusivo desta tarefa.
            var text = await Task.Run(() => _cache.Extract(page), cancellationToken)
                .ConfigureAwait(false);

            var words = new string[text.Words.Count];
            for (var i = 0; i < text.Words.Count; i++)
            {
                words[i] = text.Words[i].Text;
            }

            _index.InsertPage(page, words);

            lock (_gate)
            {
                _indexedPages = page + 1;
            }

            progress?.Report((page + 1, _pageCount));

            // Cede a vez: sem isso uma indexacao longa prenderia o processador
            // e atrasaria o render das paginas visiveis.
            await Task.Yield();
        }
    }

    /// <summary>
    /// Procura o termo. Devolve as ocorrencias em ordem de leitura.
    /// </summary>
    public IReadOnlyList<SearchHit> Search(string query)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _index.Query(query);
    }

    /// <summary>
    /// Retangulo (em pontos PDF, MediaBox) de uma palavra, para o destaque.
    /// </summary>
    public PdfRect? GetWordBounds(int pageIndex, int wordIndex)
    {
        var text = GetPageText(pageIndex);
        return wordIndex >= 0 && wordIndex < text.Words.Count
            ? text.Words[wordIndex].Bounds
            : null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _index.Dispose();
    }
}
