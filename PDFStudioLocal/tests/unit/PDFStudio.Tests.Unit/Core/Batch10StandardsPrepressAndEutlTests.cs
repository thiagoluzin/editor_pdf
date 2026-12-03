using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch10StandardsPrepressAndEutlTests
{
    private static byte[] BuildMultiPageColorPdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string p1 = "BT /F1 12 Tf 36 220 Td (Engenharia e Producao Grafica 1) Tj ET 0.5 0.2 0.0 0.1 k 40 40 80 60 re f";
        string p2 = "BT /F1 12 Tf 36 220 Td (Fatura Transacional 2) Tj ET 0.0 0.8 0.4 0.0 k 60 60 90 50 re f";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 7 0 R >> >> /Contents 5 0 R >>")),
            (4, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>")),
            (5, B($"<< /Length {p1.Length} >>\nstream\n{p1}\nendstream")),
            (6, B($"<< /Length {p2.Length} >>\nstream\n{p2}\nendstream")),
            (7, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    private static (X509Certificate2 Ca, X509Certificate2 QesLeaf, X509Certificate2 QSealLeaf) CreateEutlTestCerts()
    {
        var now = DateTimeOffset.UtcNow;
        using var caKey = RSA.Create(2048);
        var caReq = new CertificateRequest("CN=EU Trust Demo CA, C=DE", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        caReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caReq.PublicKey, false));
        var ca = caReq.CreateSelfSigned(now.AddDays(-30), now.AddDays(365));

        static X509Certificate2 IssueLeaf(X509Certificate2 issuer, string cn, bool isSeal, DateTimeOffset nowOffset)
        {
            using var key = RSA.Create(2048);
            var req = new CertificateRequest($"CN={cn}, C=DE", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
            req.CertificateExtensions.Add(QualifiedSignatureClassifier.BuildQcStatementsExtension(isSeal: isSeal, includeSscd: true));
            var serial = new byte[8];
            RandomNumberGenerator.Fill(serial);
            serial[0] &= 0x7F;
            using var pubLeaf = req.Create(issuer, nowOffset.AddDays(-5), nowOffset.AddDays(90), serial);
            return pubLeaf.CopyWithPrivateKey(key);
        }

        return (ca, IssueLeaf(ca, "Maria Qualificada QES", isSeal: false, now), IssueLeaf(ca, "Empresa Selo QSeal", isSeal: true, now));
    }

    private static string BuildEutlXml(X509Certificate2 caCert)
    {
        var b64 = Convert.ToBase64String(caCert.RawData);
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <TrustServiceStatusList xmlns="http://uri.etsi.org/02231/v2#">
              <SchemeInformation>
                <SchemeTerritory>DE</SchemeTerritory>
              </SchemeInformation>
              <TrustServiceProviderList>
                <TrustServiceProvider>
                  <TSPInformation>
                    <TSPName><Name xml:lang="en">Bundesnetzagentur Demo TSP</Name></TSPName>
                  </TSPInformation>
                  <TSPServices>
                    <TSPService>
                      <ServiceInformation>
                        <ServiceTypeIdentifier>http://uri.etsi.org/TrstSvc/Svctype/CA/QC</ServiceTypeIdentifier>
                        <ServiceName><Name xml:lang="en">Demo Qualified Issuing CA</Name></ServiceName>
                        <ServiceDigitalIdentity>
                          <DigitalId>
                            <X509Certificate>{b64}</X509Certificate>
                          </DigitalId>
                        </ServiceDigitalIdentity>
                        <ServiceStatus>http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/granted</ServiceStatus>
                      </ServiceInformation>
                    </TSPService>
                  </TSPServices>
                </TrustServiceProvider>
              </TrustServiceProviderList>
            </TrustServiceStatusList>
            """;
    }

    [Fact]
    public void Pdf20DPartRootWritesReadsAndRemovesHierarchicalParts()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-dpart-unit-");
        try
        {
            var src = Path.Combine(dir.FullName, "src.pdf");
            var withDPart = Path.Combine(dir.FullName, "dpart.pdf");
            var cleaned = Path.Combine(dir.FullName, "cleaned.pdf");
            File.WriteAllBytes(src, BuildMultiPageColorPdf());

            var structure = new DPartDocumentStructure(
                ["Batch", "Invoice"],
                new DPartNode(
                    "Lote Mensal",
                    0,
                    0,
                    new Dictionary<string, string> { ["BatchId"] = "L2026-12" },
                    [
                        new DPartNode("Parte A", 1, 1, new Dictionary<string, string> { ["Customer"] = "Cliente A" }),
                        new DPartNode("Parte B", 2, 2, new Dictionary<string, string> { ["Customer"] = "Cliente B" })
                    ]));

            PdfDocumentParts.WriteToCopy(src, withDPart, structure);
            var read = PdfDocumentParts.Read(withDPart);
            Assert.NotNull(read);
            Assert.Equal(["Batch", "Invoice"], read!.NodeNameList);
            Assert.Equal("Lote Mensal", read.Root.Title);
            Assert.Equal("L2026-12", read.Root.Metadata!["BatchId"]);
            Assert.Equal(2, read.Root.Children!.Count);
            Assert.Equal((1, 1), (read.Root.Children[0].StartPage, read.Root.Children[0].EndPage));
            Assert.Equal("Cliente B", read.Root.Children[1].Metadata!["Customer"]);

            PdfDocumentParts.RemoveFromCopy(withDPart, cleaned);
            Assert.Null(PdfDocumentParts.Read(cleaned));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PrintCopyExporterProducesCompliantPdfE1PdfVt1AndDropletRoutesFiles()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-standards-unit-");
        try
        {
            var src = Path.Combine(dir.FullName, "plain.pdf");
            var pdfE = Path.Combine(dir.FullName, "engineering-pdfe1.pdf");
            var pdfVt = Path.Combine(dir.FullName, "transactional-pdfvt1.pdf");
            File.WriteAllBytes(src, BuildMultiPageColorPdf());

            Assert.NotEmpty(PrintPreflight.Inspect(src, "PDF/E-1"));
            Assert.NotEmpty(PrintPreflight.Inspect(src, "PDF/VT-1"));

            await PrintCopyExporter.ExportAsync(src, pdfE, "PDF/E-1", null, CancellationToken.None);
            Assert.Empty(PrintPreflight.Inspect(pdfE, "PDF/E-1"));

            await PrintCopyExporter.ExportAsync(src, pdfVt, "PDF/VT-1", null, CancellationToken.None);
            Assert.Empty(PrintPreflight.Inspect(pdfVt, "PDF/VT-1"));
            Assert.NotNull(PdfDocumentParts.Read(pdfVt));

            var dropIn = Directory.CreateDirectory(Path.Combine(dir.FullName, "in")).FullName;
            var dropOk = Path.Combine(dir.FullName, "ok");
            var dropErr = Path.Combine(dir.FullName, "err");
            File.Copy(pdfE, Path.Combine(dropIn, "valid.pdf"));
            File.Copy(src, Path.Combine(dropIn, "invalid.pdf"));

            var cfgPath = Path.Combine(dir.FullName, "check.pdfdroplet");
            var cfg = new PreflightDropletConfig("d1", "Validar PDF/E-1", "PDF/E-1", dropOk, dropErr);
            PreflightDroplet.Save(cfgPath, cfg);
            var loaded = PreflightDroplet.Load(cfgPath);

            var batch = await PreflightDroplet.RunFolderAsync(loaded, dropIn);
            Assert.Equal(2, batch.TotalFiles);
            Assert.Equal(1, batch.PassedCount);
            Assert.Equal(1, batch.FailedCount);
            Assert.True(File.Exists(Path.Combine(dropOk, "valid.pdf")));
            Assert.True(File.Exists(Path.Combine(dropOk, "valid.pdf.preflight.json")));
            Assert.True(File.Exists(Path.Combine(dropErr, "invalid.pdf")));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PostScriptAndSeparationsExporterGeneratesPsLevel3HostAndInRipOutputs()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-pssep-unit-");
        try
        {
            var src = Path.Combine(dir.FullName, "cmyk.pdf");
            var psOut = Path.Combine(dir.FullName, "level3.ps");
            var hostPdfOut = Path.Combine(dir.FullName, "host-seps.pdf");
            var inRipPsOut = Path.Combine(dir.FullName, "inrip-seps.ps");
            File.WriteAllBytes(src, BuildMultiPageColorPdf());

            await PostScriptAndSeparationsExporter.ExportPostScriptLevel3Async(src, psOut);
            var psHead = File.ReadAllText(psOut, Encoding.Latin1);
            Assert.StartsWith("%!PS-Adobe-3.0", psHead);

            var hostRes = await PostScriptAndSeparationsExporter.ExportSeparationsAsync(
                src,
                hostPdfOut,
                new SeparationPrintOptions(SeparationPrintMode.HostBasedSeparationsPdf, Dpi: 100));
            Assert.True(hostRes.PageCount >= 8);
            using (var sepPdf = PdfDocument.Open(hostPdfOut))
                Assert.Equal(hostRes.PageCount, sepPdf.NumberOfPages);

            var inRipRes = await PostScriptAndSeparationsExporter.ExportSeparationsAsync(
                src,
                inRipPsOut,
                new SeparationPrintOptions(SeparationPrintMode.InRipSeparationsPostScript, SelectedPlates: ["Cyan", "Black"]));
            var inRipText = File.ReadAllText(inRipPsOut, Encoding.Latin1);
            Assert.Contains("/Separations true", inRipText);
            Assert.Contains("/SeparationOrder [ (Cyan) (Black) ]", inRipText);
            Assert.Equal(2, inRipRes.Plates.Count);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void EutlTrustListAndQualifiedLabelsDetectQesQSealAndAdes()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-eutl-unit-");
        try
        {
            var (ca, qesCert, qsealCert) = CreateEutlTestCerts();
            using var _ca = ca;
            using var _qes = qesCert;
            using var _qseal = qsealCert;

            var eutlPath = Path.Combine(dir.FullName, "de-tl.xml");
            File.WriteAllText(eutlPath, BuildEutlXml(ca));
            var eutl = EutlTrustList.LoadFromDirectory(dir.FullName);
            Assert.Single(eutl.Services);

            var srcPdf = Path.Combine(dir.FullName, "doc.pdf");
            var qesPdf = Path.Combine(dir.FullName, "qes.pdf");
            var qsealPdf = Path.Combine(dir.FullName, "qseal.pdf");
            File.WriteAllBytes(srcPdf, BuildMultiPageColorPdf());

            PdfDigitalSigner.SignPdf(srcPdf, qesPdf, qesCert, "Aprovação QES");
            PdfDigitalSigner.SignPdf(srcPdf, qsealPdf, qsealCert, "Selo QSeal");

            var qesVerified = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(
                qesPdf,
                new SignatureVerificationOptions(EutlList: eutl)));
            Assert.True(qesVerified.IsValid);
            Assert.True(qesVerified.TrustedByWindows);
            Assert.Equal(QualifiedSignatureLevel.QES, qesVerified.QualifiedAssessment!.Level);
            Assert.Contains("QES", qesVerified.QualifiedBadgeLabel);

            var qsealVerified = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(
                qsealPdf,
                new SignatureVerificationOptions(EutlList: eutl)));
            Assert.True(qsealVerified.IsValid);
            Assert.Equal(QualifiedSignatureLevel.QSeal, qsealVerified.QualifiedAssessment!.Level);
            Assert.Contains("QSeal", qsealVerified.QualifiedBadgeLabel);

            var noEutlVerified = Assert.Single(PdfDigitalSigner.VerifyPdfSignatures(
                qesPdf,
                new SignatureVerificationOptions(EutlList: EutlTrustList.Empty)));
            Assert.Equal(QualifiedSignatureLevel.AdES, noEutlVerified.QualifiedAssessment!.Level);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
