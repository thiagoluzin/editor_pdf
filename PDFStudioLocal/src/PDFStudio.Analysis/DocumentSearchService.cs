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
public sealed class DocumentSearchService : IPageTextProvider, IDisposable, IAsyncDisposable
{
    private readonly PageTextCache _cache;
    private readonly SearchIndex _index;
    private readonly int _pageCount;
    private readonly object _gate = new();
    private readonly IPageTextExtractor _extractor;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _indexingTask;
    private int _operations;
    internal Action<int>? BeforeInsertForTest;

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
        _extractor = extractor;
        _cache = new PageTextCache(extractor);
        _index = index;

        // Se o banco ja tem o documento inteiro, nao ha o que construir.
        _indexedPages = index.IndexedPageCount;
        // Synchronous Dispose requests shutdown. Keep its deferred errors observed
        // as well as exposing them to asynchronous owners through Completion.
        _ = _closed.Task.ContinueWith(t => Serilog.Log.Error(t.Exception,
            "Falha ao encerrar os recursos de busca."), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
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

    public PageText GetPageText(int pageIndex)
    {
        using var operation = Enter();
        return _cache.GetPageText(pageIndex);
    }

    /// <summary>Completes only when all admitted operations and resource disposal finish.</summary>
    public Task Completion => _closed.Task;

    /// <summary>
    /// Indexa as paginas que faltam. Idempotente e cancelavel: chamar de novo
    /// continua de onde parou.
    /// </summary>
    /// <param name="progress">Chamado com (paginas feitas, total).</param>
    public Task BuildIndexAsync(
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_indexingTask is { IsCompleted: false }) return _indexingTask.WaitAsync(cancellationToken);
            var operation = Enter();
            _indexingTask = Task.Run(async () =>
            {
                using (operation)
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken))
                    await BuildCoreAsync(progress, linked.Token).ConfigureAwait(false);
            });
            _ = _indexingTask.ContinueWith(t => Serilog.Log.Error(t.Exception,
                "Falha na tarefa de indexação."), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return _indexingTask;
        }
    }

    private async Task BuildCoreAsync(IProgress<(int Done, int Total)>? progress, CancellationToken cancellationToken)
    {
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
            var text = _cache.Extract(page);

            var words = new string[text.Words.Count];
            for (var i = 0; i < text.Words.Count; i++)
            {
                words[i] = text.Words[i].Text;
            }

            BeforeInsertForTest?.Invoke(page);
            cancellationToken.ThrowIfCancellationRequested();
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
    public IReadOnlyList<SearchHit> Search(string query) => Search(query, 5000, false, false);

    public IReadOnlyList<SearchHit> Search(string query, int limit, bool matchCase, bool wholeWords)
    {
        using var operation = Enter();
        return _index.Query(query, limit, matchCase, wholeWords);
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
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_operations == 0) _drained.TrySetResult();
        }
        // No lock crosses an await, and no Dispatcher waits for a worker.
        _lifetime.Cancel();
        _ = CloseCoreAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return new ValueTask(Completion);
    }

    private async Task CloseCoreAsync()
    {
        try
        {
            await _drained.Task.ConfigureAwait(false);
            try { _index.Dispose(); }
            finally { (_extractor as IDisposable)?.Dispose(); _lifetime.Dispose(); }
            _closed.TrySetResult();
        }
        catch (Exception ex) { _closed.TrySetException(ex); }
    }

    private Operation Enter()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _operations++;
            return new Operation(this);
        }
    }

    private void Leave()
    {
        lock (_gate)
        {
            if (--_operations == 0 && _disposed) _drained.TrySetResult();
        }
    }

    private sealed class Operation(DocumentSearchService owner) : IDisposable
    {
        public void Dispose() => owner.Leave();
    }
}
