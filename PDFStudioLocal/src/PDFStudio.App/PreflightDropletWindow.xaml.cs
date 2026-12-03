using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Compliance;

namespace PDFStudio.App;

public partial class PreflightDropletWindow : Window
{
    internal PreflightDropletBatchResult? LastBatchResult { get; private set; }

    public PreflightDropletWindow()
    {
        InitializeComponent();
        ProfileChoice.ItemsSource = PreflightDroplet.SupportedProfiles;
        ProfileChoice.SelectedItem = "PDF/E-1";
    }

    internal PreflightDropletConfig BuildConfig() => new(
        "droplet-" + Guid.NewGuid().ToString("N")[..8],
        DropletNameBox.Text.Trim(),
        ProfileChoice.SelectedItem as string ?? "PDF/E-1",
        string.IsNullOrWhiteSpace(SuccessFolderBox.Text) ? null : SuccessFolderBox.Text.Trim(),
        string.IsNullOrWhiteSpace(ErrorFolderBox.Text) ? null : ErrorFolderBox.Text.Trim(),
        IncludeSubfolders: IncludeSubfoldersCheck.IsChecked == true,
        WriteJsonReport: WriteReportCheck.IsChecked == true);

    internal async Task<PreflightDropletBatchResult> RunDropletAsync(CancellationToken ct = default)
    {
        var config = BuildConfig();
        var batch = await PreflightDroplet.RunFolderAsync(config, InputFolderBox.Text.Trim(), ct);
        LastBatchResult = batch;
        ResultsList.ItemsSource = batch.Files.Select(f =>
            f.Passed
                ? $"[APROVADO] {Path.GetFileName(f.SourceFile)} → {Path.GetFileName(f.OutputFile ?? "")}"
                : $"[REPROVADO] {Path.GetFileName(f.SourceFile)} · {string.Join("; ", f.Issues)}")
            .ToArray();
        SummaryText.Text =
            $"{batch.Profile}: {batch.TotalFiles} arquivo(s) analisado(s) · {batch.PassedCount} aprovado(s), {batch.FailedCount} reprovado(s).";
        return batch;
    }

    private void BrowseInputClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Selecionar pasta de entrada" };
        if (dialog.ShowDialog(this) == true) InputFolderBox.Text = dialog.FolderName;
    }

    private void BrowseSuccessClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Selecionar pasta de aprovados" };
        if (dialog.ShowDialog(this) == true) SuccessFolderBox.Text = dialog.FolderName;
    }

    private void BrowseErrorClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Selecionar pasta de reprovados" };
        if (dialog.ShowDialog(this) == true) ErrorFolderBox.Text = dialog.FolderName;
    }

    private async void RunDropletClick(object sender, RoutedEventArgs e)
    {
        RunDropletButton.IsEnabled = false;
        try { await RunDropletAsync(); }
        catch (Exception ex) { SummaryText.Text = ex.Message; }
        finally { RunDropletButton.IsEnabled = true; }
    }

    private void SaveDropletClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Salvar configuração de droplet",
            Filter = "Droplet de preflight (*.pdfdroplet)|*.pdfdroplet",
            FileName = "preflight.pdfdroplet"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            PreflightDroplet.Save(dialog.FileName, BuildConfig());
            SummaryText.Text = $"Droplet salvo em {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex) { SummaryText.Text = ex.Message; }
    }

    private void LoadDropletClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir configuração de droplet",
            Filter = "Droplet de preflight (*.pdfdroplet)|*.pdfdroplet"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var cfg = PreflightDroplet.Load(dialog.FileName);
            DropletNameBox.Text = cfg.Name;
            ProfileChoice.SelectedItem = cfg.Profile;
            SuccessFolderBox.Text = cfg.SuccessFolder ?? "";
            ErrorFolderBox.Text = cfg.ErrorFolder ?? "";
            IncludeSubfoldersCheck.IsChecked = cfg.IncludeSubfolders;
            WriteReportCheck.IsChecked = cfg.WriteJsonReport;
            SummaryText.Text = $"Droplet «{cfg.Name}» carregado.";
        }
        catch (Exception ex) { SummaryText.Text = ex.Message; }
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}
