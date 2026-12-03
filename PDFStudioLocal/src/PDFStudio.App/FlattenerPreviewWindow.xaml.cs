using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Compliance;

namespace PDFStudio.App;

public partial class FlattenerPreviewWindow : Window
{
    private sealed record FindingRow(string Title, string Reason);

    private readonly string _source;
    private readonly Func<string, string?>? _chooseDestination;
    private readonly CancellationTokenSource _cancel = new();
    private Task _work = Task.CompletedTask;
    private bool _closing;

    internal FlattenerPreviewWindow(string source, Func<string, string?>? chooseDestination = null)
    {
        InitializeComponent();
        _source = source;
        _chooseDestination = chooseDestination;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);
        ResolutionChoice.ItemsSource = TransparencyFlattener.SupportedResolutions;
        ResolutionChoice.SelectedItem = 300;
        Loaded += (_, _) => _work = InspectAsync();
        Closing += OnClosing;
        Closed += (_, _) => _cancel.Dispose();
    }

    private async Task InspectAsync()
    {
        SummaryText.Text = "Inspecionando transparências e modos de mesclagem…";
        FlattenCopyButton.IsEnabled = false;
        try
        {
            var report = await Task.Run(() => TransparencyFlattener.Inspect(_source, _cancel.Token), _cancel.Token);
            if (_closing) return;
            FindingsList.ItemsSource = report.Findings.Select(f => new FindingRow(
                f.PageNumber.HasValue ? $"Página {f.PageNumber} · Objeto {f.ObjectId}" : $"Objeto {f.ObjectId}",
                f.Reason)).ToArray();
            SummaryText.Text = report.HasTransparency
                ? $"Foram encontrados {report.TotalTransparentObjects} objeto(s) com transparência em {report.Pages.Count} página(s)."
                : "Nenhuma transparência declarada foi encontrada neste PDF.";
            StatusText.Text = report.HasTransparency
                ? "Pronto para gerar uma cópia PDF 1.3 opaca."
                : "Você ainda pode gerar uma cópia compatível PDF 1.3.";
            FlattenCopyButton.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SummaryText.Text = ex.Message; }
    }

    private void FlattenCopyClick(object sender, RoutedEventArgs e)
    {
        var suggested = Path.Combine(
            Path.GetDirectoryName(_source) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(_source) + "-sem-transparencia.pdf");

        string? dest = _chooseDestination is not null
            ? _chooseDestination(suggested)
            : PromptSavePdf(suggested);
        if (string.IsNullOrWhiteSpace(dest)) return;

        int dpi = ResolutionChoice.SelectedItem is int value ? value : 300;
        _work = FlattenCopyAsync(dest, dpi);
    }

    private string? PromptSavePdf(string suggested)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar cópia com transparências achatadas",
            Filter = "Arquivo PDF|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            InitialDirectory = Path.GetDirectoryName(suggested),
            FileName = Path.GetFileName(suggested)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async Task FlattenCopyAsync(string destination, int dpi)
    {
        FlattenCopyButton.IsEnabled = false;
        ResolutionChoice.IsEnabled = false;
        StatusText.Text = $"Achatando transparências em {dpi} dpi…";
        try
        {
            await TransparencyFlattener.FlattenAsync(_source, destination, dpi, _cancel.Token);
            if (_closing) return;
            StatusText.Text = $"Transparências achatadas e salvas em {Path.GetFileName(destination)}.";
        }
        catch (OperationCanceledException) { StatusText.Text = "Achatamento cancelado."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally
        {
            FlattenCopyButton.IsEnabled = true;
            ResolutionChoice.IsEnabled = true;
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_work.IsCompleted) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _cancel.Cancel();
        await _work;
        Close();
    }
}
