using System.Windows;

namespace PDFStudio.App;

internal partial class PdfLinkPrompt : Window
{
    internal bool OpenRequested { get; private set; }

    internal PdfLinkPrompt(Uri address, string? origin)
    {
        InitializeComponent();
        Address.Text = address.AbsoluteUri;
        Remember.Visibility = origin is null ? Visibility.Collapsed : Visibility.Visible;
        RememberLabel.Text = $"Lembrar minha escolha para {origin}";
    }

    private void ChooseOpen(object sender, RoutedEventArgs e) { OpenRequested = true; DialogResult = true; }
    private void ChooseBlock(object sender, RoutedEventArgs e) => DialogResult = true;
}
