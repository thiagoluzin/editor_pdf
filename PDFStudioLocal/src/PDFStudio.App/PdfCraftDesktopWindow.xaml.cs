using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace PDFStudio.App;

public partial class PdfCraftDesktopWindow : Window
{
    private readonly PdfCraftDesktopHost _host = new();
    private readonly string _executable;
    private readonly string? _workingPdf;
    private readonly string? _testControlFile;
    private Process? _process;
    private nint _firstWindow;
    private bool _closeRequested, _finished;
    public string? ResultPath { get; private set; }
    internal bool IsAttached => _host.HasEditor;

    internal PdfCraftDesktopWindow(string executable, string? workingPdf, string? testControlFile = null)
    {
        InitializeComponent();
        _executable = executable;
        _workingPdf = workingPdf;
        AuditFileButton.Visibility = workingPdf == null ? Visibility.Collapsed : Visibility.Visible;
        AuditFileButton.ToolTip = workingPdf;
        _testControlFile = testControlFile;
        Viewport.Child = _host;
        Loaded += Start;
        Closing += BeforeClose;
        Closed += (_, _) => { _host.Dispose(); _process?.Dispose(); };
    }

    internal static string FindDesktop()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "native", "pdfcraft-cli", "pdfcraft.exe");
            if (File.Exists(path) && File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "portable.txt"))) return path;
        }
        throw new FileNotFoundException("O editor desktop do pacote não foi encontrado.");
    }

    internal static void PrepareWorkingCopy(string source, string destination, IEnumerable<string> openPaths)
    {
        string path = Path.GetFullPath(destination);
        if (openPaths.Append(source).Any(p => string.Equals(Path.GetFullPath(p), path, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Escolha um nome diferente dos documentos abertos.");
        string staged = Path.Combine(Path.GetDirectoryName(path)!, $".pdfstudio-{Guid.NewGuid():N}.pdf");
        try { File.Copy(source, staged); File.Move(staged, path, true); }
        finally { File.Delete(staged); }
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        Loaded -= Start;
        try
        {
            var info = new ProcessStartInfo(_executable)
            {
                WorkingDirectory = Path.GetDirectoryName(_executable)!, UseShellExecute = false, CreateNoWindow = true
            };
            info.ArgumentList.Add("--new-window");
            if (_testControlFile is not null)
            {
                info.ArgumentList.Add("--control");
                info.ArgumentList.Add(_testControlFile);
            }
            if (_workingPdf is not null) info.ArgumentList.Add(_workingPdf);
            _process = Process.Start(info) ?? throw new IOException("O editor desktop não iniciou.");
            var child = _process;
            var exited = child.WaitForExitAsync();
            nint failedWindow = 0;
            while (!exited.IsCompleted)
            {
                if (!_host.HasEditor)
                {
                    _firstWindow = PdfCraftDesktopHost.FindEditorWindow(child.Id);
                    if (_firstWindow != 0 && _firstWindow != failedWindow)
                    {
                        try
                        {
                            _host.Attach(_firstWindow);
                            Status.Text = _workingPdf is null ? "PdfCraft desktop" : Path.GetFileName(_workingPdf);
                        }
                        catch (Win32Exception ex)
                        {
                            failedWindow = _firstWindow;
                            Status.Text = $"O editor abriu em uma janela própria. {ex.Message}";
                        }
                        if (_closeRequested) _host.RequestClose(_firstWindow);
                    }
                }
                await Task.WhenAny(exited, Task.Delay(_host.HasEditor ? 500 : 100));
            }
            await exited;
            if (child.ExitCode != 0) throw new IOException($"O editor desktop encerrou com código {child.ExitCode}. Os arquivos salvos continuam no computador.");
            ResultPath ??= _workingPdf;
            _finished = true;
            Close();
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            _finished = _process is null || _process.HasExited;
        }
    }

    private void ReturnClick(object sender, RoutedEventArgs e) => Close();
    private void AuditFile(object sender, RoutedEventArgs e)
    {
        if (_workingPdf != null) new FileAccessibilityWindow(_workingPdf) { Owner = this }.ShowDialog();
    }
    private void ChooseFile(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "PDF para abrir ao voltar", Filter = "PDF|*.pdf", CheckFileExists = true };
        if (picker.ShowDialog(this) == true) { ResultPath = picker.FileName; Close(); }
    }
    private void BeforeClose(object? sender, CancelEventArgs e)
    {
        if (_finished || _process is null || _process.HasExited) return;
        e.Cancel = true;
        _closeRequested = true;
        _host.RequestClose(_firstWindow);
        Status.Text = "Conclua o salvamento no editor para voltar.";
    }
}
