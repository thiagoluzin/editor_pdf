using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Security;
using PDFStudio.Core.Signatures;
using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using PDFStudio.OCR;
using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch8PublicKeyPkcs11ArlingtonOcrTests
{
    private static X509Certificate2 CreateTestCertificate(string cn, out RSA key)
    {
        key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment,
            false));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(60));
    }

    private static byte[] BuildValidPdf(string label = "Documento Arlington e PubSec")
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string content = $"BT /F1 12 Tf 36 220 Td ({label}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Rotate 90 /Tabs /S /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    private sealed class StubCustomOcrEngine(string tokenText) : IOcrEngine
    {
        public OcrPage Recognize(SKBitmap page, PreprocessOptions? preprocessing = null, CancellationToken ct = default) =>
            Recognize(page, 0, preprocessing, ct);

        public OcrPage Recognize(SKBitmap page, int pageIndex, PreprocessOptions? preprocessing = null, CancellationToken ct = default) =>
            new()
            {
                PageIndex = pageIndex,
                BitmapWidth = page.Width,
                BitmapHeight = page.Height,
                Objects =
                [
                    new OCRObject { Id = "custom-0", PageIndex = pageIndex, Text = tokenText, Confidence = 0.99 }
                ],
                MeanConfidence = 0.99
            };
    }

    [Fact]
    public void PublicKeyPdfSecurity_EncryptsForTwoRecipientsWithDistinctPermissionsAndDecryptsEach()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-pubkey8-");
        try
        {
            const string markerText = "CONTEUDO_CONFIDENCIAL_CHAVE_PUBLICA";
            var source = Path.Combine(folder.FullName, "origem.pdf");
            var encrypted = Path.Combine(folder.FullName, "pubkey.pdf");
            var decA = Path.Combine(folder.FullName, "dest-a.pdf");
            var decB = Path.Combine(folder.FullName, "dest-b.pdf");
            var decC = Path.Combine(folder.FullName, "dest-c.pdf");
            File.WriteAllBytes(source, BuildValidPdf(markerText));

            using var certA = CreateTestCertificate("Destinatario A", out var keyA);
            using var certB = CreateTestCertificate("Destinatario B", out var keyB);
            using var certC = CreateTestCertificate("Nao Autorizado C", out var keyC);
            using var _1 = keyA;
            using var _2 = keyB;
            using var _3 = keyC;

            using var pubA = X509CertificateLoader.LoadCertificate(certA.RawData);
            using var pubB = X509CertificateLoader.LoadCertificate(certB.RawData);

            PublicKeyPdfSecurity.EncryptForRecipients(source, encrypted,
            [
                new PublicKeyRecipient(pubA, PdfPermissions.Padrao),
                new PublicKeyRecipient(pubB, new PdfPermissions(Imprimir: true, Copiar: false, Editar: false, PreencherFormulario: false))
            ]);

            Assert.True(PublicKeyPdfSecurity.IsPublicKeyEncrypted(encrypted));
            string rawDisk = Encoding.Latin1.GetString(File.ReadAllBytes(encrypted));
            Assert.DoesNotContain(markerText, rawDisk, StringComparison.Ordinal);

            var resA = PublicKeyPdfSecurity.DecryptForRecipient(encrypted, decA, certA);
            Assert.True(resA.Success, resA.Message);
            Assert.True(resA.GrantedPermissions!.Editar);
            Assert.True(resA.GrantedPermissions.Copiar);
            using (var docA = PdfDocument.Open(decA))
                Assert.Contains(markerText, docA.GetPage(1).Text);

            var resB = PublicKeyPdfSecurity.DecryptForRecipient(encrypted, decB, certB);
            Assert.True(resB.Success, resB.Message);
            Assert.True(resB.GrantedPermissions!.Imprimir);
            Assert.False(resB.GrantedPermissions.Copiar);
            Assert.False(resB.GrantedPermissions.Editar);
            Assert.False(resB.GrantedPermissions.PreencherFormulario);

            var resC = PublicKeyPdfSecurity.DecryptForRecipient(encrypted, decC, certC);
            Assert.False(resC.Success);
            Assert.False(File.Exists(decC));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void Pkcs11PdfSigner_SignsWithExternalHardwareCallbackAndVerifiesWithPdfDigitalSigner()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-pkcs11-");
        try
        {
            var source = Path.Combine(folder.FullName, "doc.pdf");
            var signed = Path.Combine(folder.FullName, "pkcs11-assinado.pdf");
            File.WriteAllBytes(source, BuildValidPdf("Documento PKCS11 Hardware Callback"));

            using var fullCert = CreateTestCertificate("Cartao Smart Card PKCS11", out var hwKey);
            using var _ = hwKey;
            using var publicOnlyCert = X509CertificateLoader.LoadCertificate(fullCert.RawData);
            Assert.False(publicOnlyCert.HasPrivateKey);

            int tokenCalls = 0;
            var identity = new Pkcs11SigningIdentity(
                "Slot 0 - Token A3",
                publicOnlyCert,
                (signedAttrsDer, hashAlg) =>
                {
                    tokenCalls++;
                    return hwKey.SignData(signedAttrsDer, hashAlg, RSASignaturePadding.Pkcs1);
                });

            Pkcs11PdfSigner.SignPdfWithToken(source, signed, identity, reason: "Assinado via callback PKCS#11");

            Assert.Equal(1, tokenCalls);
            var results = PdfDigitalSigner.VerifyPdfSignatures(signed);
            var item = Assert.Single(results);
            Assert.True(item.IsValid, item.StatusSummary);
            Assert.True(item.CoversCurrentRevision);
            Assert.Contains("Cartao Smart Card PKCS11", item.SignerName);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void ArlingtonPdfValidator_PassesValidPdfAndFlagsMalformedCatalogRotateAndMediaBox()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-arlington-");
        try
        {
            var validPath = Path.Combine(folder.FullName, "valido.pdf");
            var invalidPath = Path.Combine(folder.FullName, "invalido.pdf");
            File.WriteAllBytes(validPath, BuildValidPdf());

            var okReport = ArlingtonPdfValidator.Validate(validPath);
            Assert.True(okReport.IsValid, string.Join("; ", okReport.Findings.Select(f => f.Message)));
            Assert.Equal("1.7", okReport.PdfVersion);

            static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
            byte[] badPdf = SyntheticPdf.Write([
                (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
                (2, B("<< /Type /Pages /Count 3 /Kids [3 0 R] >>")),
                (3, B("<< /Type /Page /Parent 2 0 R /Rotate 45 /Tabs /Z /Resources << /Font << /F1 4 0 R >> >> >>")),
                (4, B("<< /Type /Font /Subtype /Type0 >>")),
            ]);
            File.WriteAllBytes(invalidPath, badPdf);

            var badReport = ArlingtonPdfValidator.Validate(invalidPath);
            Assert.False(badReport.IsValid);
            Assert.Contains(badReport.Findings, f => f.RuleId == "ARL-PGS-002");
            Assert.Contains(badReport.Findings, f => f.RuleId == "ARL-PGE-003");
            Assert.Contains(badReport.Findings, f => f.RuleId == "ARL-PGE-004");
            Assert.Contains(badReport.Findings, f => f.RuleId == "ARL-PGE-005");
            Assert.Contains(badReport.Findings, f => f.RuleId == "ARL-FNT-003");
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void OcrEngineRegistry_ListsDefaultAndTesseractAndResolvesCustomPluggableEngine()
    {
        var registry = OcrEngineRegistry.CreateDefault();
        var descriptors = registry.ListEngines();
        Assert.Contains(descriptors, d => d.Id == "rapidocr" && d.IsDefault);
        Assert.Contains(descriptors, d => d.Id == "tesseract" && !d.IsDefault);
        Assert.Equal("rapidocr", registry.ActiveEngineId);

        var tsvSample =
            "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
            "5\t1\t1\t1\t1\t1\t12\t24\t88\t18\t94.5\tContrato\n";
        var parsedWords = TesseractOcrEngine.ParseTsv(tsvSample, pageIndex: 0);
        var word = Assert.Single(parsedWords);
        Assert.Equal("Contrato", word.Text);
        Assert.InRange(word.Confidence, 0.94, 0.95);

        registry.Register("custom-demo", "Motor Customizado Local", _ => new StubCustomOcrEngine("OCR_PLUGAVEL_OK"), () => true);
        registry.SelectActiveEngine("custom-demo");
        Assert.Equal("custom-demo", registry.ActiveEngineId);

        var engine = registry.CreateEngine();
        using var bmp = new SKBitmap(120, 40);
        var page = engine.Recognize(bmp);
        Assert.Equal("OCR_PLUGAVEL_OK", Assert.Single(page.Objects).Text);
    }
}
