using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using Microsoft.Win32;
using PDFStudio.Core.Security;
using PDFStudio.Security;

namespace PDFStudio.App;

public partial class CertificateSecurityWindow : Window
{
    internal sealed class RecipientRow
    {
        public RecipientRow(X509Certificate2 certificate, PdfPermissions permissions)
        {
            Certificate = certificate;
            Subject = certificate.GetNameInfo(X509NameType.SimpleName, false);
            AllowPrint = permissions.Imprimir;
            AllowCopy = permissions.Copiar;
            AllowEdit = permissions.Editar;
            AllowFillForms = permissions.PreencherFormulario;
        }

        public X509Certificate2 Certificate { get; }
        public string Subject { get; }
        public bool AllowPrint { get; set; }
        public bool AllowCopy { get; set; }
        public bool AllowEdit { get; set; }
        public bool AllowFillForms { get; set; }

        public PublicKeyRecipient ToRecipient() =>
            new(Certificate, new PdfPermissions(AllowPrint, AllowCopy, AllowEdit, AllowFillForms));
    }

    private readonly string _source;
    private readonly Func<string, string?>? _chooseDestination;
    private readonly ObservableCollection<RecipientRow> _recipients = [];

    internal PublicKeyDecryptResult? LastDecryptResult { get; private set; }

    internal CertificateSecurityWindow(string source, Func<string, string?>? chooseDestination = null)
    {
        InitializeComponent();
        _source = Path.GetFullPath(source);
        _chooseDestination = chooseDestination;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.90);

        RecipientsList.ItemsSource = _recipients;
        UnlockPdfPathBox.Text = _source;
        Closed += (_, _) =>
        {
            foreach (var r in _recipients)
                r.Certificate.Dispose();
        };
    }

    internal void AddRecipient(X509Certificate2 certificate, PdfPermissions permissions)
    {
        var copy = X509CertificateLoader.LoadCertificate(certificate.RawData);
        _recipients.Add(new RecipientRow(copy, permissions));
        StatusText.Text = $"{_recipients.Count} destinatário(s) adicionado(s).";
    }

    private void AddRecipientClick(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog
        {
            Title = "Selecionar certificado do destinatário",
            Filter = "Certificados|*.cer;*.crt;*.der;*.pfx;*.p12"
        };
        if (open.ShowDialog(this) != true) return;
        try
        {
            var cert = X509CertificateLoader.LoadCertificateFromFile(open.FileName);
            AddRecipient(cert, PdfPermissions.Padrao);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    internal int ImportRecipientsFromDirectory(IRecipientDirectoryClient client, string query, PdfPermissions? permissions = null)
    {
        var matches = client.Search(query);
        foreach (var recipient in matches)
            AddRecipient(recipient.Certificate, permissions ?? PdfPermissions.Padrao);
        if (matches.Count == 0)
            StatusText.Text = "Nenhum destinatário encontrado no diretório para a consulta informada.";
        return matches.Count;
    }

    private void ImportDirectoryClick(object sender, RoutedEventArgs e)
    {
        var open = new OpenFileDialog
        {
            Title = "Importar diretório LDAP / LDIF de destinatários",
            Filter = "LDIF (*.ldif)|*.ldif|Todos os arquivos (*.*)|*.*"
        };
        if (open.ShowDialog(this) != true) return;
        try
        {
            var dir = LdifRecipientDirectory.FromFile(open.FileName);
            int count = ImportRecipientsFromDirectory(dir, "*");
            StatusText.Text = $"{count} certificado(s) importado(s) do diretório LDIF.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void EncryptCopyClick(object sender, RoutedEventArgs e)
    {
        if (_recipients.Count == 0)
        {
            StatusText.Text = "Adicione ao menos um certificado de destinatário.";
            return;
        }

        var suggested = Path.Combine(
            Path.GetDirectoryName(_source) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(_source) + "-certificados.pdf");
        string? destination = _chooseDestination is not null
            ? _chooseDestination(suggested)
            : AskSave(suggested, "Salvar cópia protegida por certificados");
        if (string.IsNullOrWhiteSpace(destination)) return;

        try
        {
            var list = _recipients.Select(r => r.ToRecipient()).ToArray();
            PublicKeyPdfSecurity.EncryptForRecipients(_source, destination, list, EncryptMetadataCheck.IsChecked == true);
            UnlockPdfPathBox.Text = destination;
            StatusText.Text = $"PDF protegido por chave pública salvo em {Path.GetFileName(destination)} ({list.Length} destinatário(s)).";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void UnlockClick(object sender, RoutedEventArgs e) =>
        UnlockWithCertificate(UnlockPdfPathBox.Text, UnlockPfxPathBox.Text, UnlockPasswordBox.Password);

    internal void UnlockWithCertificate(string encryptedPdfPath, string pfxPath, string? password, X509Certificate2? inMemoryCert = null)
    {
        var suggested = Path.Combine(
            Path.GetDirectoryName(encryptedPdfPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetFileNameWithoutExtension(encryptedPdfPath) + "-desbloqueado.pdf");
        string? destination = _chooseDestination is not null
            ? _chooseDestination(suggested)
            : AskSave(suggested, "Salvar cópia descriptografada");
        if (string.IsNullOrWhiteSpace(destination)) return;

        X509Certificate2? loadedFromDisk = null;
        try
        {
            var cert = inMemoryCert ?? (loadedFromDisk = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, password, X509KeyStorageFlags.Exportable));
            var res = PublicKeyPdfSecurity.DecryptForRecipient(encryptedPdfPath, destination, cert);
            LastDecryptResult = res;
            if (res.Success && res.GrantedPermissions is { } p)
            {
                StatusText.Text = $"{res.Message} Permissões: Imprimir={p.Imprimir}, Copiar={p.Copiar}, Editar={p.Editar}, Formulários={p.PreencherFormulario}.";
            }
            else
            {
                StatusText.Text = res.Message;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            loadedFromDisk?.Dispose();
        }
    }

    private string? AskSave(string suggested, string title)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = "Documento PDF|*.pdf",
            FileName = Path.GetFileName(suggested),
            InitialDirectory = Path.GetDirectoryName(suggested)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
