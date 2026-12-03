using PDFStudio.Security;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;

namespace PDFStudio.App;

public partial class OutputPreviewWindow : Window
{
    private sealed record Plate(string Name, BitmapSource Image, byte[]? Intensities);
    private static readonly string[] ProcessColors = ["Cyan", "Magenta", "Yellow", "Black"];
    private readonly CancellationTokenSource _cancel = new();
    private readonly string _source;
    private string _activeSource;
    private string? _tempPreviewFile;
    private IReadOnlyList<Plate> _plates = [];
    private bool[]? _overprintDifferences;
    private Task _work = Task.CompletedTask;
    private int _page;
    private int _count;

    public OutputPreviewWindow(string source, int page)
    {
        InitializeComponent();
        _source = source;
        _activeSource = source;
        _page = page;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.9);
        Loaded += (_, _) => _work = LoadPageAsync(page);
        Closing += async (_, e) =>
        {
            if (_work.IsCompleted) return;
            e.Cancel = true;
            if (_cancel.IsCancellationRequested) return;
            _cancel.Cancel();
            await _work;
            Close();
        };
        Closed += (_, _) =>
        {
            _cancel.Dispose();
            if (_tempPreviewFile is not null && File.Exists(_tempPreviewFile))
                try { File.Delete(_tempPreviewFile); } catch { }
        };
    }

    private async Task LoadPageAsync(int requested)
    {
        bool simulate = SimulateOverprint.IsChecked == true;
        bool compare = WarnOverprint.IsChecked == true;
        var selectedPlate = Plates.SelectedItem as string;
        Controls.IsEnabled = false;
        ClearObjectSelection();
        if (requested != _page) _objectPage = null;
        Reading.Text = "Preparando as separações…";
        _plates = [];
        _overprintDifferences = null;
        Proof.Source = null;
        try
        {
            var result = await Task.Run(async () =>
            {
                int count, page;
                double longest;
                using (var inputStream = File.OpenRead(_activeSource))
                using (var pdf = PdfDocument.Open(inputStream, PdfReadOptions.Create()))
                {
                    count = pdf.NumberOfPages;
                    page = Math.Clamp(requested, 1, count);
                    var geometry = pdf.GetPage(page);
                    longest = Math.Max(geometry.Width, geometry.Height);
                }
                var stage = Directory.CreateTempSubdirectory("pdfstudio-proof-");
                try
                {
                    await ColorSeparations.RenderPageAsync(_activeSource, stage.FullName, page, longest, _cancel.Token, simulate);
                    var plates = new List<Plate> { ReadPlate(Path.Combine(stage.FullName, "prova.tif"), "Composição", true) };
                    plates.AddRange(ReadSeparations(stage, plates[0].Image, _cancel.Token));
                    bool[]? differences = null;
                    if (compare)
                    {
                        var reference = stage.CreateSubdirectory("comparacao");
                        await ColorSeparations.RenderPageAsync(_activeSource, reference.FullName, page, longest, _cancel.Token, !simulate);
                        differences = CompareInks(plates, ReadSeparations(reference, plates[0].Image, _cancel.Token), _cancel.Token);
                    }
                    return (count, page, plates, differences);
                }
                finally { stage.Delete(true); }
            }, _cancel.Token);
            _cancel.Token.ThrowIfCancellationRequested();
            (_count, _page, _plates, _overprintDifferences) = result;
            Plates.ItemsSource = _plates.Select(p => p.Name).ToArray();
            Plates.SelectedItem = selectedPlate;
            if (Plates.SelectedIndex < 0) Plates.SelectedIndex = 0;
            PageLabel.Text = $"Página {_page} de {_count}";
            ClearReading(this, null);
            UpdateImage();
            if (InspectObjects.IsChecked == true) await LoadObjectsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Reading.Text = ex.Message; }
        finally { Controls.IsEnabled = true; Back.IsEnabled = _page > 1; Next.IsEnabled = _page < _count; }
    }

    private static IEnumerable<Plate> ReadSeparations(DirectoryInfo folder, BitmapSource composite, CancellationToken token)
    {
        foreach (var file in folder.EnumerateFiles("prova(*).tif").OrderBy(f => f.Name))
        {
            token.ThrowIfCancellationRequested();
            var plate = ReadPlate(file.FullName, file.Name["prova(".Length..^5], false);
            if (plate.Image.PixelWidth != composite.PixelWidth || plate.Image.PixelHeight != composite.PixelHeight)
                throw new InvalidDataException("A chapa tem dimensões diferentes da composição.");
            yield return plate;
        }
    }

    private static bool[] CompareInks(List<Plate> current, IEnumerable<Plate> reference, CancellationToken token)
    {
        var pixels = new bool[checked(current[0].Image.PixelWidth * current[0].Image.PixelHeight)];
        var byName = current.Where(p => p.Intensities != null).ToDictionary(p => p.Name, p => p.Intensities!);
        void Compare(byte[]? first, byte[]? second)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] |= (first?[i] ?? 255) != (second?[i] ?? 255);
        }
        foreach (var plate in reference)
        {
            byName.Remove(plate.Name, out var channel);
            Compare(channel, plate.Intensities);
        }
        foreach (var channel in byName.Values) Compare(channel, null);
        return pixels;
    }

    private static Plate ReadPlate(string path, string name, bool composite)
    {
        using var stream = File.OpenRead(path);
        var frame = new TiffBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var image = new FormatConvertedBitmap(frame, composite ? PixelFormats.Bgra32 : PixelFormats.Gray8, null, 0);
        image.Freeze();
        if (composite) return new Plate(name, image, null);
        var data = new byte[checked(image.PixelWidth * image.PixelHeight)];
        image.CopyPixels(data, image.PixelWidth, 0);
        return new Plate(name, image, data);
    }

    private void OnPlateChanged(object sender, SelectionChangedEventArgs e) => UpdateImage();
    private void OnSimulationChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && Controls.IsEnabled) _work = LoadPageAsync(_page);
    }

    private void OnOverprintWarningChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || !Controls.IsEnabled) return;
        if (WarnOverprint.IsChecked == true && _overprintDifferences is null) _work = LoadPageAsync(_page);
        else UpdateImage();
    }
    private void OnThresholdChanged(object sender, RoutedEventArgs e)
    {
        if (_plates.Count > 0) ClearReading(this, null);
        UpdateImage();
    }
    private void UpdateImage()
    {
        if (_plates.Count == 0 || Plates.SelectedIndex < 0) return;
        var image = _plates[Plates.SelectedIndex].Image;
        bool simulatePaper = SimulatePaperInk.IsChecked == true && Plates.SelectedIndex == 0;
        bool totalWarning = OverLimit.IsChecked == true, blackWarning = RichBlack.IsChecked == true;
        var differences = WarnOverprint.IsChecked == true ? _overprintDifferences : null;
        if (!simulatePaper && !totalWarning && !blackWarning && differences is null) { Proof.Source = image; return; }
        int threshold = 0, cutoff = 0;
        if (totalWarning && (!int.TryParse(Threshold.Text, out threshold) || threshold is < 0 or > 400))
        {
            Proof.Source = image;
            Reading.Text = "Informe um limite de 0 a 400%.";
            return;
        }
        if (blackWarning && (!int.TryParse(BlackCutoff.Text, out cutoff) || cutoff is < 0 or > 100))
        {
            Proof.Source = image;
            Reading.Text = "Informe um limite de preto de 0 a 100%.";
            return;
        }
        var channels = ProcessColors.Select(name => _plates.FirstOrDefault(p => p.Name == name)?.Intensities).ToArray();
        var rgb = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var width = rgb.PixelWidth;
        var stride = width * 4;
        var pixels = new byte[checked(rgb.PixelHeight * stride)];
        rgb.CopyPixels(pixels, stride, 0);
        var warnings = new Color[3];
        for (int i = 0; i < pixels.Length / 4; i++)
        {
            if (simulatePaper)
            {
                int b = pixels[i * 4];
                int g = pixels[i * 4 + 1];
                int r = pixels[i * 4 + 2];
                pixels[i * 4] = (byte)(24 + (b * (235 - 24) + 127) / 255);
                pixels[i * 4 + 1] = (byte)(25 + (g * (245 - 25) + 127) / 255);
                pixels[i * 4 + 2] = (byte)(26 + (r * (249 - 26) + 127) / 255);
            }
            int cmy = 765 - (channels[0]?[i] ?? 255) - (channels[1]?[i] ?? 255) - (channels[2]?[i] ?? 255);
            int black = 255 - (channels[3]?[i] ?? 255);
            int count = 0;
            if (differences?[i] == true) warnings[count++] = Colors.Orange;
            if (blackWarning && IsRichBlack(black, cmy, cutoff)) warnings[count++] = Colors.DarkViolet;
            if (totalWarning && (cmy + black) * 100 > threshold * 255) warnings[count++] = Colors.Red;
            if (count == 0) continue;
            // Alternate colours in diagonal bands where warnings coincide.
            var color = warnings[((i % width + i / width) / 4) % count];
            pixels[i * 4] = color.B;
            pixels[i * 4 + 1] = color.G;
            pixels[i * 4 + 2] = color.R;
        }
        var marked = BitmapSource.Create(rgb.PixelWidth, rgb.PixelHeight, rgb.DpiX, rgb.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        marked.Freeze();
        Proof.Source = marked;
    }

    private void ReadInk(object sender, MouseEventArgs e)
    {
        if (Proof.Source is not BitmapSource image || Proof.ActualWidth <= 0 || Proof.ActualHeight <= 0) return;
        var point = e.GetPosition(Proof);
        var x = Math.Clamp((int)(point.X * image.PixelWidth / Proof.ActualWidth), 0, image.PixelWidth - 1);
        var y = Math.Clamp((int)(point.Y * image.PixelHeight / Proof.ActualHeight), 0, image.PixelHeight - 1);
        Reading.Text = InkAt(y * image.PixelWidth + x);
    }

    private static bool IsRichBlack(int black, int cmy, int cutoff) => black > 0 && cmy > 0 && black * 100 >= cutoff * 255;

    internal string InkAt(int offset)
    {
        var colors = _plates.Where(p => p.Intensities is not null)
            .Select(p => (p.Name, Ink: 255 - p.Intensities![offset])).ToArray();
        var total = colors.Where(c => ProcessColors.Contains(c.Name)).Sum(c => c.Ink);
        var labels = colors.Select(c => $"{c.Name} {c.Ink * 100d / 255:0}%").Append($"Total CMYK {total * 100d / 255:0}%").ToList();
        if (WarnOverprint.IsChecked == true && _overprintDifferences?[offset] == true) labels.Add("Sobreimpressão");
        var black = colors.FirstOrDefault(c => c.Name == "Black").Ink;
        if (RichBlack.IsChecked == true && int.TryParse(BlackCutoff.Text, out int cutoff) && cutoff is >= 0 and <= 100 &&
            IsRichBlack(black, total - black, cutoff)) labels.Add("Preto composto");
        if (OverLimit.IsChecked == true && int.TryParse(Threshold.Text, out int limit) && limit is >= 0 and <= 400 &&
            total * 100 > limit * 255) labels.Add("Excesso de tinta");
        return string.Join("   ", labels);
    }

    private void ClearReading(object sender, MouseEventArgs? e) => Reading.Text = "Mova o ponteiro sobre a página para medir a tinta.";
    private void GoBack(object sender, RoutedEventArgs e) => _work = LoadPageAsync(_page - 1);
    private void GoForward(object sender, RoutedEventArgs e) => _work = LoadPageAsync(_page + 1);

    private void OpenInkManager(object sender, RoutedEventArgs e)
    {
        var dialog = new InkManagerWindow(_activeSource) { Owner = this };
        if (dialog.ShowDialog() == true && !string.IsNullOrEmpty(dialog.UpdatedPreviewPath) && File.Exists(dialog.UpdatedPreviewPath))
            ApplyInkPreviewSource(dialog.UpdatedPreviewPath);
    }

    internal void ApplyInkPreviewSource(string newSourcePath)
    {
        if (_tempPreviewFile is not null && !string.Equals(_tempPreviewFile, newSourcePath, StringComparison.OrdinalIgnoreCase)
            && File.Exists(_tempPreviewFile))
            try { File.Delete(_tempPreviewFile); } catch { }
        _tempPreviewFile = newSourcePath;
        _activeSource = newSourcePath;
        _objectPage = null;
        _work = LoadPageAsync(_page);
    }

    internal async Task<string> ExportPostScriptToPathAsync(string destination, CancellationToken ct = default)
    {
        var output = await PostScriptAndSeparationsExporter.ExportPostScriptLevel3Async(_activeSource, destination, ct: ct);
        Reading.Text = $"PostScript Nível 3 exportado em {Path.GetFileName(output)}.";
        return output;
    }

    internal async Task<SeparationExportResult> ExportSeparationsToPathAsync(
        string destination,
        SeparationPrintMode mode,
        CancellationToken ct = default)
    {
        var options = new SeparationPrintOptions(
            mode,
            SimulateOverprint: SimulateOverprint.IsChecked == true);
        var result = await PostScriptAndSeparationsExporter.ExportSeparationsAsync(_activeSource, destination, options, ct);
        Reading.Text = $"Separações geradas ({result.Plates.Count} chapa(s), {result.PageCount} página(s)) em {Path.GetFileName(result.OutputPath)}.";
        return result;
    }

    private async void ExportPostScriptClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar PostScript Nível 3",
            Filter = "PostScript (*.ps)|*.ps",
            FileName = Path.GetFileNameWithoutExtension(_source) + ".ps"
        };
        if (dialog.ShowDialog(this) != true) return;
        try { await ExportPostScriptToPathAsync(dialog.FileName, _cancel.Token); }
        catch (Exception ex) { Reading.Text = ex.Message; }
    }

    private async void ExportSeparationsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Imprimir separações (PDF por chapa ou PostScript In-RIP)",
            Filter = "PDF por chapa (*.pdf)|*.pdf|PostScript In-RIP (*.ps)|*.ps",
            FileName = Path.GetFileNameWithoutExtension(_source) + "-separacoes.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;
        var mode = string.Equals(Path.GetExtension(dialog.FileName), ".ps", StringComparison.OrdinalIgnoreCase)
            ? SeparationPrintMode.InRipSeparationsPostScript
            : SeparationPrintMode.HostBasedSeparationsPdf;
        try { await ExportSeparationsToPathAsync(dialog.FileName, mode, _cancel.Token); }
        catch (Exception ex) { Reading.Text = ex.Message; }
    }
}
