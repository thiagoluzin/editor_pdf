using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Split;

namespace PDFStudio.App;

internal partial class ExtractPagesWindow : Window
{
    internal string Destination { get; private set; } = "";

    internal ExtractPagesWindow(string documentName, int selected, int total)
    {
        InitializeComponent();
        OutputName.Text = Path.GetFileNameWithoutExtension(documentName) + " - extração";
        PagesSummary.Text = selected == 1 ? "1 página selecionada." : $"{selected} páginas selecionadas.";
        RemovePages.IsEnabled = selected < total;
        if (!RemovePages.IsEnabled) RemovePages.ToolTip = "O documento precisa manter pelo menos uma página.";
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        var name = OutputName.Text.Trim();
        if (name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.Length == 0 || FileNameSanitizer.Sanitize(name) != name)
        {
            Feedback.Text = "Digite um nome de arquivo válido.";
            OutputName.Focus();
            return;
        }
        var folder = new OpenFolderDialog { Title = "Pasta para os PDFs extraídos" };
        if (folder.ShowDialog(this) != true) return;
        Destination = Path.Combine(folder.FolderName, name + ".pdf");
        DialogResult = true;
    }
}
