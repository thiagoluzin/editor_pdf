using System.Windows;
using PDFStudio.UI.Batch;

namespace PDFStudio.App;

/// <summary>
/// Janela modal da tela LOTE (S26). Só hospeda o <see cref="BatchPanel"/>; todo
/// o comportamento está no <see cref="BatchViewModel"/>, que chega via DI.
/// </summary>
public partial class BatchWindow : Window
{
    public BatchWindow(BatchViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();
        DataContext = viewModel;
    }

    /// <summary>
    /// Fecha o view-model: cancela um lote em andamento, libera o portão da
    /// pausa e o <c>CancellationTokenSource</c>. A janela é transient no DI,
    /// então a limpeza é feita aqui, não pelo container.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is BatchViewModel viewModel)
        {
            viewModel.Dispose();
        }

        base.OnClosed(e);
    }
}
