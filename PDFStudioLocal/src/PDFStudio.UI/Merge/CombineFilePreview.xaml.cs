using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PDFStudio.Core.Split;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.UI.Merge;

public partial class CombineFilePreview : Window
{
    private readonly CreatePdfItemViewModel _item;
    private readonly Func<CancellationToken, Task<string>> _source;
    private int _offset;
    private int _count;
    private CancellationTokenSource? _render;
    private bool _closing;

    public CombineFilePreview(CreatePdfItemViewModel item) : this(item, _ => Task.FromResult(item.Path)) { }

    internal CombineFilePreview(CreatePdfItemViewModel item, Func<CancellationToken, Task<string>> source)
    {
        _item = item;
        _source = source;
        InitializeComponent();
        PageRange.Text = item.PageSelection;
        Title = $"Prévia — {item.FileName}";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .90);
    }

    private async void LoadPage(object sender, RoutedEventArgs e) => await ShowPageAsync();
    private async void GoBack(object sender, RoutedEventArgs e) => await StepAsync(-1);
    private async void GoForward(object sender, RoutedEventArgs e) => await StepAsync(1);
    private async void ZoomChanged(object sender, RoutedEventArgs e) => await ShowPageAsync();
    private void ClosePreview(object sender, RoutedEventArgs e) => Close();
    private async void ApplySelection(object sender, RoutedEventArgs e) => await ShowPageAsync(PageRange.Text, 0);

    private Task StepAsync(int step)
    {
        if (_render != null || _offset + step < 0 || _offset + step >= _count) return Task.CompletedTask;
        return ShowPageAsync(offset: _offset + step);
    }

    private async void PreviewKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: e.Handled = true; Close(); break;
            case Key.Enter when PageRange.IsKeyboardFocusWithin:
                e.Handled = true; await ShowPageAsync(PageRange.Text, 0); break;
            case Key.PageDown: e.Handled = true; await StepAsync(1); break;
            case Key.PageUp: e.Handled = true; await StepAsync(-1); break;
        }
    }

    private async Task ShowPageAsync(string? newSelection = null, int? offset = null)
    {
        if (_render != null || _closing) return;
        using var request = new CancellationTokenSource();
        _render = request;
        Previous.IsEnabled = Next.IsEnabled = Magnify.IsEnabled = ApplyRange.IsEnabled = PageRange.IsEnabled = false;
        Position.Text = "Carregando página…";
        try
        {
            bool enlarged = Magnify.IsChecked == true;
            var selection = newSelection ?? _item.PageSelection;
            int index = offset ?? _offset;
            int selectedPage = 0;
            int selectedCount = 0;
            var path = await _source(request.Token);
            var rendered = await Task.Run(() =>
            {
                int Choose(int total)
                {
                    selectedCount = total;
                    selectedPage = index + 1;
                    if (!string.IsNullOrWhiteSpace(selection))
                    {
                        var parsed = PageRangeParser.ParseInOrder(selection, total);
                        if (parsed.HasErrors) throw new InvalidDataException(parsed.Errors[0].Message);
                        selectedCount = parsed.Pages.Count;
                        selectedPage = parsed.Pages[index];
                    }
                    return selectedPage - 1;
                }
                using var bitmap = PdfiumDocumentService.RenderThumbnail(path, Choose, enlarged ? 2400 : 1440, false, request.Token, double.PositiveInfinity);
                return SkiaBitmapConverter.ToBitmapSource(bitmap);
            }, request.Token);
            if (_closing) return;
            _offset = index;
            _count = selectedCount;
            if (newSelection != null) _item.PageSelection = newSelection;
            PageImage.Source = rendered;
            Viewport.HorizontalScrollBarVisibility = Viewport.VerticalScrollBarVisibility =
                enlarged ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            PageImage.Width = enlarged ? rendered.PixelWidth : double.NaN;
            PageImage.Height = enlarged ? rendered.PixelHeight : double.NaN;
            Viewport.ScrollToHome();
            Position.Text = $"Página {selectedPage} · {_offset + 1} de {_count} na seleção";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Position.Text = ex.Message;
        }
        finally
        {
            _render = null;
            ApplyRange.IsEnabled = PageRange.IsEnabled = true;
            Previous.IsEnabled = _offset > 0;
            Next.IsEnabled = _offset + 1 < _count;
            Magnify.IsEnabled = PageImage.Source != null;
            if (_closing) Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_render == null) return;
        e.Cancel = true;
        _closing = true;
        _render.Cancel();
    }
}
