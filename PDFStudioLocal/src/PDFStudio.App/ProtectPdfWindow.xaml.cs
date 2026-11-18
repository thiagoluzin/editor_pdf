using System.Windows;
using PDFStudio.App.ViewModels;

namespace PDFStudio.App;

/// <summary>
/// Janela modal para proteger um PDF com senha/permissões ou remover a senha
/// de um PDF protegido. As senhas ficam apenas nos <c>PasswordBox</c> da tela
/// e são limpas imediatamente após cada execução.
/// </summary>
public partial class ProtectPdfWindow : Window
{
    private readonly ProtectPdfViewModel _viewModel;

    public ProtectPdfWindow(ProtectPdfViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    public void Inicializar(string? sourcePath, bool protectMode = true, bool hasUnsavedEdits = false)
    {
        OpenPasswordBox.Clear();
        OwnerPasswordBox.Clear();
        CurrentPasswordBox.Clear();
        _viewModel.Initialize(sourcePath, protectMode, hasUnsavedEdits);
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e)
    {
        ApplyButton.IsEnabled = false;
        try
        {
            if (_viewModel.IsProtectMode)
            {
                await _viewModel.ProtectAsync(OpenPasswordBox.Password, OwnerPasswordBox.Password);
                OpenPasswordBox.Clear();
                OwnerPasswordBox.Clear();
            }
            else
            {
                await _viewModel.UnprotectAsync(CurrentPasswordBox.Password);
                CurrentPasswordBox.Clear();
            }
        }
        finally
        {
            ApplyButton.IsEnabled = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
