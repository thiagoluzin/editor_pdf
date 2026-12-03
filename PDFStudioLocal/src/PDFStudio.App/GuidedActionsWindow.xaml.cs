using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

internal partial class GuidedActionsWindow : Window
{
    internal sealed record Entry(string? Path, GuidedAction Action)
    {
        public string Name => Action.Name;
    }
    internal sealed record Job(string Source, string Result = "");
    private const string Filter = "Ação do PDF Studio (*.pdfacao)|*.pdfacao";
    private readonly string _library;
    private readonly ObservableCollection<Job> _jobs = [];
    private CancellationTokenSource? _cancel;
    private bool _closeAfterRun;
    private Entry? Selected => Actions.SelectedItem as Entry;

    internal GuidedActionsWindow(string? library = null, string? initialActionName = null)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .9);
        _library = library ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PDFStudioLocal", "acoes");
        Files.ItemsSource = _jobs;
        Reload(selectedName: initialActionName);
    }

    private void Reload(string? selectedPath = null, string? selectedName = null)
    {
        var entries = GuidedAction.BuiltIns.Select(a => new Entry(null, a)).ToList();
        if (Directory.Exists(_library))
            foreach (string path in Directory.EnumerateFiles(_library, "*.pdfacao").OrderBy(p => p))
            {
                try { entries.Add(new(path, GuidedAction.Read(path))); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
                { Status.Text = $"Falha ao abrir {Path.GetFileName(path)}. {ex.Message}"; }
            }
        Actions.ItemsSource = entries;
        Actions.SelectedItem = entries.FirstOrDefault(e => selectedPath is not null && e.Path == selectedPath)
            ?? entries.FirstOrDefault(e => selectedName is not null && string.Equals(e.Name, selectedName, StringComparison.OrdinalIgnoreCase))
            ?? entries[0];
    }

    private void SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Selected is not { } entry) return;
        Edit.IsEnabled = Remove.IsEnabled = entry.Path != null;
        Sequence.Text = string.Join(" → ", entry.Action.Steps.Select(s => GuidedAction.Types.First(t => t.Id == s.Step).Label));
    }

    internal void Store(GuidedAction action, Entry? previous = null)
    {
        action.Validate();
        Directory.CreateDirectory(_library);
        using var gate = new FileStream(Path.Combine(_library, ".editar"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        EnsureCurrent(previous);
        Reload(previous?.Path);
        if (Actions.Items.Cast<Entry>().Any(e => e.Path != previous?.Path && string.Equals(e.Name, action.Name, StringComparison.CurrentCultureIgnoreCase)) ||
            GuidedAction.BuiltIns.Any(a => string.Equals(a.Name, action.Name, StringComparison.CurrentCultureIgnoreCase)))
            throw new InvalidDataException("Já existe uma ação com esse nome.");
        string path = previous?.Path ?? Path.Combine(_library, Guid.NewGuid().ToString("N") + ".pdfacao");
        action.Write(path, previous != null);
        Reload(path);
    }
    private static void EnsureCurrent(Entry? entry)
    {
        if (entry == null) return;
        if (entry.Path == null) throw new InvalidOperationException("Duplique a ação incorporada para editá-la.");
        var stored = GuidedAction.Read(entry.Path);
        if (stored.Name != entry.Name || !stored.Steps.SequenceEqual(entry.Action.Steps))
            throw new IOException("A ação mudou em outra janela. Reabra a lista para carregar a alteração.");
    }
    private void EditCopy(GuidedAction initial, Entry? previous)
    {
        var editor = new GuidedActionEditor(initial, action => Store(action, previous)) { Owner = this };
        editor.ShowDialog();
    }
    private void NewAction(object sender, RoutedEventArgs e) => EditCopy(new("", []), null);
    private void EditAction(object sender, RoutedEventArgs e) { if (Selected is { Path: not null } entry) EditCopy(entry.Action, entry); }
    private void DuplicateAction(object sender, RoutedEventArgs e)
    { if (Selected is { } entry) EditCopy(entry.Action with { Name = entry.Name + " (cópia)" }, null); }
    private void DeleteAction(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Path: not null } entry ||
            MessageBox.Show(this, $"Excluir a ação «{entry.Name}»?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        FileOperation(() => Delete(entry));
    }
    internal void Delete(Entry entry)
    {
        using var gate = new FileStream(Path.Combine(_library, ".editar"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        EnsureCurrent(entry);
        File.Delete(entry.Path!);
        Reload();
    }
    private void FileOperation(Action operation)
    {
        try { Status.Text = ""; operation(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException)
        { Status.Text = ex.Message; }
    }
    private void Import(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Filter };
        if (dialog.ShowDialog(this) == true) FileOperation(() => EditCopy(GuidedAction.Read(dialog.FileName), null));
    }
    private void Export(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry) return;
        var dialog = new SaveFileDialog { Filter = Filter, DefaultExt = ".pdfacao", FileName = "acao.pdfacao" };
        if (dialog.ShowDialog(this) == true) FileOperation(() => entry.Action.Write(dialog.FileName, true));
    }
    internal void AddInputs(IEnumerable<string> paths)
    {
        var known = _jobs.Select(j => j.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Select(Path.GetFullPath))
            if (known.Add(path)) _jobs.Add(new(path));
    }
    private void AddFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "PDF|*.pdf", Multiselect = true };
        if (dialog.ShowDialog(this) == true) AddInputs(dialog.FileNames);
    }
    private void RemoveFile(object sender, RoutedEventArgs e) { if (Files.SelectedItem is Job job) _jobs.Remove(job); }
    private void PickFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Salvar cópias processadas em" };
        if (picker.ShowDialog(this) == true) Destination.Text = picker.FolderName;
    }
    private async void RunClick(object sender, RoutedEventArgs e) => await RunAsync();
    private void StopClick(object sender, RoutedEventArgs e) => _cancel?.Cancel();
    private Task<string?> AskAsync(string source, GuidedStep step, CancellationToken token) => Dispatcher.InvokeAsync(() =>
    {
        token.ThrowIfCancellationRequested();
        var dialog = new GuidedStepPrompt(source, step) { Owner = this };
        using var registration = token.Register(() => Dispatcher.BeginInvoke(new Action(() => { if (dialog.IsVisible) dialog.Close(); })));
        bool accepted = dialog.ShowDialog() == true;
        if (dialog.StopBatch) _cancel?.Cancel();
        return accepted ? dialog.Answer.Text : null;
    }, System.Windows.Threading.DispatcherPriority.Normal, token).Task;
    internal async Task RunAsync()
    {
        if (_cancel != null || Selected is not { } entry) return;
        string folder = Destination.Text.Trim();
        if (_jobs.Count == 0 || !Directory.Exists(folder)) { Status.Text = "Adicione os PDFs e escolha uma pasta de destino."; return; }
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        Settings.IsEnabled = Run.IsEnabled = false;
        Stop.IsEnabled = true;
        int completed = 0, failed = 0, skipped = 0;
        try
        {
            for (int i = 0; i < _jobs.Count; i++) _jobs[i] = _jobs[i] with { Result = "Aguardando" };
            for (int i = 0; i < _jobs.Count; i++)
            {
                cancel.Token.ThrowIfCancellationRequested();
                var job = _jobs[i];
                Status.Text = $"Processando {i + 1} de {_jobs.Count} · {Path.GetFileName(job.Source)}";
                try
                {
                    string output = await entry.Action.ApplyToCopyAsync(job.Source, folder, cancel.Token,
                        (step, token) => AskAsync(job.Source, step, token));
                    _jobs[i] = job with { Result = output };
                    completed++;
                }
                catch (GuidedFileSkippedException) { _jobs[i] = job with { Result = "Pulado" }; skipped++; }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { _jobs[i] = job with { Result = "Falha · " + ex.Message }; failed++; }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        finally
        {
            if (cancel.IsCancellationRequested)
                for (int i = 0; i < _jobs.Count; i++) if (_jobs[i].Result == "Aguardando") _jobs[i] = _jobs[i] with { Result = "Cancelado" };
            Status.Text = $"{completed} cópia(s) gravada(s), {failed} falha(s)." +
                (skipped > 0 ? $" {skipped} arquivo(s) pulado(s)." : "") + (cancel.IsCancellationRequested ? " Execução cancelada." : "");
            _cancel = null;
            Settings.IsEnabled = Run.IsEnabled = true;
            Stop.IsEnabled = false;
            if (_closeAfterRun) Close();
        }
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_cancel != null) { _closeAfterRun = true; _cancel.Cancel(); e.Cancel = true; }
        base.OnClosing(e);
    }
}
