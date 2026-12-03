using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Core.Editing;
using Serilog;

namespace PDFStudio.UI.Viewing;

public sealed record PageFilesDroppedEventArgs(IReadOnlyList<string> Paths, int Page, bool Before);
public sealed record DocumentPagesDroppedEventArgs(ThumbnailsPanel Source, IReadOnlyList<int> Pages, int Page, bool Before);

public sealed class ThumbnailSelectionList : ListBox
{
    internal void SelectPages(IReadOnlyList<ThumbnailItemViewModel> items) => SetSelectedItems(items);

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        foreach (var item in e.RemovedItems.OfType<ThumbnailItemViewModel>()) item.IsSelected = false;
        foreach (var item in e.AddedItems.OfType<ThumbnailItemViewModel>()) item.IsSelected = true;
    }
}

/// <summary>
/// Painel lateral de miniaturas. So faz a ponte com a view: nada de regra
/// de negocio (o trabalho esta em <see cref="ThumbnailsViewModel"/>).
/// </summary>
/// <remarks>
/// <b>S15.</b> Este arquivo cuida <b>apenas</b> do gesto: onde o mouse apertou,
/// sobre qual item o cursor esta e quando o arrasto comeca. A decisao de para
/// onde a pagina vai e do <see cref="ThumbnailsViewModel.MoveSelectionTo"/>.
/// </remarks>
public partial class ThumbnailsPanel : UserControl
{
    private void OnPageMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Command is IRelayCommand command) command.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Formato do payload do arrasto. E um formato proprio (e nao
    /// <c>DataFormats.FileDrop</c>) por dois motivos: deixa claro que o arrasto
    /// e interno ao painel, e impede que soltar um arquivo de fora caia aqui
    /// como se fosse reordenacao.
    /// </summary>
    private const string PageDragFormat = "PDFStudio.Thumbnails.PageIds";

    /// <summary>
    /// Distancia minima para o gesto virar arrasto. Sem ela, um clique que
    /// treme dois pixels iniciaria um drag e comeria o clique.
    /// </summary>
    private const double DragThreshold = 4.0;

    private Point? _dragOrigin;
    private bool _dragging;
    private string _documentDragId = Guid.NewGuid().ToString("N");
    private static (ThumbnailsPanel Source, ThumbnailsViewModel Document, IReadOnlyList<int> Pages)? _pagesInTransit;

    public ThumbnailsPanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private ThumbnailsViewModel? ViewModel => DataContext as ThumbnailsViewModel;
    public static readonly DependencyProperty IsGridProperty = DependencyProperty.Register(nameof(IsGrid), typeof(bool), typeof(ThumbnailsPanel));
    public bool IsGrid { get => (bool)GetValue(IsGridProperty); set => SetValue(IsGridProperty, value); }
    public static readonly DependencyProperty GridScaleProperty = DependencyProperty.RegisterAttached(nameof(GridScale), typeof(double), typeof(ThumbnailsPanel),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure),
        value => value is double scale && scale is >= 0.5 and <= 2.0);
    public double GridScale { get => (double)GetValue(GridScaleProperty); set => SetValue(GridScaleProperty, value); }
    public void SelectPages(IReadOnlyList<ThumbnailItemViewModel> items) => ThumbList.SelectPages(items);
    public event EventHandler<PageFilesDroppedEventArgs>? PageFilesDropped;
    public event EventHandler<DocumentPagesDroppedEventArgs>? DocumentPagesDropped;
    public event EventHandler<IReadOnlyList<int>>? PrintPagesRequested;
    private void PrintSelectedPages(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedDisplayPages() is { Count: > 0 } pages) PrintPagesRequested?.Invoke(this, pages);
    }

    private (int Page, bool Before)? InsertionAt(Point point)
    {
        if (ViewModel is not { HasPageManager: true } vm || vm.Items.Count == 0 ||
            !new Rect(ThumbList.RenderSize).Contains(point)) return null;
        var hit = Ancestor(VisualTreeHelper.HitTest(ThumbList, point)?.VisualHit);
        int page = hit is null ? vm.Items.Count : ThumbList.ItemContainerGenerator.IndexFromContainer(hit) + 1;
        var local = hit is null ? default : ThumbList.TranslatePoint(point, hit);
        bool before = hit is not null && (IsGrid ? local.X <= hit.ActualWidth / 2 : local.Y <= hit.ActualHeight / 2);
        return page > 0 ? (page, before) : null;
    }

    internal bool TryDropFiles(IDataObject data, Point point, bool apply)
    {
        if (PageFilesDropped is null || !data.GetDataPresent(DataFormats.FileDrop, false) ||
            InsertionAt(point) is not { } at) return false;
        if (apply)
        {
            if (data.GetData(DataFormats.FileDrop, false) is not string[] { Length: > 0 } paths) return false;
            PageFilesDropped.Invoke(this, new PageFilesDroppedEventArgs(paths, at.Page, at.Before));
        }
        return true;
    }

    internal bool TryDropDocumentPages(IDataObject data, Point point, bool apply)
    {
        if (DocumentPagesDropped is null || _pagesInTransit is not { } drag || drag.Document == ViewModel ||
            drag.Source.ViewModel != drag.Document || !data.GetDataPresent(PageDragFormat, false) ||
            !Equals(data.GetData(PageDragFormat, false), drag.Source._documentDragId) || InsertionAt(point) is not { } at) return false;
        if (apply) DocumentPagesDropped(this, new(drag.Source, drag.Pages, at.Page, at.Before));
        return true;
    }

    internal void DragSelectedPages(Action<IDataObject> drag)
    {
        if (_pagesInTransit != null || ViewModel is not { } document || document.SelectedDisplayPages() is not { Count: > 0 } pages) return;
        _pagesInTransit = (this, document, pages);
        try { drag(new DataObject(PageDragFormat, _documentDragId)); }
        finally { _pagesInTransit = null; }
    }

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        _documentDragId = Guid.NewGuid().ToString("N");
        _dragOrigin = null;
        if (e.OldValue is ThumbnailsViewModel previous)
        {
            previous.ScrollIntoViewRequested -= OnScrollIntoViewRequested;
        }

        if (e.NewValue is ThumbnailsViewModel current)
        {
            current.ScrollIntoViewRequested += OnScrollIntoViewRequested;
        }
    }

    private void OnScrollIntoViewRequested(object? sender, int pageIndex)
    {
        if (ViewModel is null || pageIndex < 0 || pageIndex >= ViewModel.Items.Count)
        {
            return;
        }

        ThumbList.ScrollIntoView(ViewModel.Items[pageIndex]);
    }

    // ==================================================================
    //  S15 — arrastar para reordenar
    // ==================================================================

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = null;

        if (ViewModel is null || !ViewModel.HasPageManager)
        {
            return;
        }

        var item = ItemUnder(e);
        if (item is null)
        {
            return;
        }

        // Com varias paginas selecionadas, o ListBox reduziria a selecao ao
        // item clicado. Marcar o evento como tratado protege o conjunto para
        // que o arrasto mova tudo — e nao so a pagina agarrada (armadilha 11).
        if (Keyboard.Modifiers == ModifierKeys.None && item.IsSelected && ViewModel.Items.Count(i => i.IsSelected) > 1)
        {
            e.Handled = true;
        }

        _dragOrigin = e.GetPosition(ThumbList);
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragOrigin is not { } origin || _dragging)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed || ViewModel is null || !ViewModel.HasPageManager)
        {
            _dragOrigin = null;
            return;
        }

        var at = e.GetPosition(ThumbList);
        if (Math.Abs(at.X - origin.X) < DragThreshold && Math.Abs(at.Y - origin.Y) < DragThreshold)
        {
            return;
        }

        // Nada a arrastar: sem selecao o gesto e so um clique que escorregou.
        if (ViewModel.Items.All(i => !i.IsSelected) && ViewModel.SelectedIndex < 0)
        {
            _dragOrigin = null;
            return;
        }

        _dragging = true;
        try
        {
            // DoDragDrop bloqueia ate o drop (ou o cancelamento). Por isso o
            // _dragging existe: o PreviewMouseMove continua chegando.
            DragSelectedPages(data => DragDrop.DoDragDrop(ThumbList, data, DragDropEffects.Move | DragDropEffects.Copy));
        }
        catch (COMException ex)
        {
            // Drag cancelado pelo sistema (Esc, outra janela, perda de foco).
            Log.Debug(ex, "Arrasto de pagina cancelado.");
        }
        finally
        {
            _dragging = false;
            _dragOrigin = null;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var point = e.GetPosition(ThumbList);
        if (TryDropDocumentPages(e.Data, point, false) || TryDropFiles(e.Data, point, false))
        {
            e.Effects = e.AllowedEffects & DragDropEffects.Copy;
            e.Handled = true;
            return;
        }
        if (!Equals(e.Data.GetData(PageDragFormat, false), _documentDragId))
        {
            // Nao e reordenacao: deixa o efeito como "nenhum" e segue a vida.
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var point = e.GetPosition(ThumbList);
        if (e.AllowedEffects.HasFlag(DragDropEffects.Copy) && (TryDropDocumentPages(e.Data, point, true) || TryDropFiles(e.Data, point, true)))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }
        _dragOrigin = null;

        if (ViewModel is null || !ViewModel.HasPageManager || !Equals(e.Data.GetData(PageDragFormat, false), _documentDragId))
        {
            return;
        }

        var target = DropIndex(e);
        if (target is null)
        {
            return;
        }

        ViewModel.MoveSelectionTo(target.Value);
        e.Handled = true;
    }

    /// <summary>
    /// Posicao final (na ordem visivel, ja sem as paginas arrastadas) onde o
    /// primeiro item do conjunto tem de entrar. <c>null</c> = nada a fazer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Metade de cima: entra <b>antes</b> do item sob o cursor. Metade de baixo:
    /// <b>depois</b>. E a convencao de toda lista que reordena por arrasto.
    /// </para>
    /// <para>
    /// O desconto no fim e o que faz a conta fechar: o <c>Move</c> retira as
    /// paginas antes de inserir, entao o indice do alvo encolhe por uma unidade
    /// para cada pagina arrastada que estava <b>antes</b> dele.
    /// </para>
    /// </remarks>
    private int? DropIndex(DragEventArgs e)
    {
        var item = ItemUnder(e);
        if (item is null)
        {
            return null;
        }

        var index = ThumbList.ItemContainerGenerator.IndexFromContainer(item);
        if (index < 0 || ViewModel is null)
        {
            return null;
        }

        // Soltar o conjunto sobre ele mesmo nao move nada.
        if (item.IsSelected)
        {
            return null;
        }

        var bounds = item.TransformToVisual(ThumbList).TransformBounds(
            new Rect(0, 0, item.ActualWidth, item.ActualHeight));
        var point = e.GetPosition(ThumbList);
        var after = IsGrid ? point.X > bounds.Left + bounds.Width / 2 : point.Y > bounds.Top + bounds.Height / 2;

        var flags = ViewModel.Items.Select(i => i.IsSelected).ToList();
        return PageDropTarget.Compute(index, after, flags, ViewModel.Items.Count);
    }

    /// <summary>
    /// <c>ListBoxItem</c> sob o cursor, subindo na arvore visual a partir do
    /// elemento atingido.
    /// </summary>
    /// <remarks>
    /// Nao da para usar <c>SelectedItem</c>: o ponto que interessa e o destino
    /// do drop, que e justamente o item que <b>nao</b> esta selecionado.
    /// Com virtualizacao, so os containers realizados existem — e o hit test
    /// nunca cai num item fora da tela.
    /// </remarks>
    private ListBoxItem? ItemUnder(MouseEventArgs e)
    {
        var hit = VisualTreeHelper.HitTest(ThumbList, e.GetPosition(ThumbList))?.VisualHit;
        return Ancestor(hit);
    }

    private ListBoxItem? ItemUnder(DragEventArgs e)
    {
        var hit = VisualTreeHelper.HitTest(ThumbList, e.GetPosition(ThumbList))?.VisualHit;
        return Ancestor(hit);
    }

    private static ListBoxItem? Ancestor(DependencyObject? node)
    {
        while (node is not null && node is not ListBoxItem)
        {
            node = VisualTreeHelper.GetParent(node);
        }

        return node as ListBoxItem;
    }
}
