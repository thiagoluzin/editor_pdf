using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

public partial class PortfolioWindow : Window
{
    private sealed record PortfolioFile(string FullName, string Folder)
    {
        public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
        public string DisplayPath => Folder.Length == 0 ? Path.GetFileName(FullName) : Folder + "/" + Path.GetFileName(FullName);
    }

    private readonly ObservableCollection<PortfolioFile> _files = [];
    private readonly HashSet<string> _openPaths;
    private readonly CancellationTokenSource _cancel = new();
    private string? _cover;
    private PdfPortfolio.Schema _schema = new([]);
    public string? CreatedPath { get; private set; }

    public PortfolioWindow(IEnumerable<string> openPaths)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.9);
        _openPaths = openPaths.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FileList.ItemsSource = _files;
        Closed += (_, _) => _cancel.Cancel();
    }

    private void AddFiles(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Adicionar arquivos ao portfólio", Multiselect = true };
        if (picker.ShowDialog(this) != true) return;
        var paths = _files.Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in picker.FileNames.Where(paths.Add)) _files.Add(new PortfolioFile(path, ""));
        CreateButton.IsEnabled = _files.Count > 0;
    }
    private async void AddFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Adicionar uma pasta e suas subpastas" };
        if (picker.ShowDialog(this) != true) return;
        var dir = new DirectoryInfo(picker.FolderName);
        IsEnabled = false;
        try
        {
            var existing = _files.Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var found = await Task.Run(() =>
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint };
                var result = new List<PortfolioFile>();
                foreach (var file in dir.EnumerateFiles("*", options))
                {
                    _cancel.Token.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(dir.FullName, file.DirectoryName!);
                    var folder = relative == "." ? dir.Name : Path.Combine(dir.Name, relative);
                    result.Add(new PortfolioFile(file.FullName, folder.Replace('\\', '/')));
                }
                return result;
            });
            foreach (var item in found.OrderBy(i => i.DisplayPath))
                if (existing.Add(item.FullName)) _files.Add(item);
            CreateButton.IsEnabled = _files.Count > 0;
            Status.Text = found.Count == 0 ? "A pasta está vazia." : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { IsEnabled = true; }
    }

    private void RemoveFile(object sender, RoutedEventArgs e)
    {
        foreach (var file in FileList.SelectedItems.Cast<PortfolioFile>().ToArray()) _files.Remove(file);
        CreateButton.IsEnabled = _files.Count > 0;
    }
    private void MakeFirst(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedIndex > 0) _files.Move(FileList.SelectedIndex, 0);
    }
    private void EditFields(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is not PortfolioFile selected) { Status.Text = "Selecione o arquivo cujos campos deseja editar."; return; }
        var editor = new PortfolioFieldsWindow(selected.DisplayPath, _schema, selected.Values) { Owner = this };
        if (editor.ShowDialog() != true) return;
        _schema = editor.Schema;
        var index = _files.IndexOf(selected);
        _files[index] = selected with { Values = editor.Values };
        FileList.SelectedIndex = index;
        Status.Text = "";
    }

    private void ChooseCover(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Escolher capa do portfólio", Filter = "PDF|*.pdf" };
        if (picker.ShowDialog(this) == true) CoverName.Text = _cover = picker.FileName;
    }
    private void ClearCover(object sender, RoutedEventArgs e)
    {
        _cover = null;
        CoverName.Text = "Capa gerada com o índice dos arquivos";
    }
    private async void CreatePortfolio(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "PDF|*.pdf", FileName = "Portfólio.pdf" };
        if (picker.ShowDialog(this) != true) return;
        var path = Path.GetFullPath(picker.FileName);
        if (_openPaths.Contains(path)) { Status.Text = "Escolha um nome diferente dos arquivos abertos."; return; }
        var files = _files.Select(f => new PdfPortfolio.SourceFile(f.FullName, f.Folder) { Values = f.Values }).ToArray();
        var tiles = Tiles.IsChecked == true;
        var cover = _cover;
        Status.Text = "Criando o portfólio…";
        IsEnabled = false;
        try
        {
            await Task.Run(() => PdfPortfolio.CreateOrganized(path, files, cover, tiles, _cancel.Token, _schema.Fields.Count == 0 ? null : _schema));
            if (_cancel.IsCancellationRequested) return;
            CreatedPath = path;
            DialogResult = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { IsEnabled = true; }
    }
}
