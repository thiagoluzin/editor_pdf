using System.Windows;
using PDFStudio.UI.Merge;

namespace PDFStudio.App;

/// <summary>
/// Janela modal da tela CRIAR PDF (S16). So hospeda o
/// <see cref="CreatePdfPanel"/>; todo o comportamento esta no
/// <see cref="CreatePdfViewModel"/>, que chega via DI.
/// </summary>
public partial class CreatePdfWindow : Window
{
    public CreatePdfWindow(CreatePdfViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();
        DataContext = viewModel;
    }

    /// <summary>
    /// Fecha o view-model: cancela um merge em andamento e libera o
    /// <c>CancellationTokenSource</c>. A janela e transient no DI, entao a
    /// limpeza e feita aqui, nao pelo container.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is CreatePdfViewModel viewModel)
        {
            viewModel.Dispose();
        }

        base.OnClosed(e);
    }
}
