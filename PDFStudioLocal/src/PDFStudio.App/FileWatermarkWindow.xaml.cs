using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Core.PageStamping;
using PDFStudio.Core.Split;

namespace PDFStudio.App;

internal partial class FileWatermarkWindow : Window
{
    private readonly int _pages;
    private string? _file;
    public FileWatermark? Options { get; private set; }
    internal FileWatermarkWindow(int pages) { InitializeComponent(); _pages = pages; }

    private void Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Imagem ou PDF|*.png;*.jpg;*.jpeg;*.pdf", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        _file = dialog.FileName;
        SelectedFile.Text = _file;
        SourcePage.IsEnabled = string.Equals(Path.GetExtension(_file), ".pdf", StringComparison.OrdinalIgnoreCase);
        SourcePage.Text = "1";
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        static bool Number(TextBox box, out double value) =>
            double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value);
        if (_file is null) { Status.Text = "Escolha o arquivo da marca."; return; }
        var range = PageRangeParser.Parse(string.IsNullOrWhiteSpace(Pages.Text) ? $"1-{_pages}" : Pages.Text, _pages);
        if (range.HasErrors) { Status.Text = string.Join(" ", range.Errors); return; }
        if (!int.TryParse(SourcePage.Text, out var page) || page < 1 ||
            !Number(Scale, out var scale) || scale is <= 0 or > 100 || !Number(OpacityBox, out var opacity) || opacity is < 0 or > 100 ||
            !Number(Angle, out var angle) || !Number(OffsetX, out var x) || !Number(OffsetY, out var y))
        { Status.Text = "Verifique a página e os valores numéricos. Escala e opacidade são porcentagens de até 100%."; return; }
        if (OnScreen.IsChecked != true && OnPaper.IsChecked != true) { Status.Text = "Selecione tela, impressão ou ambas."; return; }
        Options = new(_file, page, range.Normalized, scale / 100, opacity / 100, angle, x, y, Behind.IsChecked == true,
            OnScreen.IsChecked == true, OnPaper.IsChecked == true);
        DialogResult = true;
    }
}
