using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Core.Compliance;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class PrintLayoutWindow : Window
{
    private sealed record Choice(string Value, string Label);
    private static readonly Choice[] StandardPapers = new[] { "A4","A3","A5","Letter","Legal","Tabloid" }
        .Select(paper => new Choice(paper, paper)).ToArray();
    private readonly string _source;
    private readonly string _publicPath;
    private readonly CancellationTokenSource _closing = new();
    private string? _previewPath;
    private PrintLayoutOptions? _previewOptions;
    private int _sheet, _count;
    private bool _busy;

    internal PrintLayoutWindow(string source, string publicPath, IReadOnlyList<int>? selectedPages = null)
    {
        _source = source;
        _publicPath = publicPath;
        InitializeComponent();
        MarkLabel.Text = Path.GetFileNameWithoutExtension(publicPath);
        MarkWeight.ItemsSource = new[] { 0.25, 0.5, 1.0 };
        MarkWeight.SelectedIndex = 0;
        if (selectedPages is { Count: > 0 })
        {
            Pages.Text = string.Join(",", selectedPages);
            PhysicalPages.IsChecked = true;
        }
        Width = Math.Min(1050, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(800, SystemParameters.WorkArea.Height * .93);
        Choices(Layout, ("fit","Ajustar à folha"), ("actual","Tamanho real"), ("shrink","Reduzir páginas grandes"),
            ("custom","Escala personalizada"), ("multiple","Várias páginas por folha"), ("booklet","Livreto"), ("poster","Pôster em mosaico"));
        Choices(Subset, ("all","Todas as páginas do intervalo"), ("odd","Ímpares"), ("even","Pares"));
        Choices(OrientationBox, ("auto","Automática"), ("portrait","Retrato"), ("landscape","Paisagem"));
        Choices(BindingBox, ("left","À esquerda"), ("right","À direita"));
        Choices(BookletSubset, ("both","Frente e verso"), ("front","Somente frente"), ("back","Somente verso"));
        Choices(Comments, ("document-and-markups","Documento e comentários"), ("document","Somente documento"),
            ("document-and-stamps","Documento e carimbos"), ("form-fields-only","Somente campos do formulário"),
            (PrintCommentSummary.Mode,"Documento e resumo dos comentários"));
        Choices(Duplex, ("printer","Padrão da impressora"), ("off","Somente frente"), ("long-edge","Virar na borda longa"), ("short-edge","Virar na borda curta"));
        Choices(Printer, ("default","Impressora padrão do Windows"));
        Paper.ItemsSource = StandardPapers;
        Paper.SelectedIndex = 0;
        PerSheet.ItemsSource = new[] { 2,4,6,9,16 }; PerSheet.SelectedIndex = 0;
        Dpi.ItemsSource = new[] { 72,150,300,600 }; Dpi.SelectedIndex = 1;
        Loaded += async (_, _) =>
        {
            await RunAsync(async _ =>
            {
                await LoadPrintDefaultsAsync(selectedPages);
                await EnsurePreviewAsync(ReadOptions());
            });
        };
        Closed += (_, _) => { _closing.Cancel(); DeleteFile(_previewPath); };
    }

    internal async Task LoadPrintDefaultsAsync(IReadOnlyList<int>? selectedPages)
    {
        var settings = await Task.Run(() => Services.PdfPrintService.ReadPreferences(_source), _closing.Token);
        _closing.Token.ThrowIfCancellationRequested();
        if (settings.Copies is { } copies) Copies.Text = copies.ToString();
        if (settings.Duplex != null)
            Duplex.SelectedValue = settings.Duplex switch
            {
                "DuplexFlipLongEdge" => "long-edge", "DuplexFlipShortEdge" => "short-edge", _ => "off"
            };
        if (selectedPages is not { Count: > 0 } && settings.Pages.Length > 0)
        {
            Pages.Text = settings.Pages;
            PhysicalPages.IsChecked = true;
        }
        if (settings.ActualSize) Layout.SelectedValue = "actual";
        if (settings.PickTrayBySize)
        {
            using var pdf = new PdfiumDocumentService().Open(_source);
            var pages = PDFStudio.Core.Split.PageRangeParser.Parse(Pages.Text, pdf.PageCount);
            var size = pdf.GetPageSize((pages.Ranges.FirstOrDefault()?.From ?? 1) - 1);
            Paper.Text = FormattableString.Invariant($"{size.Width:0.###}x{size.Height:0.###}pt");
            TrayBySize.IsChecked = true;
        }
    }

    private static void Choices(ComboBox box, params (string Value, string Label)[] items)
    {
        box.ItemsSource = items.Select(item => new Choice(item.Value, item.Label)).ToArray();
        box.SelectedIndex = 0;
    }
    private static string Selected(ComboBox box) => (string)box.SelectedValue;
    private async void LoadPapers(object sender, EventArgs e)
    {
        try { await LoadPapersAsync(); }
        catch (PrintSystemException ex) { Status.Text = ex.Message; }
    }

    internal async Task LoadPapersAsync()
    {
        string printer = Selected(Printer);
        if (string.IsNullOrEmpty(printer)) return;
        var papers = await Task.Run(() =>
        {
            using var server = new LocalPrintServer();
            using var queue = printer == "default" ? server.DefaultPrintQueue : server.GetPrintQueue(printer);
            var choices = new List<Choice>(StandardPapers);
            if (queue == null) return choices;
            var supported = queue.GetPrintCapabilities().PageMediaSizeCapability;
            foreach (var size in supported)
            {
                if (size.Width is not > 0 || size.Height is not > 0) continue;
                var name = size.PageMediaSizeName?.ToString();
                var standard = name switch {
                    "ISOA4" => "A4", "ISOA3" => "A3", "ISOA5" => "A5", "NorthAmericaLetter" => "Letter",
                    "NorthAmericaLegal" => "Legal", "NorthAmericaTabloid" => "Tabloid", _ => null
                };
                var dimensions = $"{size.Width * 25.4 / 96:0.#} × {size.Height * 25.4 / 96:0.#} mm";
                if (standard != null)
                {
                    int index = choices.FindIndex(item => item.Value == standard);
                    choices[index] = new(standard, $"{standard} · {dimensions}");
                    continue;
                }
                var value = FormattableString.Invariant($"{size.Width * 72 / 96:0.###}x{size.Height * 72 / 96:0.###}pt");
                if (choices.Any(item => item.Value == value)) continue;
                choices.Add(new(value, string.IsNullOrEmpty(name) || name == "Unknown" ? dimensions : $"{name} · {dimensions}"));
            }
            return choices;
        });
        if (_closing.IsCancellationRequested || printer != Selected(Printer)) return;
        var current = Paper.Text;
        Paper.ItemsSource = papers;
        Paper.Text = current;
    }
    internal void LoadPrinters(object sender, EventArgs e)
    {
        string selected = Selected(Printer);
        try
        {
            using var server = new LocalPrintServer();
            using var queues = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]);
            var choices = new List<Choice> { new("default","Impressora padrão do Windows") };
            foreach (var queue in queues)
            {
                using (queue) choices.Add(new(queue.FullName, queue.FullName));
            }
            Printer.ItemsSource = choices;
            Printer.SelectedValue = choices.Any(item => item.Value == selected) ? selected : "default";
        }
        catch (PrintSystemException ex) { Status.Text = ex.Message; }
    }
    private void FitLayout(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 650;
        SettingsColumn.Width = narrow ? new GridLength(0) : new GridLength(257);
        SettingsRow.Height = narrow ? new GridLength(Math.Min(205, e.NewSize.Height * .43)) : GridLength.Auto;
        Grid.SetColumn(Settings, narrow ? 1 : 0);
        Grid.SetRowSpan(Settings, narrow ? 1 : 2);
        Grid.SetRow(PreviewPanel, narrow ? 1 : 0);
        Grid.SetRowSpan(PreviewPanel, narrow ? 1 : 2);
    }
    private void LayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        var layout = Selected(Layout);
        Scaled.Visibility = layout is "custom" or "poster" ? Visibility.Visible : Visibility.Collapsed;
        Multiple.Visibility = layout == "multiple" ? Visibility.Visible : Visibility.Collapsed;
        Booklet.Visibility = layout == "booklet" ? Visibility.Visible : Visibility.Collapsed;
        Poster.Visibility = layout == "poster" ? Visibility.Visible : Visibility.Collapsed;
        Duplex.IsEnabled = layout != "booklet";
        TrayBySize.IsEnabled = PrintLayoutOptions.CanMatchPageSize(layout);
        UpdatePaperSelection();
    }
    private void TrayChanged(object sender, RoutedEventArgs e) => UpdatePaperSelection();
    private void UpdatePaperSelection() =>
        Paper.IsEnabled = !(PrintLayoutOptions.CanMatchPageSize(Selected(Layout)) && TrayBySize.IsChecked == true);
    internal PrintLayoutOptions ReadOptions()
    {
        var layout = Selected(Layout);
        double scale = 100, overlap = 0;
        if (layout is "custom" or "poster" && (!double.TryParse(Scale.Text, out scale) || !double.IsFinite(scale) || scale <= 0))
            throw new ArgumentException("Informe uma escala positiva.");
        if (layout == "poster" && (!double.TryParse(Overlap.Text, out overlap) || !double.IsFinite(overlap) || overlap < 0))
            throw new ArgumentException("Informe uma sobreposição em pontos maior ou igual a zero.");
        if (!int.TryParse(Copies.Text, out var copies) || copies < 1) throw new ArgumentException("Informe o número de cópias.");
        PrintProductionMarks? marks = null;
        if (TrimMarks.IsChecked == true || BleedMarks.IsChecked == true || RegistrationMarks.IsChecked == true ||
            ColorBars.IsChecked == true || PageInfo.IsChecked == true)
        {
            if (!double.TryParse(MarkMargin.Text, out var margin) || !double.IsFinite(margin) || margin is < 0 or > 288)
                throw new ArgumentException("Informe uma margem para marcas entre 0 e 288 pontos.");
            marks = new(TrimMarks.IsChecked == true, BleedMarks.IsChecked == true, RegistrationMarks.IsChecked == true,
                ColorBars.IsChecked == true, PageInfo.IsChecked == true, (double)MarkWeight.SelectedItem, margin, MarkLabel.Text.Trim());
        }
        return new(layout, Paper.Text, Pages.Text, Selected(Subset), Reverse.IsChecked == true, Selected(OrientationBox), scale,
            (int)PerSheet.SelectedItem, BorderBox.IsChecked == true, Selected(BindingBox), Selected(BookletSubset), overlap,
            CutMarks.IsChecked == true, Selected(Comments), AsImage.IsChecked == true, Grayscale.IsChecked == true,
            (int)Dpi.SelectedItem, copies, Collate.IsChecked == true, Selected(Duplex), PhysicalPages.IsChecked == true, marks,
            Selected(Comments) == PrintCommentSummary.Mode ? Path.GetFileName(_publicPath) : null, TrayBySize.IsChecked == true);
    }
    private async Task RunAsync(Func<PrintLayoutOptions, Task> action)
    {
        if (_busy) return;
        _busy = true;
        Settings.IsEnabled = false;
        try { await action(ReadOptions()); }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Settings.IsEnabled = true; _busy = false; }
    }
    internal async Task EnsurePreviewAsync(PrintLayoutOptions options)
    {
        var sheetOptions = options with { Copies = 1, Collate = true, Duplex = "printer" };
        if (_previewOptions == sheetOptions && _previewPath is not null) return;
        Status.Text = "Preparando folhas…";
        var token = _closing.Token;
        var path = Path.Combine(Path.GetTempPath(), $"pdfstudio-folhas-{Guid.NewGuid():N}.pdf");
        try
        {
            await PrintLayoutWriter.CreatePreviewAsync(_source, sheetOptions, path, token);
            var count = await Task.Run(() => { using var doc = new PdfiumDocumentService().Open(path); return doc.PageCount; }, token);
            await ShowSheetAsync(path, 0, count, token);
            DeleteFile(_previewPath);
            _previewPath = path;
            _previewOptions = sheetOptions;
        }
        finally { if (_previewPath != path) DeleteFile(path); }
    }
    private async Task ShowSheetAsync(string path, int page, int count, CancellationToken token)
    {
        var preview = await Task.Run(() =>
        {
            using var bitmap = PdfiumDocumentService.RenderThumbnail(path, page, 1360, false, token);
            return SkiaBitmapConverter.ToBitmapSource(bitmap);
        }, token);
        token.ThrowIfCancellationRequested();
        Preview.Source = preview;
        _count = count;
        _sheet = page;
        Counter.Text = $"{page+1} / {count}";
        Previous.IsEnabled = page > 0;
        Next.IsEnabled = page + 1 < count;
        Status.Text = "Prévia das folhas pronta.";
    }
    private async Task NavigateAsync(PrintLayoutOptions options, int delta)
    {
        await EnsurePreviewAsync(options);
        int next = Math.Clamp(_sheet + delta, 0, _count - 1);
        if (next != _sheet) await ShowSheetAsync(_previewPath!, next, _count, _closing.Token);
    }
    private async void PreviousSheet(object sender, RoutedEventArgs e) => await RunAsync(o => NavigateAsync(o,-1));
    private async void NextSheet(object sender, RoutedEventArgs e) => await RunAsync(o => NavigateAsync(o,1));
    private async void RefreshPreview(object sender, RoutedEventArgs e) => await RunAsync(EnsurePreviewAsync);
    private async void SaveSheets(object sender, RoutedEventArgs e) => await RunAsync(async options =>
    {
        await EnsurePreviewAsync(options);
        var dialog = new SaveFileDialog { Filter = "PDF|*.pdf", FileName = Path.GetFileNameWithoutExtension(_publicPath) + "-impressao.pdf" };
        if (dialog.ShowDialog(this) == true) await SavePreviewAsAsync(dialog.FileName);
    });

    internal async Task SavePreviewAsAsync(string output)
    {
        if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(_publicPath), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha outro nome para salvar a montagem.");
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".pdfstudio-{Guid.NewGuid():N}.pdf");
        try
        {
            await using (var input = File.OpenRead(_previewPath!))
            await using (var copy = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(copy, _closing.Token);
            _closing.Token.ThrowIfCancellationRequested();
            File.Move(temp, output, true);
            Status.Text = $"Folhas salvas em {output}";
        }
        finally { DeleteFile(temp); }
    }
    private async void PrintSheets(object sender, RoutedEventArgs e) => await RunAsync(async options =>
    {
        string printer = Selected(Printer);
        if (options.MatchPageSize)
        {
            await PrintUsingWindowsAsync(options, printer, _ => true);
            return;
        }
        await PrintLayoutWriter.SendToPrinterAsync(_source, options, printer, _closing.Token);
        Status.Text = "Trabalho enviado à impressora.";
    });
    private async void PrintWithWindows(object sender, RoutedEventArgs e) =>
        await RunAsync(options => PrintUsingWindowsAsync(options, Selected(Printer), dialog => dialog.ShowDialog()));

    internal async Task PrintUsingWindowsAsync(PrintLayoutOptions options, string printer, Func<PrintDialog, bool?> choose)
    {
        await EnsurePreviewAsync(options);
        using var document = new PdfiumDocumentService().Open(_previewPath!);
        using var server = new LocalPrintServer();
        using var queue = printer == "default" ? server.DefaultPrintQueue : server.GetPrintQueue(printer);
        var request = new Services.PrintRequest(Path.GetFileName(_publicPath), CurrentPageOneBased: _sheet + 1, Dpi: options.Dpi,
            PickTrayBySize: options.MatchPageSize, ActualSize: options.MatchPageSize ? true : null);
        bool sent = new Services.PdfPrintService().Print(document, request, dialog =>
        {
            dialog.PrintQueue = queue;
            var ticket = queue.UserPrintTicket?.Clone() ?? queue.DefaultPrintTicket?.Clone() ?? new PrintTicket();
            ticket.CopyCount = options.Copies;
            ticket.Collation = options.Collate ? Collation.Collated : Collation.Uncollated;
            if (options.Layout == "booklet")
                ticket.Duplexing = options.BookletSubset == "both" ? Duplexing.TwoSidedShortEdge : Duplexing.OneSided;
            else if (options.Duplex != "printer")
                ticket.Duplexing = options.Duplex switch { "long-edge" => Duplexing.TwoSidedLongEdge, "short-edge" => Duplexing.TwoSidedShortEdge, _ => Duplexing.OneSided };
            var size = document.GetPageSize(0);
            if (options.MatchPageSize)
            {
                Services.PdfPrintService.SetPaper(ticket, size, queue.GetPrintCapabilities(ticket).PageMediaSizeCapability);
                ticket.InputBin = InputBin.AutoSelect;
            }
            else ticket.PageMediaSize = new PageMediaSize(size.Width * 96 / 72, size.Height * 96 / 72);
            dialog.PrintTicket = ticket;
            return choose(dialog);
        });
        Status.Text = sent ? "Trabalho enviado à impressora." : "Impressão cancelada.";
    }
    private static void DeleteFile(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); } catch (IOException) { }
    }
}
