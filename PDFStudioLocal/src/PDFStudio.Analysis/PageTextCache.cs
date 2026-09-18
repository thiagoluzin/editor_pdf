namespace PDFStudio.Analysis;

/// <summary>
/// Cache limitado de <see cref="PageText"/> por pagina.
/// </summary>
/// <remarks>
/// <para>
/// Extrair texto nao e de graca: cada pedido parseia o conteudo da pagina.
/// O usuario que seleciona texto com o mouse, da zoom e volta, pediria a mesma
/// pagina dezenas de vezes. Guardar as ultimas paginas resolve isso sem
/// precisar manter o documento inteiro na memoria.
/// </para>
/// <para>
/// O extrator do PdfPig nao e seguro para uso concorrente, entao todo acesso
/// passa pelo mesmo lock. A extracao de uma pagina e curta (milissegundos), o
/// que mantem a indexacao em background convivendo com a selecao em foreground.
/// </para>
/// </remarks>
public sealed class PageTextCache : IPageTextProvider
{
    /// <summary>Paginas guardadas. 64 cobre varias telas de leitura.</summary>
    public const int DefaultCapacity = 64;

    private readonly IPageTextExtractor _extractor;
    private readonly object _gate = new();
    private readonly Dictionary<int, PageText> _pages = new();
    private readonly Queue<int> _insertionOrder = new();
    private readonly int _capacity;

    public PageTextCache(IPageTextExtractor extractor, int capacity = DefaultCapacity)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        _extractor = extractor;
        _capacity = capacity;
    }

    public int PageCount => _extractor.PageCount;

    public PageText GetPageText(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);

        lock (_gate)
        {
            if (_pages.TryGetValue(pageIndex, out var cached))
            {
                return cached;
            }
        }

        // Extrai fora do lock? Nao: o extrator nao e thread-safe. O que se faz
        // e extrair rapido e publicar — o lock protege o dicionario e o
        // extrator, e o custo por pagina e baixo.
        PageText extracted;
        lock (_gate)
        {
            if (_pages.TryGetValue(pageIndex, out var again))
            {
                return again;
            }

            extracted = ExtractSafe(pageIndex);
            Store(pageIndex, extracted);
        }

        return extracted;
    }

    /// <summary>
    /// Extrai a pagina e, se ela nao era conhecida, devolve-a para o chamador
    /// indexar. Usado pela construcao do indice.
    /// </summary>
    public PageText Extract(int pageIndex) => GetPageText(pageIndex);

    private PageText ExtractSafe(int pageIndex)
    {
        try
        {
            if (pageIndex >= _extractor.PageCount)
            {
                return new PageText(pageIndex, Array.Empty<WordBox>());
            }

            return _extractor.Extract(pageIndex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Um PDF que o PDFium abre pode nao abrir no PdfPig (leitores
            // diferentes, tolerancias diferentes). Falhar a pagina inteira por
            // causa de uma pagina quebrada derrubaria a busca do documento todo
            // — aqui a pagina simplesmente fica sem texto.
            Serilog.Log.Warning(ex, "Falha ao extrair texto da pagina {Pagina}.", pageIndex + 1);
            return new PageText(pageIndex, Array.Empty<WordBox>());
        }
    }

    private void Store(int pageIndex, PageText text)
    {
        _pages[pageIndex] = text;
        _insertionOrder.Enqueue(pageIndex);

        while (_pages.Count > _capacity && _insertionOrder.Count > 0)
        {
            _pages.Remove(_insertionOrder.Dequeue());
        }
    }
}
