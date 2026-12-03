using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;
using Serilog;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Painel de miniaturas: render progressivo em background, cache em disco e
/// navegacao de duas maos (clicar rola o documento; rolar marca a miniatura).
/// </summary>
/// <remarks>
/// <para>
/// Nada e renderizado na thread de UI. As miniaturas sao pequenas (escala ~0,2),
/// entao o custo real e a quantidade: em 500 paginas, renderizar tudo de uma vez
/// travaria a janela. Por isso a fila e ordenada pela distancia ate a pagina
/// atual — quem esta na tela primeiro, o resto depois.
/// </para>
/// <para>
/// Memoria: so <see cref="MaxThumbnailsInMemory"/> miniaturas ficam decodificadas.
/// O resto existe em disco e volta a ser decodificada quando chega perto da
/// pagina atual. Manter 500 bitmaps em RAM e exatamente o que a S05 proibe.
/// </para>
/// </remarks>
public sealed class ThumbnailsViewModel : ObservableObject, IDisposable
{
    /// <summary>Largura alvo da miniatura, em DIPs.</summary>
    public const double ThumbnailWidth = 110.0;

    /// <summary>Miniaturas decodificadas ao mesmo tempo (o resto fica so em disco).</summary>
    public const int MaxThumbnailsInMemory = 120;

    /// <summary>Raio de paginas que mantemos prontas em volta da atual.</summary>
    private const int ReadyRadius = 20;

    private readonly PdfViewerViewModel _viewer;
    private readonly IPdfDocument _document;
    private readonly IPageRenderService _renderService;
    private readonly ThumbnailDiskCache _cache;
    private readonly string _contentKey;
    private readonly Dispatcher _dispatcher;

    /// <summary>S15: estado das paginas da sessao. Nulo antes da S15 existir.</summary>
    private PageSequence? _pages;
    private readonly PriorityQueue<int, int> _queue = new();
    private readonly HashSet<int> _queued = new();
    private readonly HashSet<int> _loaded = new();
    private readonly object _gate = new();

    private CancellationTokenSource _cancellation = new();
    private bool _pumpRunning;
    private bool _suppressSync;
    private bool _disposed;
    private int _selectedIndex;

    public ThumbnailsViewModel(
        PdfViewerViewModel viewer, IPdfDocument document, string contentKey, PageSequence? pages = null)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(document);

        _viewer = viewer;
        _document = document;
        _pages = pages;
        _cache = new ThumbnailDiskCache();
        _contentKey = contentKey + "-widgets-zoom";
        _dispatcher = Dispatcher.CurrentDispatcher;

        // maxInFlight 1: miniatura nao disputa fila com a pagina em foco.
        // O gate do PDFium ja serializa tudo; isso so evita enfileirar 500 de vez.
        _renderService = new PageRenderService(document, maxInFlight: 1);

        Items = new ObservableCollection<ThumbnailItemViewModel>();
        _viewer.PropertyChanged += OnViewerPropertyChanged;
    }

    public ObservableCollection<ThumbnailItemViewModel> Items { get; }

    // ==================================================================
    //  S15 — gerenciador de paginas
    // ==================================================================

    /// <summary>Falso quando o painel foi montado sem <see cref="PageSequence"/>.</summary>
    public bool HasPageManager => _pages is not null;

    /// <summary>Ha pagina selecionada (habilita o menu de contexto).</summary>
    public bool HasSelection => SelectedIds().Count > 0;
    public IReadOnlyList<int> SelectedDisplayPages()
    {
        var ids = SelectedIds().ToHashSet();
        return Items.Where(item => ids.Contains(item.Id)).Select(item => item.DisplayNumber).ToArray();
    }

    public IRelayCommand RotateClockwiseCommand => new RelayCommand(() => Rotate(1));
    public IRelayCommand RotateCounterClockwiseCommand => new RelayCommand(() => Rotate(3));
    public IRelayCommand DuplicateCommand => new RelayCommand(Duplicate);
    public IRelayCommand DeleteCommand => new RelayCommand(Delete);
    public IRelayCommand InsertBlankCommand => new RelayCommand(InsertBlank);
    public IRelayCommand MoveUpCommand => new RelayCommand(() => MoveAdjacent(-1), () => AdjacentTarget(-1) is not null);
    public IRelayCommand MoveDownCommand => new RelayCommand(() => MoveAdjacent(1), () => AdjacentTarget(1) is not null);

    private int? AdjacentTarget(int direction)
    {
        var ids = SelectedIds();
        if (_pages is null || ids.Count != 1) return null;
        var index = Items.ToList().FindIndex(item => item.Id == ids[0]);
        var target = index + direction;
        return index >= 0 && target >= 0 && target < Items.Count ? target : null;
    }

    private void MoveAdjacent(int direction)
    {
        if (AdjacentTarget(direction) is { } target) MoveSelectionTo(target);
    }

    /// <summary>Ids selecionados, na ordem em que aparecem no painel.</summary>
    private IReadOnlyList<int> SelectedIds()
    {
        var ids = Items.Where(i => i.IsSelected).Select(i => i.Id).ToList();
        return ids.Count > 0 ? ids : SelectedIndex >= 0 && SelectedIndex < Items.Count
            ? [Items[SelectedIndex].Id]
            : [];
    }

    private void Rotate(int quarters)
    {
        var ids = SelectedIds();
        if (_pages is null || ids.Count == 0)
        {
            return;
        }

        Push(new RotatePageCommand(_pages, ids, quarters));
    }

    private void Duplicate()
    {
        var ids = SelectedIds();
        if (_pages is null || ids.Count == 0)
        {
            return;
        }

        Push(new DuplicatePageCommand(_pages, ids));
    }

    private void Delete()
    {
        var ids = SelectedIds();
        if (_pages is null || ids.Count == 0)
        {
            return;
        }

        Push(new DeletePageCommand(_pages, ids));
    }

    private void InsertBlank()
    {
        var ids = SelectedIds();
        if (_pages is null)
        {
            return;
        }

        // Sem selecao, entra no fim (afterId < 0).
        Push(new InsertBlankPageCommand(_pages, ids.Count > 0 ? ids[^1] : -1));
    }

    /// <summary>
    /// Arrasta o conjunto selecionado para a posicao <paramref name="targetVisibleIndex"/>.
    /// </summary>
    /// <remarks>
    /// Um unico comando para o conjunto inteiro — e o que mantem a ordem
    /// relativa (armadilha 11) e o que faz o Ctrl+Z desfazer o arrasto de uma
    /// vez, nao pagina por pagina.
    /// </remarks>
    public void MoveSelectionTo(int targetVisibleIndex)
    {
        var ids = SelectedIds();
        if (_pages is null || ids.Count == 0)
        {
            return;
        }

        Push(new MovePageCommand(_pages, ids, targetVisibleIndex));
    }

    private void Push(ICommand command)
    {
        var stack = _viewer.Stack;
        if (stack is null)
        {
            // Sem pilha (nenhuma edicao comecou) executa direto: melhor mudar a
            // ordem sem undo do que nao mudar.
            command.Execute();
        }
        else
        {
            stack.Push(command);
        }

        RefreshPageSequence();
        OnPropertyChanged(nameof(HasSelection));
    }

    /// <summary>
    /// Reordena os itens para casar com a sequencia e atualiza numero/rotacao.
    /// </summary>
    /// <remarks>
    /// Nenhum item e recriado: o bitmap decodificado e o que custa caro, e
    /// trocar a instancia faria o painel piscar e perder o cache de imagem.
    /// </remarks>
    private (int Id, int Rotation, bool Deleted)[]? _lastPageState;

    public void RestorePageSequence(PageSequence pages)
    {
        _pages = pages;
        _lastPageState = null;
        RefreshPageSequence();
    }

    public void RefreshPageSequence()
    {
        if (_pages is null) return;
        var current = _pages.All.Select(p => (p.Id, p.RotationDelta, p.IsDeleted)).ToArray();
        if (_lastPageState is not null && current.SequenceEqual(_lastPageState)) return;
        int oldIndex = SelectedIndex;
        var selected = oldIndex >= 0 && oldIndex < Items.Count ? Items[oldIndex] : null;
        bool wasSyncing = _suppressSync;
        _suppressSync = true;
        try
        {
            SyncFromSequence(_pages);
            if (selected is not null)
            {
                int next = Items.IndexOf(selected);
                if (next < 0) next = Math.Min(oldIndex, Items.Count - 1);
                SelectedIndex = next;
                if (next >= 0 && Items[next].PageIndex >= 0 && Items[next].PageIndex != _viewer.CurrentPage - 1)
                    _viewer.ScrollToPage(Items[next].PageIndex);
            }
            MarkCurrent(_viewer.CurrentPage - 1);
        }
        finally { _suppressSync = wasSyncing; }
    }

    private void SyncFromSequence(PageSequence pages)
    {
        var byId = Items.ToDictionary(i => i.Id);
        _lastPageState = pages.All.Select(p => (p.Id, p.RotationDelta, p.IsDeleted)).ToArray();
        var visible = pages.Visible;
        for (var position = 0; position < visible.Count; position++)
        {
            var entry = visible[position];

            if (!byId.TryGetValue(entry.Id, out var item))
            {
                // Duplicata ou pagina em branco: entra na posicao certa e cai na
                // fila de render como qualquer outra (a branco nao tem bitmap).
                item = NewItem(entry);
                Items.Insert(Math.Min(position, Items.Count), item);
                byId[entry.Id] = item;
            }

            item.DisplayNumber = position + 1;
            item.Rotation = entry.RotationDelta * 90;
            var at = Items.IndexOf(item);
            if (at != position)
            {
                Items.Move(at, position);
            }
        }

        // Excluidas saem da lista; duplicatas e em branco entram.
        var alive = visible.Select(e => e.Id).ToHashSet();
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!alive.Contains(Items[i].Id))
            {
                Items.RemoveAt(i);
            }
        }

        // O cache de carregadas e por INDICE. Depois de reordenar, o indice 2 e
        // outra pagina — manter a marca faria o painel exibir o bitmap errado
        // ate alguem passar por ali. Reenfileirar tudo e o preco da ordem nova.
        lock (_gate)
        {
            _loaded.Clear();
        }

        EnqueuePending();
    }

    /// <summary>Item novo (duplicata ou pagina em branco) com o tamanho da origem.</summary>
    private ThumbnailItemViewModel NewItem(PageEntry entry)
    {
        var item = new ThumbnailItemViewModel(entry.SourceIndex, entry.Id);

        var sizes = _viewer.PageSizes;
        if (entry.SourceIndex >= 0 && entry.SourceIndex < sizes.Count)
        {
            var scale = ThumbnailDiskCache.ScaleFor(sizes[entry.SourceIndex], ThumbnailWidth);
            item.Width = Math.Max(1, sizes[entry.SourceIndex].Width * scale);
            item.Height = sizes[entry.SourceIndex].Height * scale;
        }
        else
        {
            // Pagina em branco: A4, sem bitmap.
            item.Width = ThumbnailWidth;
            item.Height = ThumbnailWidth * (841.89 / 595.276);
        }

        return item;
    }

    /// <summary>Pedido para a view trazer a miniatura para dentro da area visivel.</summary>
    public event EventHandler<int>? ScrollIntoViewRequested;

    /// <summary>Indice selecionado no painel (duas maos com a pagina atual).</summary>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (!SetProperty(ref _selectedIndex, value))
            {
                return;
            }

            // Clique do usuario: leva o documento ate la. O _suppressSync evita
            // que a resposta do viewer (CurrentPageChanged) dispare outra
            // navegacao e brigue com esta.
            if (_suppressSync || value < 0 || value >= Items.Count)
            {
                return;
            }

            _suppressSync = true;
            try
            {
                if (Items[value].PageIndex >= 0)
                    _viewer.ScrollToPage(Items[value].PageIndex);
                MarkCurrent(_viewer.CurrentPage - 1);
            }
            finally
            {
                _suppressSync = false;
            }
        }
    }

    /// <summary>Monta a lista e comeca a trabalhar. Nao bloqueia a UI.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        // O viewer ja leu os tamanhos na abertura; reler 500 paginas aqui seria
        // dobrar trabalho nativo a troco de nada.
        var sizes = _viewer.PageSizes;
        if (sizes.Count == 0)
        {
            sizes = await Task.Run(() => PdfPageSizes.Read(_document, cancellationToken), cancellationToken)
                .ConfigureAwait(true);
        }

        Items.Clear();
        for (var i = 0; i < sizes.Count; i++)
        {
            var scale = ThumbnailDiskCache.ScaleFor(sizes[i], ThumbnailWidth);
            Items.Add(new ThumbnailItemViewModel(i, _pages?.All[i].Id ?? i + 1)
            {
                PageLabel = _viewer.PageLabels.GetValueOrDefault(i),
                Width = Math.Max(1, sizes[i].Width * scale),
                Height = Math.Max(1, sizes[i].Height * scale),
            });
        }

        // Ja sabemos que a pagina 0 (ou a atual) e a que interessa primeiro.
        MarkCurrent(_viewer.CurrentPage - 1);
        EnqueuePending();
    }

    private void OnViewerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfViewerViewModel.ShowComments))
        {
            foreach (var item in Items) item.Image = null;
            _loaded.Clear();
            EnqueuePending();
            return;
        }
        if (e.PropertyName != nameof(PdfViewerViewModel.CurrentPage))
        {
            return;
        }

        var sourceIndex = _viewer.CurrentPage - 1;
        MarkCurrent(sourceIndex);
        var index = _selectedIndex >= 0 && _selectedIndex < Items.Count
            && Items[_selectedIndex].PageIndex == sourceIndex
            ? _selectedIndex
            : Items.ToList().FindIndex(item => item.PageIndex == sourceIndex);

        if (_suppressSync)
        {
            return;
        }

        _selectedIndex = index;
        OnPropertyChanged(nameof(SelectedIndex));

        // Painel acompanha o documento.
        ScrollIntoViewRequested?.Invoke(this, index);

        // Reordenar a fila: o que ficou perto passa na frente.
        EnqueuePending();
        EnsureNearbyLoaded();
    }

    private void MarkCurrent(int index)
    {
        var selected = _selectedIndex >= 0 && _selectedIndex < Items.Count
            && Items[_selectedIndex].PageIndex == index
            ? _selectedIndex : Items.ToList().FindIndex(item => item.PageIndex == index);
        for (var i = 0; i < Items.Count; i++)
        {
            Items[i].IsCurrent = i == selected;
        }
    }

    // --------------------------------------------------------------- fila ----

    internal void PrioritizePage(int index)
    {
        if ((uint)index >= Items.Count || Items[index].Image is not null) return;
        EnqueuePending(index);
    }

    private void EnqueuePending(int? priority = null)
    {
        var current = priority ?? _viewer.CurrentPage - 1;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _queue.Clear();
            _queued.Clear();

            for (var i = 0; i < Items.Count; i++)
            {
                if (_loaded.Contains(i))
                {
                    continue;
                }

                _queued.Add(i);
                _queue.Enqueue(i, Math.Abs(i - current));
            }
        }

        StartPump();
    }

    private void StartPump()
    {
        lock (_gate)
        {
            if (_pumpRunning || _disposed || _queue.Count == 0)
            {
                return;
            }

            _pumpRunning = true;
        }

        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        var token = _cancellation.Token;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();

                int index;
                lock (_gate)
                {
                    if (_disposed || !_queue.TryDequeue(out index, out _))
                    {
                        return;
                    }

                    _queued.Remove(index);
                }

                await RenderOneAsync(index, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Caminho normal ao trocar de documento.
        }
        finally
        {
            lock (_gate)
            {
                _pumpRunning = false;
            }
            StartPump();
        }
    }

    private async Task RenderOneAsync(int index, CancellationToken token)
    {
        try
        {
            // 1) Ja temos em disco? Nem toca no PDFium.
            var (item, showComments) = await _dispatcher.InvokeAsync(() =>
                (!_disposed && index < Items.Count ? Items[index] : null, _viewer.ShowComments));
            if (item is null) return;
            var sourceIndex = item.PageIndex;
            if (sourceIndex < 0)
            {
                await PublishAsync(item, null, showComments).ConfigureAwait(false);
                return;
            }
            var png = showComments ? _cache.TryGet(_contentKey, sourceIndex) : null;
            if (png is null)
            {
                var size = await Task.Run(() => _document.GetPageSize(sourceIndex), token).ConfigureAwait(false);
                double scale = Math.Min(2.0, Math.Min(250 / Math.Max(1, size.Width), 320 / Math.Max(1, size.Height)));

                using var bitmap = showComments
                    ? await _renderService.RenderAsync(sourceIndex, scale, token).ConfigureAwait(false)
                    : await Task.Run(() => _document.RenderForDisplay(sourceIndex, scale, null, false, false, token), token).ConfigureAwait(false);

                if (showComments) _cache.TryPut(_contentKey, sourceIndex, bitmap);

                await PublishAsync(item, Freeze(SkiaBitmapConverter.ToBitmapSource(bitmap)), showComments)
                    .ConfigureAwait(false);
                return;
            }

            var decoded = Decode(png);
            if (decoded is not null)
            {
                await PublishAsync(item, decoded, showComments).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Documento trocado: nada a fazer.
        }
        catch (PdfException ex)
        {
            Log.Warning(ex, "Falha ao gerar a miniatura da pagina {Pagina}.", index + 1);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Erro inesperado na miniatura da pagina {Pagina}.", index + 1);
        }
    }

    private async Task PublishAsync(ThumbnailItemViewModel item, BitmapSource? image, bool showComments)
    {
        await _dispatcher.InvokeAsync(() =>
        {
            var index = Items.IndexOf(item);
            if (_disposed || index < 0 || _viewer.ShowComments != showComments)
            {
                return;
            }

            item.Image = image;
            _loaded.Add(index);
            TrimMemory();
        }, DispatcherPriority.Background);
    }

    private static BitmapSource Freeze(BitmapSource source)
    {
        if (source.CanFreeze)
        {
            source.Freeze();
        }

        return source;
    }

    private static BitmapSource? Decode(byte[] png)
    {
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or System.Windows.Markup.XamlParseException)
        {
            // Miniatura corrompida: trata como ausente e deixa re-renderizar.
            Log.Warning(ex, "Miniatura em disco ilegivel; sera gerada novamente.");
            return null;
        }
    }

    /// <summary>
    /// Garante que as paginas ao redor da atual estejam na memoria.
    /// Voltar a uma miniatura liberada tem que ser instantaneo (vem do disco).
    /// </summary>
    private void EnsureNearbyLoaded()
    {
        if (!_viewer.ShowComments) return;
        var current = _viewer.CurrentPage - 1;
        var from = Math.Max(0, current - ReadyRadius);
        var to = Math.Min(Items.Count - 1, current + ReadyRadius);

        for (var i = from; i <= to; i++)
        {
            if (_loaded.Contains(i) || Items[i].Image is not null)
            {
                continue;
            }

            if (Items[i].PageIndex < 0) continue;
            var png = _cache.TryGet(_contentKey, Items[i].PageIndex);
            if (png is null)
            {
                continue;
            }

            var decoded = Decode(png);
            if (decoded is null)
            {
                continue;
            }

            Items[i].Image = decoded;
            _loaded.Add(i);
        }

        TrimMemory();
    }

    /// <summary>
    /// Libera as miniaturas mais distantes da pagina atual quando passamos do
    /// limite. Elas continuam em disco.
    /// </summary>
    private void TrimMemory()
    {
        if (_loaded.Count <= MaxThumbnailsInMemory)
        {
            return;
        }

        var current = _viewer.CurrentPage - 1;
        var farthest = _loaded
            .OrderByDescending(index => Math.Abs(index - current))
            .Take(_loaded.Count - MaxThumbnailsInMemory)
            .ToList();

        foreach (var index in farthest)
        {
            if (index < Items.Count)
            {
                Items[index].Image = null;
            }

            _loaded.Remove(index);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewer.PropertyChanged -= OnViewerPropertyChanged;
        _cancellation.Cancel();
        _cancellation.Dispose();

        lock (_gate)
        {
            _queue.Clear();
            _queued.Clear();
        }

        foreach (var item in Items)
        {
            item.Image = null;
        }

        // Fecha o pacote de miniaturas em disco.
        _cache.Dispose();
    }
}
