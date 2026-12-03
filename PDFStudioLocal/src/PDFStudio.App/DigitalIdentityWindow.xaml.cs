using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Core.Signatures;

namespace PDFStudio.App;

public partial class DigitalIdentityWindow : Window
{
    private bool _saving;
    internal string? IdentityPath { get; private set; }

    public DigitalIdentityWindow(string? source)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        if (!string.IsNullOrWhiteSpace(source)) SourceFile.Text = source;
        UpdateMode();
        Closing += (_, e) => { if (_saving) e.Cancel = true; };
        Closed += (_, _) => { Secret.Clear(); ConfirmSecret.Clear(); };
    }

    private bool Creating => Mode.SelectedIndex == 0;
    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) UpdateMode();
    }
    private void UpdateMode()
    {
        NewIdentity.Visibility = ConfirmPanel.Visibility = Creating ? Visibility.Visible : Visibility.Collapsed;
        ExistingIdentity.Visibility = Creating ? Visibility.Collapsed : Visibility.Visible;
        Save.Content = Creating ? "Criar PFX…" : "Exportar CER…";
        Feedback.Text = Creating ? "O PFX guarda seu certificado e sua chave privada."
            : "O arquivo CER pode ser compartilhado para verificar suas assinaturas.";
        Secret.Clear();
        ConfirmSecret.Clear();
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var select = new OpenFileDialog { Filter = "Identidade digital|*.pfx;*.p12" };
        if (select.ShowDialog(this) == true) SourceFile.Text = select.FileName;
    }

    private async void SaveFile(object sender, RoutedEventArgs e)
    {
        if (!ValidateFields()) return;
        var dialog = new SaveFileDialog { Filter = Creating ? "Identidade digital (*.pfx)|*.pfx" : "Certificado público (*.cer)|*.cer",
            DefaultExt = Creating ? ".pfx" : ".cer", FileName = Creating ? "Identidade" : Path.GetFileNameWithoutExtension(SourceFile.Text) };
        if (dialog.ShowDialog(this) == true) await SaveToAsync(dialog.FileName);
    }

    private bool ValidateFields()
    {
        if (_saving) return false;
        if (Creating && string.IsNullOrWhiteSpace(Holder.Text))
            Feedback.Text = "Informe o nome que deve aparecer no certificado.";
        else if (Creating && (Secret.Password.Length == 0 || Secret.Password != ConfirmSecret.Password))
            Feedback.Text = "Informe uma senha e repita a mesma senha na confirmação.";
        else if (!Creating && !File.Exists(SourceFile.Text))
            Feedback.Text = "Escolha o arquivo PFX ou P12 da identidade.";
        else return true;
        return false;
    }

    internal async Task<bool> SaveToAsync(string path)
    {
        if (!ValidateFields()) return false;
        bool create = Creating;
        string holder = Holder.Text.Trim(), source = SourceFile.Text, password = Secret.Password;
        IsEnabled = false;
        _saving = true;
        try
        {
            await Task.Run(() =>
            {
                if (create) PdfDigitalSigner.CreateSelfSignedPfx(holder, password, path);
                else PdfDigitalSigner.ExportPublicCertificate(source, password, path);
            });
            IdentityPath = create ? path : source;
            SourceFile.Text = IdentityPath;
            Feedback.Text = $"Arquivo salvo em {path}";
            Secret.Clear();
            ConfirmSecret.Clear();
            return true;
        }
        catch (Exception ex) { Feedback.Text = ex.Message; return false; }
        finally { _saving = false; IsEnabled = true; }
    }
}
