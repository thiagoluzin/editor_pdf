using System.Windows;
using System.Windows.Controls;
using PDFStudio.App.Services;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.OCR;

namespace PDFStudio.App;

public partial class PageExportWindow : Window
{
    private readonly int _pages;
    private readonly DocumentHistory? _history;
    private readonly Dictionary<string, PdfPageExportOptions> _settings;
    private readonly Func<Window, string?> _selectFolder;
    internal PdfPageExportOptions? Options { get; private set; }
    internal string? OutputDirectory { get; private set; }
    public PageExportWindow(int pages) : this(pages, null, true, OcrRecognitionProfile.Default) { }
    internal PageExportWindow(int pages, DocumentHistory? history, bool useOcr, OcrRecognitionProfile language,
        Func<Window, string?>? selectFolder = null)
    {
        _pages = pages;
        _history = history;
        _settings = history?.Read().ExportSettings ?? [];
        _selectFolder = selectFolder ?? PickFolder;
        InitializeComponent();
        RecognizeScans.IsChecked = useOcr;
        RecognitionLanguage.ItemsSource = OcrRecognitionProfile.All;
        RecognitionLanguage.SelectedItem = language;
        UpdateFields();
    }
    private string SelectedFormat => ((ComboBoxItem)Format.SelectedItem).Tag.ToString()!;
    private bool IsRaster => SelectedFormat is "png" or "jpeg" or "jp2" or "tiff";
    private void FormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RasterOptions is null) return;
        if (e.RemovedItems.Count == 1 && e.RemovedItems[0] is ComboBoxItem { Tag: string previous } &&
            int.TryParse(Dpi.Text, out int dpi) && int.TryParse(Quality.Text, out int quality) && int.TryParse(MinSize.Text, out int min))
            _settings[previous] = new(previous, Dpi: dpi, Quality: quality, MinimumImageSize: min);
        Message.Text = "";
        UpdateFields();
    }
    private void UpdateFields()
    {
        RasterOptions.Visibility = IsRaster ? Visibility.Visible : Visibility.Collapsed;
        ImageOptions.Visibility = SelectedFormat == "images" ? Visibility.Visible : Visibility.Collapsed;
        TextOptions.Visibility = PdfPageExport.IsTextFormat(SelectedFormat) ? Visibility.Visible : Visibility.Collapsed;
        QualityLabel.Visibility = Quality.Visibility = SelectedFormat == "jpeg" ? Visibility.Visible : Visibility.Collapsed;
        var saved = _settings.GetValueOrDefault(SelectedFormat);
        Dpi.Text = (saved?.Dpi is >= 18 and <= 1200 ? saved.Dpi : 150).ToString();
        Quality.Text = (saved?.Quality is >= 1 and <= 100 ? saved.Quality : 85).ToString();
        MinSize.Text = Math.Max(0, saved?.MinimumImageSize ?? 0).ToString();
    }
    private static string? PickFolder(Window owner)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Pasta onde criar a exportação" };
        return picker.ShowDialog(owner) == true ? picker.FolderName : null;
    }
    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var pages = PageRange.Text.Trim();
        if (pages.Length > 0 && PageRangeParser.Parse(pages, _pages) is { HasErrors: true } range)
        { Message.Text = string.Join(Environment.NewLine, range.Errors); return; }
        int dpi = 150, quality = 85, minSize = 0;
        if (SelectedFormat == "images" && (!int.TryParse(MinSize.Text, out minSize) || minSize < 0))
        { Message.Text = "Informe um tamanho mínimo de imagem igual ou superior a zero."; return; }
        if (IsRaster && (!int.TryParse(Dpi.Text, out dpi) || dpi is < 18 or > 1200))
        { Message.Text = "A resolução aceita valores de 18 a 1200 dpi."; return; }
        if (SelectedFormat == "jpeg" && (!int.TryParse(Quality.Text, out quality) || quality is < 1 or > 100))
        { Message.Text = "A qualidade JPEG aceita valores de 1 a 100."; return; }
        if (_selectFolder(this) is not { } folder) return;
        OutputDirectory = folder;
        Options = new(SelectedFormat, pages, dpi, quality, minSize);
        _history?.RememberExportSettings(Options);
        DialogResult = true;
    }
}
