using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Microsoft.Win32;
using PDFStudio.Core.Compare;
using PDFStudio.Rendering;

namespace PDFStudio.App;

public partial class ComparisonWindow : Window
{
    private readonly string _source, _other, _publicSource;
    private readonly DocumentCompareReport _report;
    private readonly CancellationTokenSource _cancel = new();
    private Frame? _frame;
    private Task _loading = Task.CompletedTask;
    private Task _saving = Task.CompletedTask;
    private bool _closing;

    public ComparisonWindow(string source, string title, string other, DocumentCompareReport report)
    {
        InitializeComponent();
        (_source, _publicSource, _other, _report) = (source, title, other, report);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        CurrentName.Text = "Documento atual · " + Path.GetFileName(title) + (report.Ranges is { } a ? $" · Páginas {a.Current}" : "");
        OtherName.Text = "Arquivo comparado · " + Path.GetFileName(other) + (report.Ranges is { } b ? $" · Páginas {b.Other}" : "");
        ChangesOnly.IsChecked = report.ChangedPageCount > 0;
        Loaded += (_, _) => FillPages();
        Closing += FinishLoading;
        Closed += (_, _) => _cancel.Dispose();
    }

    private void FilterPages(object sender, RoutedEventArgs e) => FillPages();
    private void FillPages()
    {
        var previous = Page.SelectedItem;
        var pages = _report.Pages.Where(p => ChangesOnly.IsChecked != true || p.HasChanges).ToArray();
        Page.ItemsSource = pages;
        Page.SelectedItem = previous is PageDiffSummary current && pages.Contains(current) ? current : pages.FirstOrDefault();
        if (pages.Length == 0) { _frame = null; UpdateImages(); Details.Text = _report.Summary; }
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Page.SelectedItem is PageDiffSummary page) _loading = LoadAsync(page);
    }

    private async Task LoadAsync(PageDiffSummary page)
    {
        ChangesOnly.IsEnabled = Page.IsEnabled = false;
        Details.Text = "Carregando página…";
        try
        {
            _frame = await Task.Run(() => Render(page, _cancel.Token), _cancel.Token);
            UpdateImages();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _frame = null; UpdateImages(); Details.Text = ex.Message; }
        finally { ChangesOnly.IsEnabled = Page.IsEnabled = true; }
    }

    private void ChangeZoom(object sender, SelectionChangedEventArgs e) => SizeImages();
    private void ResizeImages(object sender, SizeChangedEventArgs e) => SizeImages();
    private void SizeImages()
    {
        if (_frame is null || (_frame.Current ?? _frame.Other) is not { } bitmap) return;
        var factor = Zoom.SelectedIndex switch { 1 => 1.5, 2 => 2, 3 => 3, _ => 1.0 };
        var width = Math.Min(CurrentScroll.ActualWidth, OtherScroll.ActualWidth);
        var height = Math.Min(CurrentScroll.ActualHeight, OtherScroll.ActualHeight);
        if (width <= 1 || height <= 1) return;
        double fit = Math.Min((width - 1) / bitmap.PixelWidth, (height - 1) / bitmap.PixelHeight);
        CurrentImage.Width = OtherImage.Width = bitmap.PixelWidth * fit * factor;
        CurrentImage.Height = OtherImage.Height = bitmap.PixelHeight * fit * factor;
    }

    private void SyncScroll(object sender, ScrollChangedEventArgs e)
    {
        var source = (ScrollViewer)sender;
        var target = source == CurrentScroll ? OtherScroll : CurrentScroll;
        if (target is null) return;
        if (e.HorizontalChange != 0 && Math.Abs(source.HorizontalOffset - target.HorizontalOffset) > .1)
            target.ScrollToHorizontalOffset(source.HorizontalOffset);
        if (e.VerticalChange != 0 && Math.Abs(source.VerticalOffset - target.VerticalOffset) > .1)
            target.ScrollToVerticalOffset(source.VerticalOffset);
    }

    private async void SaveReport(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "Relatório PDF (*.pdf)|*.pdf|Relatório de texto (*.txt)|*.txt", FileName = "comparacao" };
        if (picker.ShowDialog(this) != true) return;
        var button = (Button)sender;
        button.IsEnabled = false;
        try { await SaveReportAsync(picker.FileName); }
        catch (OperationCanceledException) when (_closing || !IsVisible) { }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Salvar relatório"); }
        finally { button.IsEnabled = true; }
    }

    internal Task SaveReportAsync(string destination)
    {
        destination = Path.GetFullPath(destination);
        if (new[] { _source, _publicSource, _other }.Any(p => Path.GetFullPath(p).Equals(destination, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Escolha um nome diferente dos arquivos comparados.");
        var header = new List<string> { CurrentName.Text, OtherName.Text, $"{_report.ChangedPageCount} página(s) com alterações." };
        if (_report.Ranges?.RecognitionLanguage is { } language) header.Add($"Texto reconhecido por OCR local · {language.Title}");
        var token = _cancel.Token;
        return _saving = Task.Run(() =>
        {
            var staged = Path.Combine(Path.GetDirectoryName(destination)!, $".comparacao-{Guid.NewGuid():N}.tmp");
            try
            {
                var sections=new List<(string Page,List<string> Lines)>();
                var service=new PdfiumDocumentService();
                using var left=service.Open(_source);
                using var right=service.Open(_other);
                foreach (var page in _report.Pages.Where(p => p.HasChanges))
                {
                    token.ThrowIfCancellationRequested();
                    var kinds=_categoryCache.TryGetValue(page,out var cached) ? cached : Render(page,left,right,token).Present;
                    var lines=new List<string>();
                    if (page.OtherChange!=null) lines.Add(page.OtherChange);
                    lines.AddRange(KindNames.Where(p => (kinds&p.Kind)!=0).Select(p => p.Label));
                    lines.AddRange(page.RemovedLines.Select(line => "Documento atual · "+line));
                    lines.AddRange(page.AddedLines.Select(line => "Arquivo comparado · "+line));
                    lines.AddRange(page.RemovedNotes.Select(n => "Documento atual · "+n.Description));
                    lines.AddRange(page.AddedNotes.Select(n => "Arquivo comparado · "+n.Description));
                    sections.Add((page.PageLabel,lines));
                }
                if (Path.GetExtension(destination).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var folder = Directory.CreateTempSubdirectory("pdfstudio-comparacao-");
                    try
                    {
                        var html = new XElement("body", new XElement("h1", "Comparação de documentos"),
                            header.Select(line => new XElement("p", line)));
                        foreach (var section in sections)
                        {
                            html.Add(new XElement("h2",section.Page));
                            html.Add(section.Lines.Select(line => new XElement("p",line)));
                        }
                        if (sections.Count==0) html.Add(new XElement("p",_report.Summary));
                        var file = Path.Combine(folder.FullName, "relatorio.html");
                        File.WriteAllText(file, "<html><head><meta charset=\"utf-8\"></head>" + html + "</html>");
                        var result = new PDFStudio.Office.LibreOfficeConverter().ConvertToPdf(file, staged, token);
                        if (!result.Success) throw new IOException(result.FailureReason);
                    }
                    finally { folder.Delete(true); }
                }
                else File.WriteAllLines(staged,header.Concat(sections.Count==0 ? [_report.Summary] :
                    sections.SelectMany(s => s.Lines.Prepend(s.Page))));
                token.ThrowIfCancellationRequested();
                File.Move(staged, destination, true);
            }
            finally { File.Delete(staged); }
        }, token);
    }

    private async void FinishLoading(object? sender, CancelEventArgs e)
    {
        if (_loading.IsCompleted && _saving.IsCompleted) { _cancel.Cancel(); return; }
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _cancel.Cancel();
        await Task.WhenAll(_loading,_saving).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        await Dispatcher.InvokeAsync(Close);
    }
}
