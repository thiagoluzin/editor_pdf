using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace PDFStudio.App;

internal partial class AboutWindow : Window
{
    private readonly Action<string> _copy;
    public AboutWindow(Action<string>? copy = null)
    {
        InitializeComponent();
        _copy = copy ?? Clipboard.SetText;
        var assembly = typeof(MainWindow).Assembly;
        string version = FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion ?? assembly.GetName().Version!.ToString();
        Details.Text = string.Join(Environment.NewLine, $"Versão {version} ({RuntimeInformation.ProcessArchitecture})",
            $"Identificador da compilação: {assembly.ManifestModule.ModuleVersionId:D}", $"Pasta: {Path.GetDirectoryName(assembly.Location)}");
    }

    private void CopyDetails(object sender, RoutedEventArgs e)
    {
        try { _copy("FolioForge" + Environment.NewLine + Details.Text); Feedback.Text = "Dados da versão copiados."; }
        catch (COMException) { Feedback.Text = "A área de transferência está ocupada. Tente novamente."; }
    }
    private void CloseDialog(object sender, RoutedEventArgs e) => Close();
}
