using System.Windows;
using PDFStudio.Core.Split;
using PDFStudio.OCR;
using PDFStudio.Imaging;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

internal sealed record OcrPageSelection(IReadOnlyList<int> Pages, OcrRecognitionProfile Language, bool SkipTextPages,
    int RecognitionDpi = 300, PreprocessProfile Treatment = PreprocessProfile.Original);

internal partial class OcrPagesWindow : Window
{
    private readonly int _count;
    internal OcrPageSelection? Selection { get; private set; }

    internal OcrPagesWindow(int count, int currentPage, OcrRecognitionProfile language, PreprocessProfile treatment = PreprocessProfile.Original)
    {
        InitializeComponent();
        _count = count;
        Range.Text = currentPage.ToString();
        RecognitionLanguage.ItemsSource = OcrRecognitionProfile.All;
        RecognitionLanguage.SelectedItem = language;
        Resolution.ItemsSource = new[] { 150, 200, 300 };
        Resolution.SelectedItem = 300;
        Treatment.ItemsSource = ProfileChoice.All;
        Treatment.SelectedValue = treatment;
        Loaded += (_, _) => { Range.Focus(); Range.SelectAll(); };
    }

    private void SelectAllPages(object sender, RoutedEventArgs e) => Range.Text = $"1-{_count}";

    private void Accept(object sender, RoutedEventArgs e)
    {
        var range = PageRangeParser.Parse(Range.Text, _count);
        if (range.HasErrors) { Message.Text = string.Join(Environment.NewLine, range.Errors); Range.Focus(); return; }
        Selection = new(range.Pages, (OcrRecognitionProfile)RecognitionLanguage.SelectedItem, SkipTextPages.IsChecked == true,
            (int)Resolution.SelectedItem, (PreprocessProfile)Treatment.SelectedValue);
        DialogResult = true;
    }
}
