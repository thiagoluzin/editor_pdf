using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Analysis;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;

namespace PDFStudio.App;

internal partial class PagePaperWindow : Window
{
    private readonly int _count;
    private bool _setting;
    internal PagePaper? Paper { get; private set; }

    internal PagePaperWindow(PdfSize size, int current, int count)
    {
        InitializeComponent();
        _count = count;
        Format.SelectedIndex = 0;
        WidthMm.Text = (size.Width * 25.4 / 72).ToString("0.###", CultureInfo.CurrentCulture);
        HeightMm.Text = (size.Height * 25.4 / 72).ToString("0.###", CultureInfo.CurrentCulture);
        Pages.Text = current.ToString(CultureInfo.CurrentCulture);
    }
    private void SetPaper(object sender, SelectionChangedEventArgs e)
    {
        if (Format.SelectedIndex <= 0) return;
        (double w, double h) = Format.SelectedIndex switch { 1 => (210, 297), 2 => (297, 420), _ => (215.9, 279.4) };
        _setting = true;
        WidthMm.Text = w.ToString(CultureInfo.CurrentCulture);
        HeightMm.Text = h.ToString(CultureInfo.CurrentCulture);
        _setting = false;
    }
    private void CustomPaper(object sender, TextChangedEventArgs e) { if (!_setting) Format.SelectedIndex = 0; }
    private void SwapPaper(object sender, RoutedEventArgs e) => (WidthMm.Text, HeightMm.Text) = (HeightMm.Text, WidthMm.Text);
    private void Accept(object sender, RoutedEventArgs e)
    {
        static bool Number(string value, out double n) => double.TryParse(value.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out n) && double.IsFinite(n) && n > 0;
        if (!Number(WidthMm.Text, out double w) || !Number(HeightMm.Text, out double h)) { Feedback.Text = "Informe largura e altura maiores que zero."; return; }
        var pages = PageRangeParser.Parse(string.IsNullOrWhiteSpace(Pages.Text) ? $"1-{_count}" : Pages.Text, _count);
        if (pages.HasErrors) { Feedback.Text = pages.Errors[0].Message; return; }
        (double x, double y) = Anchor.SelectedIndex switch { 1 => (0, 0), 2 => (1, 0), 3 => (0, 1), 4 => (1, 1), _ => (.5, .5) };
        Paper = new(w, h, x, y, pages.Pages);
        DialogResult = true;
    }
}
