using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class ArrangeObjectsWindow : Window
{
    private readonly PdfViewerViewModel _viewer;
    private readonly Dictionary<PageLayoutItem, Rectangle> _outlines = [];

    internal ArrangeObjectsWindow(PdfViewerViewModel viewer, System.Windows.Media.Imaging.BitmapSource? preview = null,
        IReadOnlySet<string>? selected = null)
    {
        InitializeComponent();
        _viewer = viewer;
        Width = Math.Min(880, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(610, SystemParameters.WorkArea.Height * .90);
        var page = viewer.GetPageModel(viewer.CurrentPage - 1);
        if (page is null) { Status.Text = "Aguarde a análise da página."; ApplyButton.IsEnabled = false; return; }
        Title += $" · Página {page.PageIndex + 1}";
        PageSurface.Width = page.WidthPt;
        PageSurface.Height = page.HeightPt;
        if ((preview ?? viewer.Pages[page.PageIndex].Image) is { } bitmap)
            PageSurface.Background = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
        var items = viewer.MovablePageObjects(page);
        foreach (var item in items)
        {
            var b = item.Bounds;
            var r = new Rectangle { Width = Math.Max(b.Width, 2), Height = Math.Max(b.Height, 2), StrokeThickness = 1,
                Stroke = Brushes.SteelBlue, Fill = Brushes.Transparent, ToolTip = item.Label, Cursor = Cursors.Hand };
            Canvas.SetLeft(r, b.Left); Canvas.SetTop(r, page.HeightPt - b.Top);
            r.MouseLeftButtonDown += (_, e) =>
            {
                if (Objects.SelectedItems.Contains(item)) Objects.SelectedItems.Remove(item);
                else { Objects.SelectedItems.Add(item); Objects.ScrollIntoView(item); }
                e.Handled = true;
            };
            PageSurface.Children.Add(r);
            _outlines.Add(item, r);
        }
        Objects.ItemsSource = items;
        if (selected is not null)
            foreach (var item in items.Where(item => selected.Contains(item.Id))) Objects.SelectedItems.Add(item);
        Operation.SelectedItem = items.Count == 1 || Objects.SelectedItems.Count == 1 ? MoveOperation : Operation.Items[0];
        if (items.Count == 0) Status.Text = "Esta página não contém objetos móveis.";
    }

    private ObjectArrangement Mode => Enum.Parse<ObjectArrangement>((string)((ComboBoxItem)Operation.SelectedItem).Tag);
    private bool Moving => Operation.SelectedItem == MoveOperation;
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshSelection();
    private void MoveChanged(object sender, TextChangedEventArgs e) => RefreshSelection();

    private void RefreshSelection()
    {
        if (Objects is null || Operation?.SelectedItem is null) return;
        var selected = Objects.SelectedItems.Cast<PageLayoutItem>().ToHashSet();
        MoveFields.Visibility = Moving ? Visibility.Visible : Visibility.Collapsed;
        ModelPoint offset = default;
        string? warning = Moving ? ReadMove(selected, out offset) : null;
        foreach (var (item, rect) in _outlines)
        {
            bool active = selected.Contains(item);
            rect.Stroke = active ? Brushes.DarkOrange : Brushes.SteelBlue;
            rect.StrokeThickness = active ? 2.5 : 1;
            rect.RenderTransform = active && Moving && warning is null ? new TranslateTransform(offset.X, -offset.Y) : Transform.Identity;
        }
        ApplyButton.IsEnabled = Moving ? selected.Count > 0 && offset != default && warning is null :
            selected.Count >= (Mode is ObjectArrangement.HorizontalSpacing or ObjectArrangement.VerticalSpacing ? 3 : 2);
        Status.Text = warning ?? (selected.Count == 1 ? "Um objeto selecionado." : $"{selected.Count} objetos selecionados.");
    }

    private string? ReadMove(IEnumerable<PageLayoutItem> items, out ModelPoint offset)
    {
        static bool Number(string text, out double n) =>
            (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out n) ||
             double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out n)) && double.IsFinite(n);
        offset = default;
        if (!Number(MoveRight.Text, out double right) || !Number(MoveDown.Text, out double down))
            return "Informe as duas distâncias em pontos.";
        foreach (var item in items)
        {
            var b = item.Bounds;
            if (b.Left + right < Math.Min(0, b.Left) || b.Right + right > Math.Max(PageSurface.Width, b.Right) ||
                b.Bottom - down < Math.Min(0, b.Bottom) || b.Top - down > Math.Max(PageSurface.Height, b.Top))
                return "O deslocamento ultrapassa a página.";
        }
        offset = new(right, -down);
        return null;
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        try
        {
            var items = Objects.SelectedItems.Cast<PageLayoutItem>().ToArray();
            ModelPoint offset = default;
            if (Moving && ReadMove(items, out offset) is { } warning) { Status.Text = warning; return; }
            var change = Moving ? new ArrangePageObjectsCommand(items, offset) : new ArrangePageObjectsCommand(items, Mode);
            if (change.HasChanges) _viewer.Stack!.Push(change);
            DialogResult = true;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
