using System.Windows;
using System.Windows.Controls;

namespace PDFStudio.UI.Batch;

/// <summary>
/// Tela LOTE (S26). Só a ponte com a view: o que entra no lote, o que pode
/// começar e o que o relatório diz estão em <see cref="BatchViewModel"/> e, por
/// trás dele, no motor <c>PDFStudio.Batch</c>.
/// </summary>
public partial class BatchPanel : UserControl
{
    public BatchPanel()
    {
        InitializeComponent();
    }

    private BatchViewModel? ViewModel => DataContext as BatchViewModel;

    /// <summary>
    /// Aceita arquivos <b>e pastas</b> arrastados do Explorer.
    /// </summary>
    /// <remarks>
    /// A pasta não é expandida aqui: ela entra na lista como um item e é o
    /// <c>BatchPlanner</c> que a troca pelos PDFs de dentro. Expandir na view
    /// faria a tela e o motor terem opiniões diferentes sobre o que é uma
    /// pasta vazia, uma pasta ilegível e uma pasta com subpasta.
    /// </remarks>
    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (ViewModel is null || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] caminhos)
        {
            return;
        }

        ViewModel.AddFiles(caminhos);
        e.Handled = true;
    }

    /// <summary>
    /// <c>PasswordBox.Password</c> não é uma propriedade de dependência: não dá
    /// para vincular sem colocar a senha numa propriedade pública do controle,
    /// que é justamente o que não se quer num segredo.
    /// </summary>
    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is PasswordBox caixa)
        {
            ViewModel.Senha = caixa.Password;
        }
    }
}
