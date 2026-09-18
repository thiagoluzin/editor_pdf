using System.Windows;
using System.Windows.Controls;

namespace PDFStudio.UI.Merge;

/// <summary>
/// Tela CRIAR PDF. Só a ponte com a view — a lista e o pipeline estão em
/// <see cref="CreatePdfViewModel"/>.
/// </summary>
public partial class CreatePdfPanel : UserControl
{
    public CreatePdfPanel()
    {
        InitializeComponent();
    }

    private CreatePdfViewModel? ViewModel => DataContext as CreatePdfViewModel;

    /// <summary>
    /// Aceita arquivos arrastados do Explorer.
    /// </summary>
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

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] arquivos)
        {
            return;
        }

        ViewModel.AddFiles(arquivos);
        e.Handled = true;
    }
}
