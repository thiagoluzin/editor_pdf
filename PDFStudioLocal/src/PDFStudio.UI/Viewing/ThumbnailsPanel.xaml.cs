using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.Core.Editing;
using Serilog;

namespace PDFStudio.UI.Viewing;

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

    public ThumbnailsPanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private ThumbnailsViewModel? ViewModel => DataContext as ThumbnailsViewModel;

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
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
        if (item.IsSelected && ViewModel.Items.Count(i => i.IsSelected) > 1)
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
            DragDrop.DoDragDrop(ThumbList, new DataObject(PageDragFormat, "pages"), DragDropEffects.Move);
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
        if (!e.Data.GetDataPresent(PageDragFormat))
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
        _dragOrigin = null;

        if (ViewModel is null || !ViewModel.HasPageManager || !e.Data.GetDataPresent(PageDragFormat))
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
        var after = e.GetPosition(ThumbList).Y > bounds.Top + (bounds.Height / 2.0);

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
