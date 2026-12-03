using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Signatures;
using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static (X509Certificate2 Issuer, X509Certificate2 Leaf) CreateCaAndLeafForSession(string cn)
    {
        var now = DateTimeOffset.UtcNow;
        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest("CN=AC Local Sessao Batch 6", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        caReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caReq.PublicKey, false));
        var issuer = caReq.CreateSelfSigned(now.AddDays(-10), now.AddDays(90));

        using var leafKey = RSA.Create(2048);
        var leafReq = new CertificateRequest($"CN={cn}", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));
        leafReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(leafReq.PublicKey, false));
        Span<byte> serial = stackalloc byte[8];
        RandomNumberGenerator.Fill(serial);
        serial[0] = (byte)((serial[0] & 0x7F) | 0x01);
        using var pub = leafReq.Create(issuer, now.AddDays(-1), now.AddDays(45), serial);
        var leaf = X509CertificateLoader.LoadPkcs12(pub.CopyWithPrivateKey(leafKey).Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
        return (issuer, leaf);
    }

    [Fact]
    public Task PadesLtvAndRevocationDisplayInSignedRevisionsWindow() => Sta(async () =>
    {
        await using var f = new Fixture();
        var (issuer, leaf) = CreateCaAndLeafForSession("Assinatura LTV Sessão");
        using var _1 = issuer;
        using var _2 = leaf;

        var now = DateTimeOffset.UtcNow;
        var crlBuilder = new CertificateRevocationListBuilder();
        byte[] crl = crlBuilder.Build(issuer, new BigInteger(5), now.AddDays(30), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now.AddMinutes(-5));

        using var tsa = new LocalRfc3161TsaServer(now.AddDays(-5), now.AddDays(60))
        {
            TimestampTime = now
        };

        var btPdf = Path.Combine(f.Folder, "bt.pdf");
        var bltaPdf = Path.Combine(f.Folder, "blta.pdf");
        PdfDigitalSigner.SignPdf(
            f.Source, btPdf, leaf,
            reason: "LTV Teste", usePades: true,
            timestampProvider: (sig, hash) => Rfc3161TimestampClient.RequestToken(tsa.Url, sig, hash));
        PdfDigitalSigner.UpgradeToPadesLtv(
            btPdf, bltaPdf,
            new PdfLtvData([issuer.RawData, leaf.RawData], [crl], []),
            archiveTimestampProvider: (docBytes, hash) => Rfc3161TimestampClient.RequestToken(tsa.Url, docBytes, hash));

        var window = new SignedRevisionsWindow(bltaPdf, bltaPdf, "LTV.pdf")
        {
            Left = -16000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (window.Signatures.Items.Count < 2) await Task.Delay(25, timeout.Token);

            var items = window.Signatures.Items.Cast<PdfSignatureVerificationResult>().ToArray();
            var sigItem = Assert.Single(items, r => !r.IsDocumentTimestamp);
            Assert.Equal(PadesConformanceLevel.BLTA, sigItem.PadesLevel);
            Assert.Equal(RevocationStatus.Good, sigItem.RevocationStatus);
            Assert.Contains("PAdES B-LTA", sigItem.StatusSummary);
            Assert.Contains("Revogação:", sigItem.StatusSummary);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task AttachmentOnlyEncryptedPdfOpensWithoutPasswordAndProtectViewModelSupportsEff() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        byte[] secret = Encoding.UTF8.GetBytes("CONTEUDO_ANEXO_EXCLUSIVO_APP");
        var attStream = B($"<< /Type /EmbeddedFile /Subtype /text#2Fplain /Length {secret.Length} >>\nstream\n")
            .Concat(secret).Concat(B("\nendstream")).ToArray();
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(dados.txt) 6 0 R] >> >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B("<< /Length 49 >>\nstream\nBT /F1 12 Tf 36 220 Td (Texto Aberto EFF) Tj ET\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Filespec /F (dados.txt) /UF (dados.txt) /EF << /F 7 0 R >> >>")),
            (7, attStream),
        ]));

        var destination = Path.Combine(f.Folder, "protegido-anexos.pdf");
        var vm = new ProtectPdfViewModel(new PdfProtector(), new PdfUnprotector(), f.Dialogs)
        {
            SourcePath = f.Source,
            DestinationPath = destination,
            EncryptAttachmentsOnly = true
        };

        var result = await vm.ProtectAsync("senha-anexo", "senha-dono");
        Assert.True(result.Sucesso, result.Mensagem);
        Assert.True(result.EstadoFinal?.SomenteAnexosCriptografados);
        Assert.False(result.EstadoFinal?.ExigeSenhaParaAbrir);

        Assert.True(await f.Vm.OpenInNewTabAsync(destination));
        Assert.NotNull(f.Vm.Viewer);
        using var pig = PdfDocument.Open(destination);
        Assert.Contains("Texto Aberto EFF", pig.GetPage(1).Text);
    });

    [Fact]
    public Task WindowScreenshotServiceCapturesWindowAndRegionToPng() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var window = new PDFStudio.App.MainWindow(f.Vm, services)
        {
            Left = -16000, ShowActivated = false, ShowInTaskbar = false, Width = 800, Height = 600
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            var fullPng = Path.Combine(f.Folder, "janela.png");
            var regionPng = Path.Combine(f.Folder, "regiao.png");

            WindowScreenshotService.CaptureWindowToPng(window, fullPng);
            WindowScreenshotService.CaptureWindowToPng(window, regionPng, new Int32Rect(10, 10, 220, 140));

            Assert.True(File.Exists(fullPng));
            Assert.True(File.Exists(regionPng));

            using (var fullStream = File.OpenRead(fullPng))
            {
                var fullDecoder = BitmapDecoder.Create(fullStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Assert.True(fullDecoder.Frames[0].PixelWidth >= 700);
                Assert.True(fullDecoder.Frames[0].PixelHeight >= 500);
            }

            using (var regionStream = File.OpenRead(regionPng))
            {
                var regionDecoder = BitmapDecoder.Create(regionStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Assert.Equal(220, regionDecoder.Frames[0].PixelWidth);
                Assert.Equal(140, regionDecoder.Frames[0].PixelHeight);
            }
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task HelpCheckForUpdatesReportsOfflineVersionStatus() => Sta(async () =>
    {
        await using var f = new Fixture();
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var window = new PDFStudio.App.MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            var offline = window.RunUpdateCheck(Path.Combine(f.Folder, "ausente.json"));
            Assert.False(offline.UpdateAvailable);
            Assert.Contains("offline", offline.Summary, StringComparison.OrdinalIgnoreCase);

            var manifestPath = Path.Combine(f.Folder, "update-manifest.json");
            File.WriteAllText(manifestPath, """{"version":"9.9.0","notes":"Pacote offline de teste"}""");
            var available = window.RunUpdateCheck(manifestPath);
            Assert.True(available.UpdateAvailable);
            Assert.Equal("9.9.0", available.LatestVersion);
            Assert.Equal("Pacote offline de teste", available.ReleaseNotes);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task SignatureSeedValuesEnforceConstraintsThroughAppSigner() => Sta(async () =>
    {
        await using var f = new Fixture();
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "BT /F1 12 Tf 40 700 Td (Campo com Seed Value) Tj ET";
        File.WriteAllBytes(f.Source, SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /Annots [6 0 R] >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Annot /Subtype /Widget /FT /Sig /T (AssinaturaSeed) /Rect [40 600 220 650] /P 3 0 R /F 4 >>")),
        ]));

        var withSeed = Path.Combine(f.Folder, "com-sv.pdf");
        var signed = Path.Combine(f.Folder, "assinado-sv.pdf");
        SignatureSeedValues.WriteToField(f.Source, withSeed, "AssinaturaSeed", new SignatureSeedValue(
            Filter: "Adobe.PPKLite",
            SubFilters: ["ETSI.CAdES.detached"],
            Reasons: ["Conforme contrato"],
            TimestampUrl: "http://127.0.0.1:9000/tsa",
            TimestampRequired: true,
            Flags: 1 | 2 | 16));

        var (_, leaf) = CreateCaAndLeafForSession("Signatário Seed App");
        using var _ = leaf;
        using var tsa = new LocalRfc3161TsaServer(DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(60))
        {
            TimestampTime = DateTimeOffset.UtcNow
        };

        Assert.Throws<InvalidOperationException>(() => PdfDigitalSigner.SignField(
            withSeed, signed, leaf, "AssinaturaSeed", 0, reason: "Motivo diverso", usePades: true,
            timestampProvider: (sig, h) => Rfc3161TimestampClient.RequestToken(tsa.Url, sig, h)));

        PdfDigitalSigner.SignField(
            withSeed, signed, leaf, "AssinaturaSeed", 0, reason: "Conforme contrato", usePades: true,
            timestampProvider: (sig, h) => Rfc3161TimestampClient.RequestToken(tsa.Url, sig, h));

        Assert.True(Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(signed)).IsValid);
    });
}
