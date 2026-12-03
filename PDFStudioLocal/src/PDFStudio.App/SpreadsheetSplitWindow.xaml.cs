using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

internal partial class SpreadsheetSplitWindow : Window
{
    private readonly IPdfDocument _document;
    private readonly ScrollViewer[] _views = new ScrollViewer[4];
    private readonly Image[] _pages = new Image[4];
    private static readonly int[] Percentages = [50, 75, 100, 125, 150, 200, 300, 400];
    private bool _started, _closed, _sync, _initial = true;
    private int _page, _generation;
    internal Task Completion { get; private set; } = Task.CompletedTask;

    internal SpreadsheetSplitWindow(IPdfDocument document, int page)
    {
        _document = document;
        _page = Math.Clamp(page, 1, document.PageCount);
        InitializeComponent();
        Width = Math.Min(1150, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(850, SystemParameters.WorkArea.Height * .94);
        string[] names = ["Superior esquerdo", "Superior direito", "Inferior esquerdo", "Inferior direito"];
        for (int i = 0; i < _views.Length; i++)
        {
            var image = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            var view = new ScrollViewer { Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible, CanContentScroll = false, Focusable = true };
            _pages[i] = image;
            _views[i] = view;
            AutomationProperties.SetName(view, names[i]);
            Grid.SetRow(view, i / 2 * 2);
            Grid.SetColumn(view, i % 2 * 2);
            view.ScrollChanged += Synchronize;
            Panes.Children.Add(view);
        }
        Zoom.ItemsSource = Percentages.Select(n => $"{n}%");
        Zoom.SelectedIndex = 2;
        Loaded += (_, _) => { _started = true; Refresh(); };
        Closed += (_, _) => { _closed = true; _generation++; };
    }

    private void PreviousPage(object sender, RoutedEventArgs e) { if (_page > 1) { _page--; Refresh(); } }
    private void NextPage(object sender, RoutedEventArgs e) { if (_page < _document.PageCount) { _page++; Refresh(); } }
    private void ChangeZoom(object sender, SelectionChangedEventArgs e) => Refresh();
    private void CloseView(object sender, RoutedEventArgs e) => Close();

    private void Refresh()
    {
        if (!_started || _closed) return;
        _generation++;
        Previous.IsEnabled = _page > 1;
        Next.IsEnabled = _page < _document.PageCount;
        Position.Text = $"Página {_page} de {_document.PageCount}";
        if (Completion.IsCompleted) Completion = RenderAsync();
    }

    private async Task RenderAsync()
    {
        await Task.Yield();
        while (!_closed)
        {
            int generation = _generation, page = _page;
            double zoom = Percentages[Zoom.SelectedIndex] / 100.0 * 96 / 72;
            try
            {
                var size = _document.GetPageSize(page - 1);
                double scale = Math.Min(zoom, Math.Min(8192 / Math.Max(size.Width, size.Height), Math.Sqrt(16000000.0 / (size.Width * size.Height))));
                BitmapSource pixels = await Task.Run(() =>
                {
                    using var bitmap = _document.RenderPage(page - 1, scale);
                    return SkiaBitmapConverter.ToBitmapSource(bitmap, 72 * scale, 72 * scale);
                });
                if (_closed || generation != _generation) continue;
                foreach (var image in _pages) { image.Width = size.Width * zoom; image.Height = size.Height * zoom; image.Source = pixels; }
                Panes.UpdateLayout();
                if (_initial)
                {
                    _initial = false;
                    foreach (int index in new[] { 1, 3 }) _views[index].ScrollToHorizontalOffset(_views[0].ViewportWidth);
                    foreach (int index in new[] { 2, 3 }) _views[index].ScrollToVerticalOffset(_views[0].ViewportHeight);
                }
                Status.Text = "";
            }
            catch (Exception ex) { if (!_closed && generation == _generation) Status.Text = ex.Message; }
            if (generation == _generation) return;
        }
    }

    private void Synchronize(object sender, ScrollChangedEventArgs e)
    {
        if (_sync || _closed || e.OriginalSource != sender || sender is not ScrollViewer view) return;
        int index = Array.IndexOf(_views, view);
        _sync = true;
        try
        {
            var sameColumn = _views[index ^ 2];
            var sameRow = _views[index ^ 1];
            if (e.HorizontalChange != 0 && Math.Abs(sameColumn.HorizontalOffset - view.HorizontalOffset) > .01)
                sameColumn.ScrollToHorizontalOffset(view.HorizontalOffset);
            if (e.VerticalChange != 0 && Math.Abs(sameRow.VerticalOffset - view.VerticalOffset) > .01)
                sameRow.ScrollToVerticalOffset(view.VerticalOffset);
        }
        finally { _sync = false; }
    }
}
