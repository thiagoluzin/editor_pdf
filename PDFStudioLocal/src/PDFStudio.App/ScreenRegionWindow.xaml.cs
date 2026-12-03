using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using PDFStudio.Core.Pdf;
using PDFStudio.Analysis;

namespace PDFStudio.App;

public partial class ScreenRegionWindow : Window
{
    private readonly BitmapSource _screen;
    private Int32Rect _region;
    private Point? _start;
    private Int32Rect? _movingStamp;

    public ScreenRegionWindow(BitmapSource screen, bool copyFromPage = false)
    {
        InitializeComponent();
        if (copyFromPage)
        {
            Title = "Copiar área da página";
            Instructions.Text = "Arraste um retângulo sobre a parte da página que deseja copiar.";
            ResetButton.Content = "Página inteira";
            AcceptButton.Content = "Copiar imagem";
        }
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        _screen = screen;
        Preview.Source = screen;
        Surface.Width = screen.PixelWidth;
        Surface.Height = screen.PixelHeight;
        ResetSelection(this, new RoutedEventArgs());
    }

    internal Rect SelectedFraction => new(_region.X / (double)_screen.PixelWidth, _region.Y / (double)_screen.PixelHeight,
        _region.Width / (double)_screen.PixelWidth, _region.Height / (double)_screen.PixelHeight);

    internal void ConfigureStamp(BitmapSource art, string name, int rotation)
    {
        Title = name;
        Instructions.Text = "Arraste para definir o tamanho. Arraste dentro da seleção para mover o carimbo.";
        ResetButton.Content = "Limpar seleção";
        AcceptButton.Content = "Aplicar carimbo";
        StampOverlay.Source = Services.PdfPrintService.Rotate(art, rotation);
        Selection.Fill = System.Windows.Media.Brushes.Transparent;
        ResetSelection(this, new RoutedEventArgs());
    }

    private bool _pickPoint;
    internal Point? AlignmentPoint { get; private set; }
    internal void ConfigureAlignmentPoint(string title)
    {
        _pickPoint = true;
        Title = title;
        Instructions.Text = "Clique em um ponto que você reconheça nas duas versões da página.";
        ResetButton.Visibility = Visibility.Collapsed;
        AcceptButton.Content = "Confirmar ponto";
        AcceptButton.IsEnabled = false;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
            var point = AlignmentPoint ?? new Point(.5,.5);
            double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            SelectAlignmentPoint(new(point.X*_screen.PixelWidth + (e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0),
                point.Y*_screen.PixelHeight + (e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0)));
            e.Handled = true;
        };
    }

    internal void SelectAlignmentPoint(Point pixel)
    {
        var x = Math.Clamp(pixel.X,0,_screen.PixelWidth);
        var y = Math.Clamp(pixel.Y,0,_screen.PixelHeight);
        AlignmentPoint = new(x/_screen.PixelWidth,y/_screen.PixelHeight);
        Canvas.SetLeft(Selection,x-6);
        Canvas.SetTop(Selection,y-6);
        Selection.Width = Selection.Height = 12;
        Selection.Visibility = Visibility.Visible;
        AcceptButton.IsEnabled = true;
    }

    internal void ConfigurePrintSelection()
    {
        Title = "Imprimir área da página";
        Instructions.Text = "Arraste um retângulo sobre a parte da página que deseja imprimir.";
        ResetButton.Content = "Página inteira";
        AcceptButton.Content = "Escolher impressora…";
    }

    internal void ConfigureNavigationLink()
    {
        Title = "Criar link de navegação";
        Instructions.Text = "Escolha a ação e arraste um retângulo sobre a área clicável da página.";
        LinkAction.ItemsSource = new Dictionary<NamedPageAction, string> {
            [NamedPageAction.NextPage] = "Próxima página", [NamedPageAction.PrevPage] = "Página anterior",
            [NamedPageAction.FirstPage] = "Primeira página", [NamedPageAction.LastPage] = "Última página",
            [NamedPageAction.GoBack] = "Visualização anterior", [NamedPageAction.GoForward] = "Visualização seguinte"
        };
        LinkAction.SelectedIndex = 0;
        LinkAction.Visibility = Visibility.Visible;
        ResetButton.Content = "Limpar seleção";
        AcceptButton.Content = "Criar link";
        ResetSelection(this, new RoutedEventArgs());
    }

    internal ArticleLocation? ArticleDestination =>
        ArticleChoice.SelectedItem is PdfArticle article && PassageChoice.SelectedValue is int bead
            ? new(article.ThreadIndex, bead) : null;

    internal void ConfigureArticleLink(IReadOnlyList<PdfArticle> articles)
    {
        Title = "Criar link para artigo";
        Instructions.Text = "Escolha o artigo e o trecho de destino. Na página, arraste para marcar onde o leitor poderá clicar.";
        ArticleOptions.Visibility = Visibility.Visible;
        ArticleChoice.ItemsSource = articles;
        ArticleChoice.SelectedIndex = articles.Count > 0 ? 0 : -1;
        ResetButton.Content = "Limpar seleção";
        AcceptButton.Content = "Criar link";
        ResetSelection(this, new RoutedEventArgs());
    }

    private sealed record LayerOption(string Label, LayerOperation? Operation);
    private sealed class LayerRow(PdfLayerChoice layer, int number, Action changed)
    {
        public IReadOnlyList<LayerOption> Options => AllOptions;
        private static readonly LayerOption[] AllOptions = [new("Manter", null), new("Mostrar", LayerOperation.ON),
            new("Ocultar", LayerOperation.OFF), new("Alternar", LayerOperation.Toggle)];
        public string Label { get; } = $"{number}. {layer.Name}";
        public string Reference { get; } = layer.Reference;
        public LayerOption Choice
        {
            get;
            set { if (value == null || value == field) return; field = value; changed(); }
        } = AllOptions[0];
    }

    internal PdfLayerAction LayerAction => new(LayerChoices.Items.OfType<LayerRow>()
        .Where(row => row.Choice.Operation.HasValue)
        .Select(row => new LayerChange(row.Reference, row.Choice.Operation!.Value)).ToArray(),
        PreserveLayerGroups.IsChecked == true);

    internal void ConfigureLayerLink(IReadOnlyList<PdfLayerChoice> layers)
    {
        Title = "Criar link de camadas";
        Instructions.Text = "Escolha o efeito do link em cada camada e arraste sobre a área clicável da página.";
        LayerOptions.Visibility = Visibility.Visible;
        void Changed() => AcceptButton.IsEnabled = Selection.Visibility == Visibility.Visible &&
            LayerChoices.Items.OfType<LayerRow>().Any(row => row.Choice.Operation.HasValue);
        LayerChoices.ItemsSource = layers.Select((layer, i) => new LayerRow(layer, i + 1, Changed)).ToArray();
        ResetButton.Content = "Limpar seleção";
        AcceptButton.Content = "Criar link";
        ResetSelection(this, new RoutedEventArgs());
    }

    private void ChangeArticle(object sender, SelectionChangedEventArgs e)
    {
        if (ArticleChoice.SelectedItem is not PdfArticle article) return;
        PassageChoice.ItemsSource = article.Passages.Select(p => KeyValuePair.Create(p.BeadIndex, $"Trecho {p.BeadIndex + 1} · Página {p.Page}")).ToList();
        PassageChoice.SelectedIndex = 0;
    }

    internal void ConfigureEmbeddedLink(IReadOnlyList<PdfPortfolio.Member> members)
    {
        Title = "Criar link para PDF anexado";
        Instructions.Text = "Escolha o anexo, informe a página de destino e arraste para marcar a área clicável.";
        EmbeddedOptions.Visibility = Visibility.Visible;
        EmbeddedFile.ItemsSource = members;
        EmbeddedFile.SelectedIndex = 0;
        ResetButton.Content = "Limpar seleção";
        AcceptButton.Content = "Criar link";
        ResetSelection(this, new RoutedEventArgs());
    }

    private void ResetSelection(object sender, RoutedEventArgs e)
    {
        _region = new(0, 0, _screen.PixelWidth, _screen.PixelHeight);
        Selection.Visibility = Visibility.Collapsed;
        StampOverlay.Visibility = Visibility.Collapsed;
        if (StampOverlay.Source != null || LinkAction.Visibility == Visibility.Visible || ArticleOptions.Visibility == Visibility.Visible ||
            EmbeddedOptions.Visibility == Visibility.Visible || LayerOptions.Visibility == Visibility.Visible) AcceptButton.IsEnabled = false;
    }
    private void BeginSelection(object sender, MouseButtonEventArgs e)
    {
        if (_pickPoint) { SelectAlignmentPoint(e.GetPosition(Surface)); e.Handled = true; return; }
        StartDrag(e.GetPosition(Surface));
        Surface.CaptureMouse();
    }
    internal void StartDrag(Point point)
    {
        _start = point;
        _movingStamp = StampOverlay.Visibility == Visibility.Visible && new Rect(_region.X,_region.Y,_region.Width,_region.Height).Contains(point) ? _region : null;
    }
    private void MoveSelection(object sender, MouseEventArgs e)
    {
        if (_start.HasValue) DragSelection(e.GetPosition(Surface));
    }
    private void EndSelection(object sender, MouseButtonEventArgs e)
    {
        if (_start.HasValue) DragSelection(e.GetPosition(Surface));
        _start = null;
        _movingStamp = null;
        Surface.ReleaseMouseCapture();
    }
    internal void DragSelection(Point end)
    {
        if (_start is not { } start) return;
        if (_movingStamp is not { } initial) { SelectArea(start, end); return; }
        var x = Math.Clamp(initial.X + Math.Round(end.X-start.X), 0, _screen.PixelWidth-initial.Width);
        var y = Math.Clamp(initial.Y + Math.Round(end.Y-start.Y), 0, _screen.PixelHeight-initial.Height);
        SelectArea(new(x,y), new(x+initial.Width,y+initial.Height));
    }
    internal void SelectArea(Point start, Point end)
    {
        var rect = Rect.Intersect(new Rect(start, end), new Rect(0, 0, _screen.PixelWidth, _screen.PixelHeight));
        if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1) return;
        int left = (int)Math.Floor(rect.Left), top = (int)Math.Floor(rect.Top);
        _region = new(left, top, (int)Math.Ceiling(rect.Right) - left, (int)Math.Ceiling(rect.Bottom) - top);
        Canvas.SetLeft(Selection, left);
        Canvas.SetTop(Selection, top);
        Selection.Width = _region.Width;
        Selection.Height = _region.Height;
        Selection.StrokeThickness = Math.Max(2, _screen.PixelWidth / Math.Max(1, ActualWidth) * 2);
        Selection.Visibility = Visibility.Visible;
        if (StampOverlay.Source != null)
        {
            Canvas.SetLeft(StampOverlay, left);
            Canvas.SetTop(StampOverlay, top);
            StampOverlay.Width = _region.Width;
            StampOverlay.Height = _region.Height;
            StampOverlay.Visibility = Visibility.Visible;
        }
        AcceptButton.IsEnabled = (ArticleOptions.Visibility != Visibility.Visible || ArticleDestination != null) &&
            (LayerOptions.Visibility != Visibility.Visible || LayerAction.Changes.Count > 0);
    }
    private void AcceptSelection(object sender, RoutedEventArgs e)
    {
        if (EmbeddedOptions.IsVisible && (!int.TryParse(EmbeddedPage.Text, out int page) || page < 1))
        {
            Instructions.Text = "Digite um número de página a partir de 1.";
            EmbeddedPage.Focus();
            return;
        }
        DialogResult = true;
    }

    internal BitmapSource SelectedPixels()
    {
        var copy = new WriteableBitmap(new CroppedBitmap(_screen, _region));
        copy.Freeze();
        return copy;
    }

    internal string SaveCapture(DirectoryInfo folder)
    {
        var output = Path.Combine(folder.FullName, $"Captura {Guid.NewGuid():N}.png");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(_screen, _region)));
        using var stream = File.Open(output, FileMode.CreateNew, FileAccess.Write);
        png.Save(stream);
        return output;
    }
}
