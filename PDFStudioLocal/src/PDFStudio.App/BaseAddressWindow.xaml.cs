using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

internal partial class BaseAddressWindow : Window
{
    public BaseAddressWindow(string? current)
    {
        InitializeComponent();
        Address.Text = current ?? "";
        UpdateHint();
        Loaded += (_, _) => { Address.Focus(); Address.SelectAll(); };
    }

    private void ValidateAddress(object sender, TextChangedEventArgs e) => UpdateHint();
    private void UpdateHint()
    {
        if (Apply is null) return;
        var value = Address.Text.Trim();
        Apply.IsEnabled = PdfBaseAddress.IsValid(value);
        Hint.Text = value.Length == 0 ? "Deixe em branco para remover o endereço base." :
            Apply.IsEnabled ? "Exemplo de destino para manual.pdf: " + new Uri(new Uri(value), "manual.pdf").AbsoluteUri :
            "Digite um endereço completo que comece com https:// ou http://.";
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
