using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;
using PDFStudio.DocumentModel;
using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class SignatureBatch3Tests
{
    private static X509Certificate2 CreateSigningCertificate(string cn, DateTimeOffset notBefore, DateTimeOffset notAfter, out RSA key)
    {
        key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={cn}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));
        return request.CreateSelfSigned(notBefore, notAfter);
    }

    private static byte[] BuildSimplePdf(string label)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var content = $"BT /F1 12 Tf 40 700 Td ({label}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    private static byte[] BuildTwoSignatureFieldsPdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "BT /F1 12 Tf 40 700 Td (Contrato Duplo) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 7 0 R] >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /Annots [6 0 R 7 0 R] >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Annot /Subtype /Widget /FT /Sig /T (Sig1) /Rect [40 600 220 650] /P 3 0 R /F 4 >>")),
            (7, B("<< /Type /Annot /Subtype /Widget /FT /Sig /T (Sig2) /Rect [260 600 440 650] /P 3 0 R /F 4 >>")),
        ]);
    }

    [Fact]
    public void Rfc3161TimestampClient_RequestsAndVerifiesTokenOverHttp()
    {
        using var tsa = new LocalRfc3161TsaServer
        {
            TimestampTime = new DateTimeOffset(2026, 6, 15, 14, 30, 0, TimeSpan.Zero)
        };
        byte[] sampleDigestInput = "assinatura-de-teste"u8.ToArray();

        var tokenDer = Rfc3161TimestampClient.RequestToken(tsa.Url, sampleDigestInput, HashAlgorithmName.SHA256);

        Assert.True(Rfc3161TimestampToken.TryDecode(tokenDer, out var parsed, out int consumed));
        Assert.Equal(tokenDer.Length, consumed);
        Assert.True(parsed.VerifySignatureForData(sampleDigestInput, out var authority));
        Assert.NotNull(authority);
        Assert.Equal(new DateTimeOffset(2026, 6, 15, 14, 30, 0, TimeSpan.Zero), parsed.TokenInfo.Timestamp);
        Assert.Equal(1, tsa.RequestCount);

        tsa.ForcedPkiFailureStatus = 2;
        Assert.Throws<CryptographicException>(() =>
            Rfc3161TimestampClient.RequestToken(tsa.Url, sampleDigestInput, HashAlgorithmName.SHA256));
        Assert.Throws<ArgumentException>(() =>
            Rfc3161TimestampClient.RequestToken("ftp://tsa.invalido", sampleDigestInput, HashAlgorithmName.SHA256));
    }

    [Fact]
    public void PadesBt_SignPdfEmbedsSignatureTimestampVerifiedByVerifyPdfSignatures()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-padesbt-");
        try
        {
            var source = Path.Combine(folder.FullName, "origem.pdf");
            var signed = Path.Combine(folder.FullName, "assinado-bt.pdf");
            File.WriteAllBytes(source, BuildSimplePdf("Documento PAdES B-T"));

            using var cert = CreateSigningCertificate("Signatário B-T", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), out var ownedKey);
            using var _ = ownedKey;

            var tsaInstant = new DateTimeOffset(2026, 6, 20, 10, 15, 0, TimeSpan.Zero);
            using var tsa = new LocalRfc3161TsaServer(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), DateTimeOffset.UtcNow.AddDays(60))
            {
                TimestampTime = tsaInstant
            };

            PdfDigitalSigner.SignPdf(
                source,
                signed,
                cert,
                reason: "PAdES B-T",
                location: "Brasil",
                usePades: true,
                timestampProvider: (sigBytes, hash) => Rfc3161TimestampClient.RequestToken(tsa.Url, sigBytes, hash));

            var results = PdfDigitalSigner.VerifyPdfSignatures(signed);
            var item = Assert.Single(results);
            Assert.True(item.IsValid, item.StatusSummary);
            Assert.True(item.CoversCurrentRevision);
            Assert.True(item.HasSignatureTimestamp);
            Assert.Equal(tsaInstant, item.Timestamp);
            Assert.Contains("Carimbo do tempo válido", item.StatusSummary);

            // Adulterar um byte no conteúdo assinado invalida assinatura e carimbo
            var tamperedBytes = File.ReadAllBytes(signed);
            tamperedBytes[12] ^= 0x01;
            var tamperedPath = Path.Combine(folder.FullName, "adulterado.pdf");
            File.WriteAllBytes(tamperedPath, tamperedBytes);
            var broken = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(tamperedPath));
            Assert.False(broken.IsValid);
            Assert.Null(broken.Timestamp);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void VerificationTime_EvaluatesCertificateValidityAtSigningTimestampAndCustomTimes()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-vertime-");
        try
        {
            var source = Path.Combine(folder.FullName, "base.pdf");
            var signed = Path.Combine(folder.FullName, "assinado.pdf");
            File.WriteAllBytes(source, BuildSimplePdf("Janela Temporal"));

            var utcNow = DateTimeOffset.UtcNow;
            var certStart = utcNow.AddHours(-2);
            var certEnd = utcNow.AddHours(2);
            using var cert = CreateSigningCertificate("Janela Curta", certStart, certEnd, out var rsa);
            using var _ = rsa;

            var tsaTime = new DateTimeOffset(utcNow.Year, utcNow.Month, utcNow.Day, utcNow.Hour, utcNow.Minute, utcNow.Second, TimeSpan.Zero)
                .AddMinutes(-30);
            using var tsa = new LocalRfc3161TsaServer(certStart.AddDays(-1), certEnd.AddDays(30))
            {
                TimestampTime = tsaTime
            };

            PdfDigitalSigner.SignPdf(
                source,
                signed,
                cert,
                usePades: false, // inclui Pkcs9SigningTime
                timestampProvider: (sig, hash) => Rfc3161TimestampClient.RequestToken(tsa.Url, sig, hash));

            var atTimestamp = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(
                signed, new SignatureVerificationOptions(SignatureVerificationTimeMode.Timestamp)));
            Assert.True(atTimestamp.CertificateValidAtVerificationTime);
            Assert.Equal("carimbo do tempo", atTimestamp.VerificationTimeSource);
            Assert.Equal(tsaTime, atTimestamp.EffectiveVerificationTime);

            var atSigning = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(
                signed, new SignatureVerificationOptions(SignatureVerificationTimeMode.SigningTime)));
            Assert.True(atSigning.CertificateValidAtVerificationTime);
            Assert.Equal("hora da assinatura", atSigning.VerificationTimeSource);
            Assert.NotNull(atSigning.SigningTime);

            var expiredCustom = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(
                signed, new SignatureVerificationOptions(SignatureVerificationTimeMode.Custom, certEnd.AddDays(30))));
            Assert.False(expiredCustom.CertificateValidAtVerificationTime);
            Assert.Equal("data personalizada", expiredCustom.VerificationTimeSource);
            Assert.Contains("fora da validade", expiredCustom.StatusSummary);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void ClearSignatureFields_ClearsSingleFieldAndAllFieldsAndAllowsResigning()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-clearsig-");
        try
        {
            var initial = Path.Combine(folder.FullName, "duplo.pdf");
            var signedBoth = Path.Combine(folder.FullName, "ambos-assinados.pdf");
            var clearedOne = Path.Combine(folder.FullName, "sig1-limpa.pdf");
            var resignedOne = Path.Combine(folder.FullName, "sig1-reassinada.pdf");
            var clearedAll = Path.Combine(folder.FullName, "sem-assinaturas.pdf");
            File.WriteAllBytes(initial, BuildTwoSignatureFieldsPdf());

            using var cert = CreateSigningCertificate("Limpar Assinaturas", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), out var rsa);
            using var _ = rsa;

            PdfDigitalSigner.SignField(initial, signedBoth, cert, "Sig1", 0);
            PdfDigitalSigner.SignField(signedBoth, signedBoth, cert, "Sig2", 0);
            Assert.Equal(2, PdfDigitalSigner.VerifyPdfSignatures(signedBoth).Count);

            int countSingle = PdfDigitalSigner.ClearSignatureFields(signedBoth, clearedOne, "Sig1");
            Assert.Equal(1, countSingle);

            var afterSingleClear = PdfDigitalSigner.VerifyPdfSignatures(clearedOne);
            var remaining = Assert.Single(afterSingleClear);
            Assert.Equal("Sig2", remaining.FieldName);
            Assert.True(remaining.IsValid);

            var fieldsAfterSingle = AcroFormEngine.ReadFields(clearedOne);
            Assert.False(Assert.Single(fieldsAfterSingle, f => f.Name == "Sig1").IsSigned);
            Assert.True(Assert.Single(fieldsAfterSingle, f => f.Name == "Sig2").IsSigned);

            // Campo limpo pode ser assinado novamente
            PdfDigitalSigner.SignField(clearedOne, resignedOne, cert, "Sig1", 0);
            Assert.Equal(2, PdfDigitalSigner.VerifyPdfSignatures(resignedOne).Count);

            // Limpar todas as assinaturas de uma vez
            int countAll = PdfDigitalSigner.ClearSignatureFields(resignedOne, clearedAll, fieldName: null);
            Assert.Equal(2, countAll);
            Assert.Empty(PdfDigitalSigner.VerifyPdfSignatures(clearedAll));

            var detection = new SignatureDetector().Detect(clearedAll);
            Assert.False(detection.Assinado);
            Assert.Equal(0, detection.CamposAssinatura);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void ProtectedViewPolicy_DetectsMarkOfTheWebAndHonorsModesAndTrustedFolders()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-pv-");
        try
        {
            var safeFolder = Path.Combine(folder.FullName, "Confiavel");
            var siblingFolder = Path.Combine(folder.FullName, "ConfiavelOutro");
            Directory.CreateDirectory(safeFolder);
            Directory.CreateDirectory(siblingFolder);

            var plainFile = Path.Combine(siblingFolder, "normal.pdf");
            var downloadedFile = Path.Combine(siblingFolder, "baixado.pdf");
            var trustedDownload = Path.Combine(safeFolder, "baixado-em-confiavel.pdf");

            File.WriteAllBytes(plainFile, [1, 2, 3]);
            File.WriteAllBytes(downloadedFile, [1, 2, 3]);
            File.WriteAllBytes(trustedDownload, [1, 2, 3]);

            File.WriteAllText(downloadedFile + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            File.WriteAllText(trustedDownload + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");

            Assert.False(ProtectedViewPolicy.HasInternetMarkOfTheWeb(plainFile));
            Assert.True(ProtectedViewPolicy.HasInternetMarkOfTheWeb(downloadedFile));

            var untrustedSettings = new ProtectedViewSettings(ProtectedViewMode.UntrustedOnly, [safeFolder]);
            Assert.False(ProtectedViewPolicy.Evaluate(plainFile, untrustedSettings).IsProtected);
            Assert.True(ProtectedViewPolicy.Evaluate(downloadedFile, untrustedSettings).IsProtected);
            Assert.False(ProtectedViewPolicy.Evaluate(trustedDownload, untrustedSettings).IsProtected);

            // Pasta irmã com prefixo igual não é herdada indevidamente
            var allFilesSettings = new ProtectedViewSettings(ProtectedViewMode.AllFiles, [safeFolder]);
            Assert.True(ProtectedViewPolicy.Evaluate(plainFile, allFilesSettings).IsProtected);
            Assert.False(ProtectedViewPolicy.Evaluate(trustedDownload, allFilesSettings).IsProtected);

            var offSettings = new ProtectedViewSettings(ProtectedViewMode.Off, []);
            Assert.False(ProtectedViewPolicy.Evaluate(downloadedFile, offSettings).IsProtected);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
