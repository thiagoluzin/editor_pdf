using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows.Controls.Primitives;
using PDFStudio.App;
using PDFStudio.Core.Branding;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Installer;
using PDFStudio.Core.Security;
using PDFStudio.Core.Signatures;
using PDFStudio.OCR;
using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static X509Certificate2 CreateSessionCert(string cn, out RSA key)
    {
        key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment,
            false));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(60));
    }

    [Fact]
    public Task CertificateSecurityWindowEncryptsWithPerRecipientPermissionsAndOpensPublicKeyPdf() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string secretPageText = "Documento Secreto PubSec Lote 8";
        string streamBody = $"BT /F1 12 Tf 36 220 Td ({secretPageText}) Tj ET";
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {streamBody.Length} >>\nstream\n{streamBody}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]));

        using var cert1 = CreateSessionCert("Destinatario Admin", out var k1);
        using var cert2 = CreateSessionCert("Destinatario Leitura", out var k2);
        using var _1 = k1;
        using var _2 = k2;

        var encryptedPath = Path.Combine(f.Folder, "pubkey-out.pdf");
        var unlockedPath = Path.Combine(f.Folder, "pubkey-unlocked.pdf");
        var destinations = new Queue<string>([encryptedPath, unlockedPath]);

        var window = new CertificateSecurityWindow(f.Source, _ => destinations.Dequeue())
        {
            Left = -16000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        try
        {
            window.AddRecipient(cert1, PdfPermissions.Padrao);
            window.AddRecipient(cert2, new PdfPermissions(Imprimir: true, Copiar: false, Editar: false, PreencherFormulario: false));
            window.EncryptCopyButton.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));

            Assert.True(File.Exists(encryptedPath));
            Assert.True(PublicKeyPdfSecurity.IsPublicKeyEncrypted(encryptedPath));

            window.UnlockWithCertificate(encryptedPath, "", null, inMemoryCert: cert2);
            Assert.NotNull(window.LastDecryptResult);
            Assert.True(window.LastDecryptResult!.Success);
            Assert.True(window.LastDecryptResult.GrantedPermissions!.Imprimir);
            Assert.False(window.LastDecryptResult.GrantedPermissions.Editar);

            await f.Vm.OpenFileAsync(unlockedPath);
            Assert.NotNull(f.Vm.Viewer);
            using var doc = PdfDocument.Open(unlockedPath);
            Assert.Contains(secretPageText, doc.GetPage(1).Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Pkcs11ExternalTokenSigningVerifiesInSignedRevisionsWindow() => Sta(async () =>
    {
        await using var f = new Fixture();
        using var cert = CreateSessionCert("SmartCard Session User", out var tokenKey);
        using var _ = tokenKey;
        using var publicCert = X509CertificateLoader.LoadCertificate(cert.RawData);

        var signedPath = Path.Combine(f.Folder, "token-assinado.pdf");
        var identity = new Pkcs11SigningIdentity(
            "Token Hardware Mock",
            publicCert,
            (attrs, hashAlg) => tokenKey.SignData(attrs, hashAlg, RSASignaturePadding.Pkcs1));

        Pkcs11PdfSigner.SignPdfWithToken(f.Source, signedPath, identity, reason: "Aprovado por token");

        var window = new SignedRevisionsWindow(signedPath, signedPath, "Token.pdf")
        {
            Left = -16000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (window.Signatures.Items.Count == 0) await Task.Delay(25, timeout.Token);

            var item = Assert.Single(window.Signatures.Items.Cast<PdfSignatureVerificationResult>());
            Assert.True(item.IsValid, item.StatusSummary);
            Assert.Contains("SmartCard Session User", item.SignerName);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public async Task ArlingtonValidationAndPluggableOcrRegistryAndLocalInstallerVerification()
    {
        await using var f = new Fixture();
        var arlingtonReport = ArlingtonPdfValidator.Validate(f.Source);
        Assert.True(arlingtonReport.IsValid, string.Join("; ", arlingtonReport.Findings.Select(x => x.Message)));

        var registry = OcrEngineRegistry.CreateDefault();
        Assert.Contains(registry.ListEngines(), e => e.Id == "rapidocr" && e.IsDefault);
        Assert.Contains(registry.ListEngines(), e => e.Id == "tesseract");

        var publishStub = Path.Combine(f.Folder, "publish");
        var setupOut = Path.Combine(f.Folder, "installer-out");
        Directory.CreateDirectory(publishStub);
        await File.WriteAllTextAsync(Path.Combine(publishStub, "PDFStudio.App.exe"), "stub-exe");
        var zipPath = await LocalAppInstaller.BuildCompactInstallerBundleAsync(
            publishStub,
            setupOut,
            new CustomIconOptions(CustomIconThemeKind.IndigoPro, "PRO"));
        Assert.True(File.Exists(zipPath));
        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Contains(zip.Entries, e => e.FullName.Equals("Instalar-PDFStudioLocal.ps1", StringComparison.OrdinalIgnoreCase));
    }
}
