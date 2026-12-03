using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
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

    private void PasswordStrengthChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        var label = box == OpenPasswordBox ? OpenStrength : OwnerStrength;
        if (label is null) return;
        using var password = box.SecurePassword;
        if (password.Length == 0) { label.Text = ""; return; }
        IntPtr characters = Marshal.SecureStringToBSTR(password);
        try
        {
            char At(int index) => (char)Marshal.ReadInt16(characters, 2 * index);
            bool lower = false, upper = false, digit = false, other = false;
            for (int i = 0; i < password.Length; i++)
            {
                char c = At(i);
                if (char.IsLower(c)) lower = true;
                else if (char.IsUpper(c)) upper = true;
                else if (char.IsDigit(c)) digit = true;
                else other = true;
            }
            bool repeated = false;
            for (int period = 1; period <= Math.Min(4, password.Length / 2); period++)
            {
                int i = period;
                while (i < password.Length && At(i) == At(i - period)) i++;
                if (i == password.Length) { repeated = true; break; }
            }
            int groups = (lower ? 1 : 0) + (upper ? 1 : 0) + (digit ? 1 : 0) + (other ? 1 : 0);
            string strength = password.Length < 8 || repeated ? "fraca" :
                password.Length >= 20 || password.Length >= 14 && groups >= 3 ? "forte" : "moderada";
            label.Text = $"Força estimada da senha — {strength}";
        }
        finally { Marshal.ZeroFreeBSTR(characters); }
    }

    public void Inicializar(string? sourcePath, bool protectMode = true, bool hasUnsavedEdits = false, string? currentRevisionPath = null)
    {
        OpenPasswordBox.Clear();
        OwnerPasswordBox.Clear();
        CurrentPasswordBox.Clear();
        _viewModel.Initialize(sourcePath, protectMode, hasUnsavedEdits, currentRevisionPath);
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

    private const string PolicyFilter = "Política de proteção PDF (*.pdfpolitica)|*.pdfpolitica";

    private void OnLoadPolicy(object sender, RoutedEventArgs e) =>
        SelectPolicy(new OpenFileDialog { Filter = PolicyFilter }, _viewModel.LoadPolicy);

    private void OnSavePolicy(object sender, RoutedEventArgs e) =>
        SelectPolicy(new SaveFileDialog { Filter = PolicyFilter, DefaultExt = ".pdfpolitica", FileName = "Política de proteção" }, _viewModel.SavePolicy);

    private void SelectPolicy(FileDialog dialog, Action<string> apply)
    {
        if (dialog.ShowDialog(this) != true) return;
        try { apply(dialog.FileName); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            MessageBox.Show(this, $"Não foi possível usar a política. {ex.Message}", "Política de proteção",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
