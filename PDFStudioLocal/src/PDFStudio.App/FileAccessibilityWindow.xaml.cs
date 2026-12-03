using System.IO;
using System.Windows;
using PDFStudio.Core.Pdf;
using PDFStudio.Rendering;

namespace PDFStudio.App;

internal partial class FileAccessibilityWindow : Window
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly string _path;
    internal Task CurrentWork { get; private set; } = Task.CompletedTask;

    internal FileAccessibilityWindow(string path)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .90);
        _path = Path.GetFullPath(path);
        Title = $"Verificar acessibilidade · {Path.GetFileName(_path)}";
        FileLabel.Text = _path;
        Loaded += Check;
        Closed += async (_, _) =>
        {
            _cancel.Cancel();
            Password.Clear();
            await CurrentWork;
            _cancel.Dispose();
        };
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void Check(object sender, RoutedEventArgs e)
    {
        Loaded -= Check;
        if (CurrentWork.IsCompleted) CurrentWork = CheckAsync();
    }

    private async Task CheckAsync()
    {
        Report.Clear();
        Status.Text = "Verificando o arquivo…";
        VerifyButton.IsEnabled = Pages.IsEnabled = Password.IsEnabled = false;
        try
        {
            var audit = await PdfAccessibilityAudit.CheckFileAsync(_path, Password.Password, Pages.Text, _cancel.Token);
            _cancel.Token.ThrowIfCancellationRequested();
            Report.Text = TaggedPdfWindow.FormatReport(audit.Report);
            Status.Text = TaggedPdfWindow.FormatCounts(audit.Report);
        }
        catch (PdfPasswordException)
        {
            Status.Text = PasswordRow.IsVisible ? "A senha não foi aceita. Tente novamente." : "Informe a senha para verificar o arquivo.";
            Password.Clear();
            PasswordRow.Visibility = Visibility.Visible;
            Password.IsEnabled = true;
            Password.Focus();
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { VerifyButton.IsEnabled = Pages.IsEnabled = Password.IsEnabled = true; }
    }
}
