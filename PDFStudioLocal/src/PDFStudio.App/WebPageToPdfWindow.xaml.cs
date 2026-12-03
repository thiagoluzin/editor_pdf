using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Merge;

namespace PDFStudio.App;

public partial class WebPageToPdfWindow : Window
{
    private readonly string? _existingPdfPath;
    private readonly int _existingPageCount;

    internal WebPagePdfResult? LastCreateResult { get; private set; }
    internal WebPageInsertResult? LastInsertResult { get; private set; }

    public WebPageToPdfWindow(string? existingPdfPath = null, int existingPageCount = 0)
    {
        InitializeComponent();
        _existingPdfPath = existingPdfPath;
        _existingPageCount = existingPageCount;

        if (!string.IsNullOrWhiteSpace(_existingPdfPath))
        {
            Title = "Inserir páginas de página da web";
            InsertPanel.Visibility = Visibility.Visible;
            InsertPageBox.Text = Math.Max(1, _existingPageCount + 1).ToString(CultureInfo.InvariantCulture);
            ConvertButton.Content = "Inserir em cópia do PDF…";
        }
    }

    internal async Task<WebPagePdfResult> ConvertToPathAsync(string destinationPdf, CancellationToken ct = default)
    {
        var opts = new WebPagePdfOptions(IncludeHeaderFooter: IncludeHeaderFooterCheck.IsChecked == true);
        var result = await WebPageToPdfConverter.ConvertUrlToPdfAsync(UrlBox.Text.Trim(), destinationPdf, opts, ct);
        LastCreateResult = result;
        StatusText.Text = $"PDF criado com {result.PageCount} página(s): «{result.Title}».";
        return result;
    }

    internal async Task<WebPageInsertResult> InsertIntoPathAsync(string destinationPdf, int insertAtPage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_existingPdfPath))
            throw new InvalidOperationException("Janela não aberta no modo de inserção em PDF existente.");
        var opts = new WebPagePdfOptions(IncludeHeaderFooter: IncludeHeaderFooterCheck.IsChecked == true);
        var result = await WebPageToPdfConverter.InsertFromWebAsync(_existingPdfPath, UrlBox.Text.Trim(), insertAtPage, destinationPdf, opts, ct);
        LastInsertResult = result;
        StatusText.Text = $"Inserida(s) {result.InsertedPages} página(s) da web. Total: {result.TotalPages} página(s).";
        return result;
    }

    private void BrowseHtmlClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecionar página HTML local",
            Filter = "Páginas Web (*.html;*.htm)|*.html;*.htm|Todos os arquivos (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            UrlBox.Text = dialog.FileName;
    }

    private async void ConvertClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = _existingPdfPath is null ? "Salvar PDF gerado da página da web" : "Salvar cópia do PDF com páginas inseridas",
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = _existingPdfPath is null
                ? "pagina-web.pdf"
                : Path.GetFileNameWithoutExtension(_existingPdfPath) + "-com-web.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;
        ConvertButton.IsEnabled = false;
        StatusText.Text = "Convertendo conteúdo web para PDF…";
        try
        {
            if (_existingPdfPath is null)
            {
                await ConvertToPathAsync(dialog.FileName);
            }
            else
            {
                int at = int.TryParse(InsertPageBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : _existingPageCount + 1;
                await InsertIntoPathAsync(dialog.FileName, at);
            }
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { ConvertButton.IsEnabled = true; }
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}
