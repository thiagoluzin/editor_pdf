using System.Windows;
using PDFStudio.UI.Split;

namespace PDFStudio.App;

/// <summary>
/// Janela modal da tela DIVIDIR PDF. Hospeda <see cref="SplitPanel"/> com
/// <see cref="SplitViewModel"/> injetado pelo container.
/// </summary>
public partial class SplitWindow : Window
{
    private readonly SplitViewModel _viewModel;

    public SplitWindow(SplitViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    public void Inicializar(string? sourcePath, string? displayPath = null, bool hasUnsavedEdits = false)
        => _viewModel.Initialize(sourcePath, displayPath, hasUnsavedEdits);

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Dispose();
        base.OnClosed(e);
    }
}
