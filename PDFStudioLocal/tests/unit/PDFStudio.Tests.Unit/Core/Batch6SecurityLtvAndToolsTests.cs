using System.Diagnostics;
using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFStudio.Core.Diagnostics;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Signatures;
using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch6SecurityLtvAndToolsTests
{
    private static (X509Certificate2 Issuer, X509Certificate2 Leaf) CreateCaAndLeafCertificates(
        string cn,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter)
    {
        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest("CN=Autoridade Raiz Local Batch 6", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        caReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caReq.PublicKey, false));
        var issuer = caReq.CreateSelfSigned(notBefore.AddDays(-5), notAfter.AddDays(30));

        using var leafKey = RSA.Create(2048);
        var leafReq = new CertificateRequest($"CN={cn}", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));
        leafReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(leafReq.PublicKey, false));

        Span<byte> serial = stackalloc byte[8];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        serial[0] |= 0x01;
        using var leafPublic = leafReq.Create(issuer, notBefore, notAfter, serial);
        var pfxBytes = leafPublic.CopyWithPrivateKey(leafKey).Export(X509ContentType.Pfx);
        var leafWithKey = X509CertificateLoader.LoadPkcs12(pfxBytes, password: null, X509KeyStorageFlags.Exportable);
        return (issuer, leafWithKey);
    }

    private enum OcspRespStatus { Successful = 0 }

    private static byte[] BuildOcspResponse(
        X509Certificate2 issuer,
        X509Certificate2 leaf,
        bool revoked,
        DateTimeOffset revocationTime)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        // BasicOCSPResponse DER first
        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence()) // ResponseData
        {
            using (tbsWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                tbsWriter.WriteEncodedValue(issuer.SubjectName.RawData); // ResponderID byName
            var now = DateTimeOffset.UtcNow;
            tbsWriter.WriteGeneralizedTime(now, omitFractionalSeconds: true);
            using (tbsWriter.PushSequence()) // responses
            {
                using (tbsWriter.PushSequence()) // SingleResponse
                {
                    using (tbsWriter.PushSequence()) // CertID
                    {
                        using (tbsWriter.PushSequence())
                        {
                            tbsWriter.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1"); // SHA-256
                            tbsWriter.WriteNull();
                        }
                        tbsWriter.WriteOctetString(SHA256.HashData(issuer.SubjectName.RawData));
                        var spki = new AsnReader(issuer.PublicKey.ExportSubjectPublicKeyInfo(), AsnEncodingRules.DER).ReadSequence();
                        _ = spki.ReadSequence();
                        byte[] pubBits = spki.ReadBitString(out _);
                        tbsWriter.WriteOctetString(SHA256.HashData(pubBits));
                        var serialBig = new BigInteger(leaf.GetSerialNumber(), isUnsigned: true, isBigEndian: false);
                        tbsWriter.WriteInteger(serialBig);
                    }

                    if (revoked)
                    {
                        using (tbsWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                            tbsWriter.WriteGeneralizedTime(revocationTime, omitFractionalSeconds: true);
                    }
                    else
                    {
                        tbsWriter.WriteNull(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: false));
                    }

                    tbsWriter.WriteGeneralizedTime(now.AddMinutes(-10), omitFractionalSeconds: true); // thisUpdate
                    using (tbsWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                        tbsWriter.WriteGeneralizedTime(now.AddDays(7), omitFractionalSeconds: true); // nextUpdate
                }
            }
        }
        byte[] tbsBytes = tbsWriter.Encode();

        var basicWriter = new AsnWriter(AsnEncodingRules.DER);
        using (basicWriter.PushSequence())
        {
            basicWriter.WriteEncodedValue(tbsBytes);
            using (basicWriter.PushSequence())
            {
                basicWriter.WriteObjectIdentifier("1.2.840.113549.1.1.11"); // sha256WithRSAEncryption
                basicWriter.WriteNull();
            }
            using var rsa = issuer.GetRSAPrivateKey()!;
            byte[] sig = rsa.SignData(tbsBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            basicWriter.WriteBitString(sig);
        }
        byte[] basicBytes = basicWriter.Encode();

        using (writer.PushSequence()) // OCSPResponse
        {
            writer.WriteEnumeratedValue(OcspRespStatus.Successful);
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            {
                using (writer.PushSequence()) // ResponseBytes
                {
                    writer.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.1"); // id-pkix-ocsp-basic
                    writer.WriteOctetString(basicBytes);
                }
            }
        }
        return writer.Encode();
    }

    private static byte[] BuildSimplePdfWithSigField()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "BT /F1 12 Tf 40 700 Td (Contrato LTV e Seed Value) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R /Annots [6 0 R] >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Annot /Subtype /Widget /FT /Sig /T (AssinaturaPrincipal) /Rect [40 600 220 650] /P 3 0 R /F 4 >>")),
        ]);
    }

    private static byte[] BuildPdfWithTextAttachment(string attachmentText)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content = "BT /F1 12 Tf 36 220 Td (Pagina aberta sem senha) Tj ET";
        byte[] attBytes = Encoding.UTF8.GetBytes(attachmentText);
        var attHead = B($"<< /Type /EmbeddedFile /Subtype /text#2Fplain /Length {attBytes.Length} >>\nstream\n");
        var attFoot = B("\nendstream");
        byte[] attObj = [.. attHead, .. attBytes, .. attFoot];

        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(segredo.txt) 6 0 R] >> >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /Filespec /F (segredo.txt) /UF (segredo.txt) /EF << /F 7 0 R >> >>")),
            (7, attObj),
        ]);
    }

    [Fact]
    public void RevocationValidator_EvaluatesSignedCrlAndDerOcspResponses()
    {
        var now = DateTimeOffset.UtcNow;
        var (issuer, leaf) = CreateCaAndLeafCertificates("Signatário Revogação", now.AddDays(-5), now.AddDays(30));
        using var _1 = issuer;
        using var _2 = leaf;

        var crlBuilder = new CertificateRevocationListBuilder();
        byte[] goodCrl = crlBuilder.Build(issuer, new BigInteger(1), now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now.AddHours(-1));

        var goodResult = RevocationValidator.CheckCertificate(leaf, issuer, [goodCrl], [], now);
        Assert.Equal(RevocationStatus.Good, goodResult.Status);

        crlBuilder.AddEntry(leaf, now.AddMinutes(-5), X509RevocationReason.KeyCompromise);
        byte[] revokedCrl = crlBuilder.Build(issuer, new BigInteger(2), now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now.AddMinutes(-10));
        var revokedCrlResult = RevocationValidator.CheckCertificate(leaf, issuer, [revokedCrl], [], now);
        Assert.Equal(RevocationStatus.Revoked, revokedCrlResult.Status);

        byte[] goodOcsp = BuildOcspResponse(issuer, leaf, revoked: false, default);
        Assert.Equal(RevocationStatus.Good, RevocationValidator.CheckCertificate(leaf, issuer, [], [goodOcsp], now).Status);

        byte[] revokedOcsp = BuildOcspResponse(issuer, leaf, revoked: true, now.AddMinutes(-3));
        Assert.Equal(RevocationStatus.Revoked, RevocationValidator.CheckCertificate(leaf, issuer, [], [revokedOcsp], now).Status);

        Assert.Equal(RevocationStatus.Unknown, RevocationValidator.CheckCertificate(leaf, issuer, [], [], now).Status);
    }

    [Fact]
    public void PdfDigitalSigner_UpgradesSignatureToPadesBLtAndBLtaWithDssVriAndDocTimeStamp()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-padesltv6-");
        try
        {
            var now = DateTimeOffset.UtcNow;
            var (issuer, leaf) = CreateCaAndLeafCertificates("Signatário B-LTA", now.AddDays(-1), now.AddDays(60));
            using var _1 = issuer;
            using var _2 = leaf;

            var crlBuilder = new CertificateRevocationListBuilder();
            byte[] crlDer = crlBuilder.Build(issuer, new BigInteger(10), now.AddDays(30), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, now.AddMinutes(-5));

            var tsaInstant = now;
            using var tsa = new LocalRfc3161TsaServer(now.AddDays(-10), now.AddDays(90))
            {
                TimestampTime = tsaInstant
            };

            var source = Path.Combine(folder.FullName, "origem.pdf");
            var signedBt = Path.Combine(folder.FullName, "bt.pdf");
            var signedBlt = Path.Combine(folder.FullName, "blt.pdf");
            var signedBlta = Path.Combine(folder.FullName, "blta.pdf");
            File.WriteAllBytes(source, BuildSimplePdfWithSigField());

            PdfDigitalSigner.SignField(
                source, signedBt, leaf, "AssinaturaPrincipal", 0,
                usePades: true,
                timestampProvider: (sigBytes, hash) => Rfc3161TimestampClient.RequestToken(tsa.Url, sigBytes, hash));

            Assert.Equal(PadesConformanceLevel.BT, PdfDigitalSigner.VerifyPdfSignatures(signedBt).Single().PadesLevel);

            var ltvData = new PdfLtvData([issuer.RawData, leaf.RawData], [crlDer], []);
            PdfDigitalSigner.UpgradeToPadesLtv(signedBt, signedBlt, ltvData, archiveTimestampProvider: null);

            var bltRes = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(signedBlt));
            Assert.True(bltRes.IsValid, bltRes.StatusSummary);
            Assert.True(bltRes.LtvEnabled);
            Assert.Equal(PadesConformanceLevel.BLT, bltRes.PadesLevel);
            Assert.Equal(RevocationStatus.Good, bltRes.RevocationStatus);

            PdfDigitalSigner.UpgradeToPadesLtv(
                signedBt,
                signedBlta,
                ltvData,
                archiveTimestampProvider: (docBytes, hash) => Rfc3161TimestampClient.RequestToken(tsa.Url, docBytes, hash));

            var bltaResults = PdfDigitalSigner.VerifyPdfSignatures(signedBlta);
            Assert.Equal(2, bltaResults.Count);
            var sigItem = Assert.Single(bltaResults, r => !r.IsDocumentTimestamp);
            var tsItem = Assert.Single(bltaResults, r => r.IsDocumentTimestamp);
            Assert.True(sigItem.IsValid, sigItem.StatusSummary);
            Assert.True(tsItem.IsValid, tsItem.StatusSummary);
            Assert.Equal(PadesConformanceLevel.BLTA, sigItem.PadesLevel);
            Assert.Contains("PAdES B-LTA", sigItem.StatusSummary);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void SignatureSeedValues_ReadsWritesAndEnforcesConstraintsOnSignField()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-seed6-");
        try
        {
            var source = Path.Combine(folder.FullName, "campo.pdf");
            var withSeed = Path.Combine(folder.FullName, "campo-sv.pdf");
            var signed = Path.Combine(folder.FullName, "assinado-sv.pdf");
            File.WriteAllBytes(source, BuildSimplePdfWithSigField());

            var seed = new SignatureSeedValue(
                Filter: "Adobe.PPKLite",
                SubFilters: ["ETSI.CAdES.detached"],
                Reasons: ["Aprovação final"],
                TimestampUrl: "http://127.0.0.1:9999/tsa",
                TimestampRequired: true,
                Flags: 1 | 2 | 16);

            SignatureSeedValues.WriteToField(source, withSeed, "AssinaturaPrincipal", seed);
            var readBack = SignatureSeedValues.ReadFromField(withSeed, "AssinaturaPrincipal");
            Assert.NotNull(readBack);
            Assert.Equal("Adobe.PPKLite", readBack!.Filter);
            Assert.Contains("ETSI.CAdES.detached", readBack.SubFilters!);
            Assert.Contains("Aprovação final", readBack.Reasons!);
            Assert.True(readBack.TimestampRequired);

            var (_, leaf) = CreateCaAndLeafCertificates("Signatário SV", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            using var _ = leaf;

            // Missing required timestamp should fail
            Assert.Throws<InvalidOperationException>(() => PdfDigitalSigner.SignField(
                withSeed, signed, leaf, "AssinaturaPrincipal", 0, reason: "Aprovação final", usePades: true, timestampProvider: null));

            using var tsa = new LocalRfc3161TsaServer(DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(60))
            {
                TimestampTime = DateTimeOffset.UtcNow
            };
            // Wrong reason should fail
            Assert.Throws<InvalidOperationException>(() => PdfDigitalSigner.SignField(
                withSeed, signed, leaf, "AssinaturaPrincipal", 0, reason: "Motivo inválido", usePades: true,
                timestampProvider: (sig, h) => Rfc3161TimestampClient.RequestToken(tsa.Url, sig, h)));

            // Matching seed constraints succeeds
            PdfDigitalSigner.SignField(
                withSeed, signed, leaf, "AssinaturaPrincipal", 0, reason: "Aprovação final", usePades: true,
                timestampProvider: (sig, h) => Rfc3161TimestampClient.RequestToken(tsa.Url, sig, h));
            Assert.True(Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(signed)).IsValid);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void AttachmentOnlyEncryption_EncryptsOnlyEmbeddedFilesAndOpensWithoutPassword()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-eff6-");
        try
        {
            const string secretPayload = "SEGREDO_CONFIDENCIAL_ANEXO_BATCH6";
            var source = Path.Combine(folder.FullName, "com-anexo.pdf");
            var protectedPdf = Path.Combine(folder.FullName, "anexo-protegido.pdf");
            var decryptedPdf = Path.Combine(folder.FullName, "descriptografado.pdf");
            File.WriteAllBytes(source, BuildPdfWithTextAttachment(secretPayload));

            var protector = new PdfProtector();
            var result = protector.Protect(
                source,
                protectedPdf,
                new ProtectionOptions(SenhaAbertura: "anexo123", SenhaPermissao: "dono123", Bits: 128) { SomenteAnexos = true });

            Assert.True(result.Sucesso, result.Mensagem);
            Assert.NotNull(result.EstadoFinal);
            Assert.True(result.EstadoFinal!.IsEncrypted);
            Assert.True(result.EstadoFinal.SomenteAnexosCriptografados);
            Assert.False(result.EstadoFinal.ExigeSenhaParaAbrir);

            // Pages open cleanly without password
            using (var doc = PdfDocument.Open(protectedPdf))
            {
                Assert.Contains("Pagina aberta sem senha", doc.GetPage(1).Text);
            }

            // Attachment plaintext is no longer stored cleartext on disk
            var diskText = Encoding.Latin1.GetString(File.ReadAllBytes(protectedPdf));
            Assert.DoesNotContain(secretPayload, diskText, StringComparison.Ordinal);

            // Wrong owner password is rejected and right password restores the encrypted /EFF attachment verbatim
            var unprotector = new PdfUnprotector();
            Assert.False(unprotector.RemoverSenha(protectedPdf, decryptedPdf, "errada").Sucesso);
            var decRes = unprotector.RemoverSenha(protectedPdf, decryptedPdf, "dono123");
            Assert.True(decRes.Sucesso, decRes.Mensagem);
            Assert.False(decRes.EstadoFinal?.IsEncrypted ?? true);
            var decryptedDisk = Encoding.Latin1.GetString(File.ReadAllBytes(decryptedPdf));
            Assert.Contains(secretPayload, decryptedDisk, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void LocalUpdateChecker_ComparesSemanticVersionsOffline()
    {
        var current = new Version(2, 1, 0);
        var upToDate = LocalUpdateChecker.Check(current, """{"version":"2.1.0"}""");
        Assert.False(upToDate.UpdateAvailable);

        var newer = LocalUpdateChecker.Check(current, """{"version":"2.3.1","notes":"Correções LTV"}""");
        Assert.True(newer.UpdateAvailable);
        Assert.Equal("2.3.1", newer.LatestVersion);
        Assert.Equal("Correções LTV", newer.ReleaseNotes);

        var missing = LocalUpdateChecker.CheckFromFile(current, Path.Combine(Path.GetTempPath(), $"inexistente-{Guid.NewGuid():N}.json"));
        Assert.False(missing.UpdateAvailable);
        Assert.Contains("offline", missing.Summary, StringComparison.OrdinalIgnoreCase);
    }
}
