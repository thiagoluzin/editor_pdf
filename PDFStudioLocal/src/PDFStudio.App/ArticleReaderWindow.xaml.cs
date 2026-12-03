using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using PDFStudio.Analysis;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class ArticleReaderWindow : Window
{
    private readonly string _source;
    private readonly CancellationTokenSource _cancel = new();
    private int _index;
    private Task _work = Task.CompletedTask;
    private bool _closing;
    internal int? SelectedPage { get; private set; }
    private PdfArticle? Article => Articles.SelectedItem as PdfArticle;

    internal ArticleReaderWindow(string source, IReadOnlyList<PdfArticle> articles)
    {
        InitializeComponent();
        _source = source;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        Articles.ItemsSource = articles;
        Status.Text = "O documento não contém artigos com trechos de leitura.";
        UpdateButtons(false);
        Loaded += (_, _) => Articles.SelectedIndex = articles.Count > 0 ? 0 : -1;
        Closing += WaitForPreview;
        Closed += (_, _) => _cancel.Dispose();
    }

    private void UpdateButtons(bool ready)
    {
        Previous.IsEnabled = ready && _index > 0;
        Next.IsEnabled = ready && _index + 1 < Article?.Passages.Count;
        GoToPage.IsEnabled = ready && Preview.Source != null;
    }

    private void SelectArticle(object sender, SelectionChangedEventArgs e) { _index = 0; _work = ShowPassage(); }
    private void GoBack(object sender, RoutedEventArgs e) { _index--; _work = ShowPassage(); }
    private void GoNext(object sender, RoutedEventArgs e) { _index++; _work = ShowPassage(); }
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
    private void AcceptPage(object sender, RoutedEventArgs e) { SelectedPage = Article?.Passages[_index].Page; DialogResult = true; }

    private async Task ShowPassage()
    {
        if (Article is not { } article) return;
        var passage = article.Passages[_index];
        Preview.Source = null;
        UpdateButtons(false);
        Articles.IsEnabled = false;
        Status.Text = $"Trecho {_index + 1} de {article.Passages.Count} · Página {passage.Page}";
        try
        {
            var token = _cancel.Token;
            Preview.Source = await Task.Run(() =>
            {
                var bounds = PdfArticles.VisibleRegion(_source, passage);
                using var pdf = new PdfiumDocumentService().Open(_source);
                var size = pdf.GetPageSize(passage.Page - 1);
                using var bitmap = pdf.RenderPage(passage.Page - 1, Math.Min(3, 3200 / Math.Max(size.Width, size.Height)), token);
                var frame = SkiaBitmapConverter.ToBitmapSource(bitmap);
                var x = (int)Math.Floor(bounds.Left * frame.PixelWidth);
                var y = (int)Math.Floor(bounds.Top * frame.PixelHeight);
                var width = (int)Math.Ceiling(bounds.Right * frame.PixelWidth) - x;
                var height = (int)Math.Ceiling(bounds.Bottom * frame.PixelHeight) - y;
                if (width <= 0 || height <= 0) throw new System.IO.InvalidDataException("Trecho fora da área visível da página.");
                var crop = new CroppedBitmap(frame, new Int32Rect(x, y, width, height));
                crop.Freeze();
                return crop;
            }, token);
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text += $" · {ex.Message}"; }
        finally { Articles.IsEnabled = true; UpdateButtons(true); }
    }

    private async void WaitForPreview(object? sender, CancelEventArgs e)
    {
        if (_work.IsCompleted) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _cancel.Cancel();
        await _work;
        Close();
    }
}
