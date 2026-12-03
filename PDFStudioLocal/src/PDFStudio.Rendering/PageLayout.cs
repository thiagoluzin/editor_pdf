using PDFStudio.Core.Pdf;

namespace PDFStudio.Rendering;

/// <summary>Intervalo inclusivo de indices de pagina.</summary>
public readonly record struct PageRange(int Start, int End)
{
    public static PageRange Empty => new(0, -1);

    public bool IsEmpty => End < Start;

    public int Count => IsEmpty ? 0 : End - Start + 1;

    public bool Contains(int pageIndex) => pageIndex >= Start && pageIndex <= End;
}

/// <summary>
/// Geometria vertical do documento: onde cada pagina comeca e quanto mede.
/// </summary>
/// <remarks>
/// <para>
/// O viewer nao descobre "o que esta visivel" perguntando ao WPF — isso exigiria
/// varrer a arvore visual e acoplaria o render ao comportamento do panel.
/// Aqui a posicao de cada pagina e calculada a partir dos tamanhos, entao o
/// intervalo visivel sai por busca binaria: barato, testavel e independente da
/// virtualizacao. A S05 (sincronia de miniaturas) e a S06 (rolar ate o resultado
/// da busca) usam exatamente a mesma conta.
/// </para>
/// <para>
/// As alturas vem do PDFium e portanto <b>ja incluem a rotacao</b> da pagina
/// (uma A4 com <c>/Rotate 90</c> mede 842 x 595). Nao ha correcao a fazer aqui.
/// </para>
/// </remarks>
public sealed class PageLayout
{
    /// <summary>Espaco em DIPs entre paginas.</summary>
    public const double DefaultPageMargin = 8.0;

    private readonly double[] _tops;
    private readonly double[] _heights;
    private readonly double[] _widths;
    private readonly bool _facing, _cover;

    public PageLayout(IReadOnlyList<PdfSize> pageSizes, double zoom, double pageMargin = DefaultPageMargin,
        bool facing = false, bool cover = false)
    {
        ArgumentNullException.ThrowIfNull(pageSizes);
        if (double.IsNaN(zoom) || zoom <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(zoom), zoom, "O zoom deve ser positivo.");
        }

        PageSizes = pageSizes;
        Zoom = zoom;
        PageMargin = pageMargin;
        _facing = facing;
        _cover = cover;

        var count = pageSizes.Count;
        _tops = new double[count];
        _heights = new double[count];
        _widths = new double[count];

        var y = 0.0;
        var maxWidth = 0.0;
        for (var i = 0; i < count; i++)
        {
            var size = pageSizes[i];
            var width = Math.Max(1.0, size.Width * zoom);
            var height = Math.Max(1.0, size.Height * zoom);

            _tops[i] = y;
            _widths[i] = width;
            _heights[i] = height;
            if (width > maxWidth)
            {
                maxWidth = width;
            }

            if (i == SpreadEnd(i))
            {
                int first = SpreadStart(i);
                double leftWidth = i != first || _facing && _cover ? _widths[first] : 0;
                MaxSpreadWidth = Math.Max(MaxSpreadWidth, width + leftWidth);
                y += Math.Max(height, _heights[SpreadStart(i)]) + pageMargin;
            }
        }

        // A margem e somada entre paginas; depois da ultima ela nao existe.
        TotalHeight = count == 0 ? 0 : Math.Max(0.0, y - pageMargin);
        MaxPageWidth = maxWidth;
    }

    public IReadOnlyList<PdfSize> PageSizes { get; }

    /// <summary>Zoom (1.0 = 100%: 1 ponto PDF = 1 DIP).</summary>
    public double Zoom { get; }

    public double PageMargin { get; }

    public int PageCount => _tops.Length;

    public int SpreadStart(int index) => !_facing || _cover && index == 0 ? index :
        index - ((index - (_cover ? 1 : 0)) % 2);
    public int SpreadEnd(int index) => !_facing || _cover && index == 0 ? index :
        Math.Min(PageCount - 1, SpreadStart(index) + 1);

    /// <summary>Altura total do conteudo rolavel, em DIPs.</summary>
    public double TotalHeight { get; }

    /// <summary>Largura da pagina mais larga, em DIPs.</summary>
    public double MaxPageWidth { get; }

    public double MaxSpreadWidth { get; private set; }

    public double GetPageTop(int pageIndex) => _tops[pageIndex];

    public double GetPageHeight(int pageIndex) => _heights[pageIndex];

    public double GetPageWidth(int pageIndex) => _widths[pageIndex];

    /// <summary>Retangulo da pagina em DIPs (X = 0, Y = topo no conteudo rolavel).</summary>
    public PdfRect GetPageBounds(int pageIndex) =>
        new(0, _tops[pageIndex], _widths[pageIndex], _heights[pageIndex]);

    /// <summary>
    /// Pagina que contem a coordenada vertical <paramref name="y"/>.
    /// Fora do conteudo devolve a primeira ou a ultima pagina.
    /// </summary>
    public int GetPageAt(double y)
    {
        if (_tops.Length == 0)
        {
            return -1;
        }

        if (y <= 0)
        {
            return 0;
        }

        // Maior topo <= y.
        var lo = 0;
        var hi = _tops.Length - 1;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo + 1) / 2);
            if (_tops[mid] <= y)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return SpreadStart(lo);
    }

    /// <summary>
    /// Intervalo de paginas que tocam a janela visivel, mais uma margem de
    /// <paramref name="marginPages"/> paginas de cada lado (pre-render).
    /// </summary>
    public PageRange GetVisibleRange(double viewportTop, double viewportHeight, int marginPages = 2)
    {
        if (_tops.Length == 0 || viewportHeight <= 0)
        {
            return PageRange.Empty;
        }

        var first = GetPageAt(viewportTop);
        var last = GetPageAt(viewportTop + viewportHeight);
        if (last < 0)
        {
            last = _tops.Length - 1;
        }

        var margin = Math.Max(0, marginPages);
        var start = Math.Max(0, first - margin);
        var end = Math.Min(_tops.Length - 1, SpreadEnd(last) + margin);

        return new PageRange(SpreadStart(start), SpreadEnd(end));
    }

    /// <summary>
    /// Pagina cujo centro esta mais perto do centro da janela visivel.
    /// Usada como "pagina atual" pela S05.
    /// </summary>
    public int GetPageAtViewportCenter(double viewportTop, double viewportHeight)
    {
        if (_tops.Length == 0)
        {
            return -1;
        }

        var center = viewportTop + (viewportHeight / 2.0);
        var index = GetPageAt(center);

        // Se o centro cai na margem entre duas paginas, fica com a que ocupa
        // mais da janela — evita "pular" ao rolar devagar.
        var next = SpreadEnd(index) + 1;
        var rowBottom = _tops[index] + Math.Max(_heights[index], _heights[next - 1]);
        if (next < _tops.Length && center > rowBottom)
        {
            var distanceToNext = _tops[next] - center;
            var distanceToCurrent = center - rowBottom;
            if (distanceToNext < distanceToCurrent)
            {
                return next;
            }
        }

        return index;
    }
}
