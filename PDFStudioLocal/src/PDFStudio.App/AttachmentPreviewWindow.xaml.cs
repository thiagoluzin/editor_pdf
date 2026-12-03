using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;
using SkiaSharp;

namespace PDFStudio.App;

public partial class AttachmentPreviewWindow : Window
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly string _temp = Path.Combine(Path.GetTempPath(), $"pdfstudio-attachment-{Guid.NewGuid():N}.pdf");
    private IPdfDocument? _pdf;
    private Task _work = Task.CompletedTask;
    private Task _inspection = Task.CompletedTask;
    private readonly bool _inspectBeforeSigning;
    private readonly int _startPage;
    private readonly PdfRect? _highlight;
    internal Task Cleanup { get; private set; } = Task.CompletedTask;
    private int _page;

    public AttachmentPreviewWindow(string source, PdfPortfolio.Member member, bool blockRiskyAttachments = true)
        : this(member.Name, (path, token) =>
        {
            var trust = AttachmentTrustPolicy.Evaluate(member.Name, blockRiskyAttachments);
            if (trust.IsBlocked) throw new InvalidOperationException(trust.Reason);
            return PdfPortfolio.ExtractAsync(source, member, path, token);
        }) { }

    internal AttachmentPreviewWindow(string title, string revision, int startPage, bool inspectBeforeSigning = false, PdfRect? highlight = null)
        : this(title, async (path,token) =>
        {
            await using var input = File.OpenRead(revision);
            await using var output = File.Create(path);
            await input.CopyToAsync(output,token);
        }, startPage, inspectBeforeSigning, highlight) { }

    internal AttachmentPreviewWindow(string title, Func<string, CancellationToken, Task> prepare, int startPage = 0, bool inspectBeforeSigning = false, PdfRect? highlight = null)
    {
        _startPage = startPage;
        _inspectBeforeSigning = inspectBeforeSigning;
        _highlight = highlight;
        InitializeComponent();
        if (inspectBeforeSigning || highlight.HasValue) PreviewZoom.Visibility = Visibility.Visible;
        Title = title;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.9);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.9);
        Loaded += (_, _) => _work = OpenAsync(prepare);
        Closed += (_, _) => Cleanup = ClosePreviewAsync();
    }

    private async Task ClosePreviewAsync()
    {
        _cancel.Cancel();
        try { await Task.WhenAll(_work, _inspection); }
        finally
        {
            _pdf?.Dispose();
            File.Delete(_temp);
            _cancel.Dispose();
        }
    }

    private async Task InspectAsync()
    {
        ReportPanel.Visibility = Visibility.Visible;
        ReportText.Text = "Conferindo a estrutura desta revisão…";
        try
        {
            var result = await Task.Run(() => SignaturePreviewReport.Inspect(_temp, _cancel.Token), _cancel.Token);
            ReportText.Text = result.Count == 0 ? "Nenhum dos tipos pesquisados foi encontrado nesta revisão."
                : string.Join(Environment.NewLine, result.Select(pair => $"{pair.Key} ({pair.Value})"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ReportText.Text = "Inspeção incompleta. " + ex.Message; }
    }

    private async Task OpenAsync(Func<string, CancellationToken, Task> prepare)
    {
        try
        {
            Status.Text = "Abrindo o PDF…";
            await prepare(_temp, _cancel.Token);
            _cancel.Token.ThrowIfCancellationRequested();
            if (_inspectBeforeSigning) _inspection = InspectAsync();
            _pdf = await Task.Run(() => new PdfiumDocumentService().Open(_temp), _cancel.Token);
            await RenderAsync(Math.Clamp(_startPage, 0, _pdf.PageCount - 1));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private async Task RenderAsync(int page)
    {
        if (_pdf is not { } pdf || page < 0 || page >= pdf.PageCount) return;
        Previous.IsEnabled = Next.IsEnabled = PreviewZoom.IsEnabled = false;
        try
        {
            double zoom = PreviewZoom.SelectedIndex switch { 1 => 1, 2 => 2, 3 => 4, _ => 0 };
            var size = pdf.GetPageSize(page);
            bool fit = zoom == 0;
            double scale = fit ? Math.Min(2, 1800 / Math.Max(size.Width, size.Height)) :
                Math.Min(zoom * 96 / 72, 3600 / Math.Max(size.Width, size.Height));
            PageImage.Source = await Task.Run(() =>
            {
                using var bitmap = pdf.RenderPage(page, scale, _cancel.Token);
                if (page == _startPage && _highlight is { } mark)
                {
                    using var canvas = new SKCanvas(bitmap);
                    using var outline = new SKPaint { IsAntialias = true, Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 5 };
                    var box = new SKRect((float)(mark.Left * bitmap.Width) - 2,(float)(mark.Top * bitmap.Height) - 2,
                        (float)(mark.Right * bitmap.Width) + 2,(float)(mark.Bottom * bitmap.Height) + 2);
                    canvas.DrawRect(box,outline);
                    outline.Color = new SKColor(187,63,0);
                    outline.StrokeWidth = 2;
                    canvas.DrawRect(box,outline);
                }
                return SkiaBitmapConverter.ToBitmapSource(bitmap);
            }, _cancel.Token);
            Viewport.VerticalScrollBarVisibility = Viewport.HorizontalScrollBarVisibility = fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            PageImage.Width = fit ? double.NaN : size.Width * zoom * 96 / 72;
            PageImage.Height = fit ? double.NaN : size.Height * zoom * 96 / 72;
            if (page != _page) Viewport.ScrollToHome();
            _page = page;
            Status.Text = $"Página {page + 1} de {pdf.PageCount}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Previous.IsEnabled = _page > 0; Next.IsEnabled = _page + 1 < pdf.PageCount; PreviewZoom.IsEnabled = true; }
    }

    private void GoBack(object sender, RoutedEventArgs e) => _work = RenderAsync(_page - 1);
    private void GoForward(object sender, RoutedEventArgs e) => _work = RenderAsync(_page + 1);
    private void ZoomChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pdf != null && PreviewZoom.IsEnabled) _work = RenderAsync(_page);
    }
}
