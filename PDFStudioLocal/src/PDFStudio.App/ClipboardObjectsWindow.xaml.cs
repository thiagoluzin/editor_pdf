using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.App;

public partial class ClipboardObjectsWindow : Window
{
    private readonly PageModel _page;
    private readonly IReadOnlyList<PdfPageObjectRef> _items;
    private readonly ModelBounds? _copied;
    private readonly ImageSource? _thumbnail;
    internal MainViewModel.ObjectSelection? Selection { get; private set; }
    internal MainViewModel.ObjectPlacement? Placement { get; private set; }
    internal ClipboardObjectsWindow(MainViewModel.ObjectPagePreview preview, IReadOnlyList<PdfPageObjectRef> items, ModelBounds? copied, ImageSource? thumbnail = null)
    {
        var page = preview.Geometry;
        (_page, _items, _copied) = (page, items, copied);
        _thumbnail = thumbnail;
        InitializeComponent();
        Width = Math.Min(850, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(650, SystemParameters.WorkArea.Height * .9);
        Surface.Width = page.WidthPt;
        Surface.Height = page.HeightPt;
        Surface.Background = new ImageBrush(preview.Background) { Stretch = Stretch.Fill };
        Title = (copied.HasValue ? "Colar objetos" : "Copiar ou recortar objetos") + $" · Página {page.PageIndex + 1}";
        Accept.Content = copied.HasValue ? "Colar" : "Copiar";
        if (copied.HasValue)
        {
            Instructions.Text = "Clique na página para posicionar o centro da seleção.";
            Objects.Visibility = CutButton.Visibility = Visibility.Collapsed;
            ListColumn.Width = new GridLength(0);
            SetCentre(page.WidthPt / 2,page.HeightPt / 2);
        }
        else
        {
            Instructions.Text = "Clique nos objetos que deseja copiar ou recortar. Na lista, use Ctrl ou Shift para selecionar vários.";
            Destination.Visibility = Visibility.Collapsed;
            Objects.ItemsSource = items;
            SelectionChanged();
        }
    }

    private void Outline(ModelBounds b, bool selected)
    {
        var rectangle = new Rectangle { Width = Math.Max(1,b.Width), Height = Math.Max(1,b.Height), IsHitTestVisible = false,
            Stroke = selected ? Brushes.DarkOrange : Brushes.SteelBlue, StrokeThickness = selected ? 2 : 1 };
        Canvas.SetLeft(rectangle,b.Left); Canvas.SetTop(rectangle,_page.HeightPt - b.Top);
        Surface.Children.Add(rectangle);
    }
    private void SelectItems(object sender, SelectionChangedEventArgs e) => SelectionChanged();
    private void SelectionChanged()
    {
        if (Surface is null || Accept is null || _copied.HasValue) return;
        Surface.Children.Clear();
        var chosen = Objects.SelectedItems.Cast<PdfPageObjectRef>().ToHashSet();
        foreach (var item in _items) Outline(item.Bounds, chosen.Contains(item));
        Accept.IsEnabled = CutButton.IsEnabled = chosen.Count > 0;
        Status.Text = _items.Count == 0 ? "Nenhum texto, imagem ou grupo copiável nesta página." : $"{chosen.Count} objetos selecionados.";
    }
    private void Pick(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(Surface);
        if (_copied.HasValue) { SetCentre(p.X,p.Y); return; }
        var item = _items.LastOrDefault(i => i.Bounds.Contains(p.X,_page.HeightPt - p.Y));
        if (item is null) return;
        if (Objects.SelectedItems.Contains(item)) Objects.SelectedItems.Remove(item);
        else { Objects.SelectedItems.Add(item); Objects.ScrollIntoView(item); }
    }
    private void SetCentre(double x,double y)
    {
        X.Text = x.ToString("0.###", CultureInfo.CurrentCulture);
        Y.Text = y.ToString("0.###", CultureInfo.CurrentCulture);
        DrawPlacement();
    }
    private void ShowPlacement(object sender, TextChangedEventArgs e) => DrawPlacement();
    private void ChangeFit(object sender, RoutedEventArgs e) => DrawPlacement();
    private void DrawPlacement()
    {
        if (_copied is not { } clip || Surface is null || Accept is null || X is null || Y is null) return;
        Surface.Children.Clear();
        Placement = null;
        Accept.IsEnabled = false;
        if (!double.TryParse(X.Text, NumberStyles.Float,CultureInfo.CurrentCulture,out double x) ||
            !double.TryParse(Y.Text, NumberStyles.Float,CultureInfo.CurrentCulture,out double y) ||
            !double.IsFinite(x) || !double.IsFinite(y) || x <= 0 || x >= _page.WidthPt || y <= 0 || y >= _page.HeightPt)
        { Status.Text = "Escolha um ponto dentro da página."; return; }
        double scale = Math.Min(1, Math.Min(2 * Math.Min(x,_page.WidthPt-x) / clip.Width, 2 * Math.Min(y,_page.HeightPt-y) / clip.Height));
        if (scale < .99999 && Shrink.IsChecked != true) { Status.Text = "A seleção ultrapassa a página."; return; }
        var h = scale * clip.Height;
        var w = scale * clip.Width;
        if (_thumbnail is not null)
        {
            var image = new Image { Source = _thumbnail, Width = w, Height = h, Stretch = Stretch.Fill, IsHitTestVisible = false };
            Canvas.SetLeft(image, x - w / 2);
            Canvas.SetTop(image, y - h / 2);
            Surface.Children.Add(image);
        }
        Outline(new(x - w / 2, _page.HeightPt - y - h / 2, w, h),true);
        Placement = new(new(x,_page.HeightPt - y), Shrink.IsChecked == true);
        Status.Text = $"Escala de colagem {scale:P1}";
        Accept.IsEnabled = true;
    }
    private void Cut(object sender, RoutedEventArgs e) => Finish(true);
    private void Apply(object sender, RoutedEventArgs e) => Finish(false);
    private void Finish(bool cut)
    {
        if (!_copied.HasValue) Selection = new(Objects.SelectedItems.Cast<PdfPageObjectRef>().ToArray(),cut);
        if (Placement != null || Selection?.Items.Count > 0) DialogResult = true;
    }
}
