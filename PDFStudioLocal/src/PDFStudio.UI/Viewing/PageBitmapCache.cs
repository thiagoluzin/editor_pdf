using System.Windows.Media.Imaging;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Cache LRU de paginas ja renderizadas.
/// </summary>
/// <remarks>
/// <para>
/// Limitar por <b>quantidade</b> de paginas (as 40 que a S04 sugere) e perigoso:
/// 40 paginas A4 a 200% de zoom sao ~560 MB. O limite que importa e o de
/// <b>bytes</b>; a quantidade fica como segundo limite.
/// </para>
/// <para>
/// A chave inclui a escala: entrar e sair de um zoom nao invalida o que ja foi
/// feito, e voltar ao zoom anterior e instantaneo.
/// </para>
/// <para>
/// <b>Esta classe e thread-safe, e isso nao e zelo: e correcao de defeito
/// medido (S05a).</b> Ela e escrita por ate <c>MaxConcurrentRenders = 4</c>
/// renders em voo — o pump do visualizador lanca <c>_ = RenderAsync(page)</c>
/// fire-and-forget, e cada continuacao pos-<c>ConfigureAwait(false)</c> roda em
/// thread do pool. Sem o lock, o <c>Dictionary</c> interno corrompia: o log do
/// aplicativo acumulou <b>28 excecoes em quatro dias</b>, e um harness de corrida
/// mediu <b>1002 excecoes em 6 s</b>, com quatro modos de falha distintos.
/// Pior que a excecao: o <c>Count</c> chegou a <b>3787</b> contra um teto de 64,
/// ou seja, a expulsao parava e o limite de memoria deixava de valer — e a
/// corrupcao <b>persistia</b> depois de a concorrencia acabar.
/// </para>
/// </remarks>
public sealed class PageBitmapCache
{
    /// <summary>orcamento padrao: 192 MB de pixels.</summary>
    public const long DefaultMaxBytes = 192L * 1024 * 1024;

    /// <summary>Quantidade maxima de entradas, qualquer que seja o tamanho.</summary>
    public const int DefaultMaxEntries = 64;

    /// <summary>
    /// Protege <see cref="_index"/>, <see cref="_lru"/> e <see cref="_currentBytes"/>.
    /// E privado e nunca e tomado enquanto se chama para fora, entao nao ha
    /// caminho de deadlock.
    /// </summary>
    private readonly object _sync = new();

    private readonly Dictionary<CacheKey, LinkedListNode<Entry>> _index = new();
    private readonly LinkedList<Entry> _lru = new();
    private readonly long _maxBytes;
    private readonly int _maxEntries;
    private long _currentBytes;

    public PageBitmapCache(long maxBytes = DefaultMaxBytes, int maxEntries = DefaultMaxEntries)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);

        _maxBytes = maxBytes;
        _maxEntries = maxEntries;
    }

    /// <summary>Bytes de pixels retidos neste momento.</summary>
    public long CurrentBytes
    {
        get
        {
            lock (_sync)
            {
                return _currentBytes;
            }
        }
    }

    /// <summary>Entradas retidas neste momento.</summary>
    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _index.Count;
            }
        }
    }

    private readonly record struct CacheKey(int PageIndex, int ScaleMilli);

    private readonly record struct Entry(CacheKey Key, BitmapSource Bitmap, long Bytes);

    /// <summary>
    /// Tenta recuperar a pagina na escala pedida.
    /// </summary>
    public bool TryGet(int pageIndex, double scale, out BitmapSource? bitmap)
    {
        var key = CreateKey(pageIndex, scale);

        // A leitura tambem muta: o acerto reordena a fila de uso recente.
        lock (_sync)
        {
            if (!_index.TryGetValue(key, out var node))
            {
                bitmap = null;
                return false;
            }

            // Uso recente vai para o fim da fila.
            _lru.Remove(node);
            _lru.AddLast(node);
            bitmap = node.Value.Bitmap;
            return true;
        }
    }

    /// <summary>Guarda a pagina, expulsando as menos usadas se estourar o limite.</summary>
    public void Put(int pageIndex, double scale, BitmapSource bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        var key = CreateKey(pageIndex, scale);

        lock (_sync)
        {
            if (_index.TryGetValue(key, out var existing))
            {
                _currentBytes -= existing.Value.Bytes;
                _lru.Remove(existing);
                _index.Remove(key);
            }

            var node = _lru.AddLast(new Entry(key, bitmap, EstimateBytes(bitmap)));
            _index[key] = node;
            _currentBytes += node.Value.Bytes;

            Trim();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _index.Clear();
            _lru.Clear();
            _currentBytes = 0;
        }
    }

    /// <summary>Remove todas as escalas em cache de uma única página modificada.</summary>
    public void InvalidatePage(int pageIndex)
    {
        lock (_sync)
        {
            if (_index.Count == 0)
            {
                return;
            }

            var toRemove = _index.Where(kv => kv.Key.PageIndex == pageIndex).Select(kv => kv.Value).ToList();
            foreach (var node in toRemove)
            {
                _currentBytes -= node.Value.Bytes;
                _lru.Remove(node);
                _index.Remove(node.Value.Key);
            }
        }
    }

    /// <summary>
    /// Expulsa as entradas menos usadas. <b>Chamado sempre com <see cref="_sync"/>
    /// tomado</b> (so o <see cref="Put"/> o chama) — por isso nao toma o lock:
    /// toma-lo aqui seria reentrante e inofensivo, mas esconderia de quem le que
    /// este metodo depende do lock do chamador.
    /// </summary>
    private void Trim()
    {
        while (_lru.Count > 0 && (_currentBytes > _maxBytes || _lru.Count > _maxEntries))
        {
            var oldest = _lru.First!.Value;
            _lru.RemoveFirst();
            _index.Remove(oldest.Key);
            _currentBytes -= oldest.Bytes;
        }
    }

    private static CacheKey CreateKey(int pageIndex, double scale) =>
        new(pageIndex, (int)Math.Round(scale * 1000.0, MidpointRounding.AwayFromZero));

    /// <summary>
    /// Memoria real do bitmap: 4 bytes por pixel (Bgra32). E o numero que o
    /// orcamento precisa controlar — nao o tamanho do PNG, que nao existe aqui.
    /// </summary>
    private static long EstimateBytes(BitmapSource bitmap) =>
        (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
}
