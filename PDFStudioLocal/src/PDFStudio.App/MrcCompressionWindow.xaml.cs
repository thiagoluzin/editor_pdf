using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Compression;

namespace PDFStudio.App;

public partial class MrcCompressionWindow : Window
{
    private readonly string _sourcePdf;

    internal MrcCompressionResult? LastResult { get; private set; }

    public MrcCompressionWindow(string sourcePdf)
    {
        InitializeComponent();
        _sourcePdf = sourcePdf;
        DpiChoice.SelectedValue = "200";
    }

    internal async Task<MrcCompressionResult> CompressToPathAsync(string destinationPdf, CancellationToken ct = default)
    {
        int dpi = int.TryParse(DpiChoice.SelectedValue as string, out var parsedDpi) ? parsedDpi : 200;
        int bgQ = int.TryParse(BgQualityBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bg) ? Math.Clamp(bg, 15, 95) : 55;
        int fgQ = int.TryParse(FgQualityBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fg) ? Math.Clamp(fg, 20, 95) : 65;

        var options = new MrcCompressionOptions(MaskDpi: dpi, BackgroundJpegQuality: bgQ, ForegroundJpegQuality: fgQ);
        var result = await MrcAdaptiveCompressor.CompressPdfAsync(_sourcePdf, destinationPdf, options, ct);
        LastResult = result;
        double savings = result.InputBytes > 0 ? (1.0 - result.CompressionRatio) * 100.0 : 0.0;
        ResultText.Text =
            $"Concluído ({result.PageCount} página(s)): {result.InputBytes:N0} B → {result.OutputBytes:N0} B ({savings:0.#}% de redução).";
        return result;
    }

    private async void CompressClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar PDF comprimido com MRC",
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(_sourcePdf) + "-mrc.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;
        CompressButton.IsEnabled = false;
        ResultText.Text = "Aplicando separação em 3 camadas MRC…";
        try { await CompressToPathAsync(dialog.FileName); }
        catch (Exception ex) { ResultText.Text = ex.Message; }
        finally { CompressButton.IsEnabled = true; }
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}
