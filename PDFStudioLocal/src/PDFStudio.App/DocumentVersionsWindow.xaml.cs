using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.App.ViewModels;
using PDFStudio.Storage;

namespace PDFStudio.App;

public partial class DocumentVersionsWindow : Window
{
    private readonly MainViewModel _model;
    private readonly DocumentVersions _store;
    private readonly string _document;
    private bool _busy;

    internal DocumentVersionsWindow(MainViewModel model)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        _model = model;
        _document = model.Viewer!.FilePath;
        _store = new DocumentVersions(_document);
        Title += " · " + Path.GetFileName(_document);
        Loaded += async (_, _) => await Operation(() => Refresh());
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
    }
    private async Task Refresh(Guid? selected = null)
    {
        var all = await Task.Run(_store.List);
        Versions.ItemsSource = all;
        Versions.SelectedItem = all.FirstOrDefault(v => v.Id == selected) ?? all.FirstOrDefault();
        RefreshActions();
        Status.Text = all.Count == 0 ? "Nenhuma versão guardada para este arquivo." : string.Empty;
    }
    private void Selected(object sender, SelectionChangedEventArgs e) =>
        RestoreButton.IsEnabled = ExportButton.IsEnabled = DeleteButton.IsEnabled = Versions.SelectedItem is DocumentVersion;

    private void RefreshActions()
    {
        History.ItemsSource = _model.ReadUndoHistory();
        if (History.Items.Count > 0) History.SelectedIndex = 0;
        RedoButton.IsEnabled = _model.RedoCommand.CanExecute(null);
    }
    private async void UndoToSelection(object sender, RoutedEventArgs e) => await Operation(async () =>
    {
        await _model.UndoThroughAsync(History.SelectedIndex + 1);
        RefreshActions();
    });
    private async void RedoStep(object sender, RoutedEventArgs e) => await Operation(async () =>
    {
        await _model.RedoCommand.ExecuteAsync(null);
        RefreshActions();
    });

    private async Task Operation(Func<Task> operation)
    {
        if (_busy) return;
        _busy = true;
        IsEnabled = false;
        try { await operation(); }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { _busy = false; IsEnabled = true; }
    }
    private async void Capture(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(VersionName.Text)) { Status.Text = "Digite um nome para esta versão."; VersionName.Focus(); return; }
        await Operation(async () =>
        {
            if (await _model.SaveNamedVersionAsync(_store, VersionName.Text, default) is not { } version) return;
            await Refresh(version.Id);
            VersionName.Clear();
            Status.Text = "Versão guardada.";
        });
    }
    private async void Restore(object sender, RoutedEventArgs e)
    {
        if (Versions.SelectedItem is not DocumentVersion version) return;
        bool restored = false;
        await Operation(async () => { restored = await _model.RestoreNamedVersionAsync(_store, version, default); });
        if (restored) DialogResult = true;
    }
    private async void Export(object sender, RoutedEventArgs e)
    {
        if (Versions.SelectedItem is not DocumentVersion version) return;
        var save = new SaveFileDialog { Filter = "Documento PDF|*.pdf", DefaultExt = ".pdf",
            FileName = Path.GetFileNameWithoutExtension(_document) + " - versão.pdf" };
        if (save.ShowDialog(this) != true) return;
        if (string.Equals(Path.GetFullPath(save.FileName), Path.GetFullPath(_document), StringComparison.OrdinalIgnoreCase))
        { Status.Text = "Para substituir o documento aberto, use Restaurar no editor e depois Salvar."; return; }
        await Operation(async () =>
        {
            await _store.ExtractAsync(version.Id, save.FileName, default);
            Status.Text = $"Cópia exportada para {save.FileName}";
        });
    }
    private async void Remove(object sender, RoutedEventArgs e)
    {
        if (Versions.SelectedItem is not DocumentVersion version || MessageBox.Show(this,
            $"Excluir a versão guardada “{version.Name}”?", "Versões guardadas", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Operation(async () => { _store.Delete(version.Id); await Refresh(); });
    }
}
