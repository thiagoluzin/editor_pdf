using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFStudio.App;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] CreateBatch10Pdf(string label)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string p1 = $"BT /F1 12 Tf 36 220 Td ({label} Pagina 1) Tj ET 0.6 0.1 0.0 0.1 k 40 40 80 60 re f";
        string p2 = $"BT /F1 12 Tf 36 220 Td ({label} Pagina 2) Tj ET 0.0 0.7 0.3 0.0 k 60 60 90 50 re f";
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

    [Fact]
    public Task Pdf20DocumentPartsAndPdfEPdfVtExportVerifyEndToEnd() => Sta(async () =>
    {
        await using var f = new Fixture();
        var src = Path.Combine(f.Folder, "base.pdf");
        var dpartPdf = Path.Combine(f.Folder, "with-dpart.pdf");
        var pdfEPath = Path.Combine(f.Folder, "out-pdfe1.pdf");
        var pdfVtPath = Path.Combine(f.Folder, "out-pdfvt1.pdf");
        File.WriteAllBytes(src, CreateBatch10Pdf("Lote 10"));

        PdfDocumentParts.WriteToCopy(src, dpartPdf, new DPartDocumentStructure(
            ["Job", "Section"],
            new DPartNode("RootJob", 0, 0,
                Children:
                [
                    new DPartNode("Secao1", 1, 2, new Dictionary<string, string> { ["Dept"] = "CAD" })
                ])));
        var parsed = PdfDocumentParts.Read(dpartPdf);
        Assert.NotNull(parsed);
        Assert.Equal(["Job", "Section"], parsed!.NodeNameList);
        Assert.Equal("CAD", parsed.Root.Children![0].Metadata!["Dept"]);

        await PrintCopyExporter.ExportAsync(src, pdfEPath, "PDF/E-1", null, CancellationToken.None);
        Assert.Empty(PrintPreflight.Inspect(pdfEPath, "PDF/E-1"));

        await PrintCopyExporter.ExportAsync(src, pdfVtPath, "PDF/VT-1", null, CancellationToken.None);
        Assert.Empty(PrintPreflight.Inspect(pdfVtPath, "PDF/VT-1"));

        await f.Vm.OpenFileAsync(pdfVtPath);
        Assert.NotNull(f.Vm.Viewer);
        Assert.Equal(2, f.Vm.CurrentRevisionPageCount);
    });

    [Fact]
    public Task PreflightDropletWindowConfiguresSavesAndRunsBatchFolder() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-droplet-win-");
        try
        {
            var src = Path.Combine(tempDir.FullName, "plain.pdf");
            File.WriteAllBytes(src, CreateBatch10Pdf("Droplet"));

            var inputDir = Directory.CreateDirectory(Path.Combine(tempDir.FullName, "in")).FullName;
            var okDir = Path.Combine(tempDir.FullName, "ok");
            var errDir = Path.Combine(tempDir.FullName, "err");
            await PrintCopyExporter.ExportAsync(src, Path.Combine(inputDir, "conforme.pdf"), "PDF/E-1", null, CancellationToken.None);
            File.Copy(src, Path.Combine(inputDir, "nao-conforme.pdf"));

            var window = new PreflightDropletWindow
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                window.DropletNameBox.Text = "Lote PDF/E-1";
                window.ProfileChoice.SelectedItem = "PDF/E-1";
                window.InputFolderBox.Text = inputDir;
                window.SuccessFolderBox.Text = okDir;
                window.ErrorFolderBox.Text = errDir;

                var dropletFile = Path.Combine(tempDir.FullName, "batch.pdfdroplet");
                PreflightDroplet.Save(dropletFile, window.BuildConfig());
                Assert.True(File.Exists(dropletFile));

                var batch = await window.RunDropletAsync();
                Assert.Equal(2, batch.TotalFiles);
                Assert.Equal(1, batch.PassedCount);
                Assert.Equal(1, batch.FailedCount);
                Assert.True(File.Exists(Path.Combine(okDir, "conforme.pdf")));
                Assert.True(File.Exists(Path.Combine(errDir, "nao-conforme.pdf")));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task OutputPreviewWindowExportsPostScriptLevel3AndPrintSeparations() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-pssep-win-");
        try
        {
            var src = Path.Combine(tempDir.FullName, "color.pdf");
            var psPath = Path.Combine(tempDir.FullName, "saida.ps");
            var hostSepPath = Path.Combine(tempDir.FullName, "seps-host.pdf");
            var inRipPath = Path.Combine(tempDir.FullName, "seps-inrip.ps");
            File.WriteAllBytes(src, CreateBatch10Pdf("Sep"));

            var window = new OutputPreviewWindow(src, 1)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                await window.ExportPostScriptToPathAsync(psPath);
                Assert.True(File.Exists(psPath));
                Assert.StartsWith("%!PS-Adobe-3.0", File.ReadAllText(psPath, Encoding.Latin1));

                var hostRes = await window.ExportSeparationsToPathAsync(hostSepPath, SeparationPrintMode.HostBasedSeparationsPdf);
                Assert.True(hostRes.PageCount >= 8);
                using (var doc = PdfDocument.Open(hostSepPath))
                    Assert.Equal(hostRes.PageCount, doc.NumberOfPages);

                var inRipRes = await window.ExportSeparationsToPathAsync(inRipPath, SeparationPrintMode.InRipSeparationsPostScript);
                Assert.Contains("/Separations true", File.ReadAllText(inRipPath, Encoding.Latin1));
                Assert.NotEmpty(inRipRes.Plates);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task SignedRevisionsWindowDisplaysEutlTrustedQesAndQSealBadges() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-eutl-win-");
        try
        {
            var now = DateTimeOffset.UtcNow;
            using var caKey = RSA.Create(2048);
            var caReq = new CertificateRequest("CN=EUTL Demo Authority, C=PT", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            caReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caReq.PublicKey, false));
            using var ca = caReq.CreateSelfSigned(now.AddDays(-10), now.AddDays(180));

            X509Certificate2 MakeLeaf(string cn, bool isSeal)
            {
                using var k = RSA.Create(2048);
                var req = new CertificateRequest($"CN={cn}, C=PT", k, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
                req.CertificateExtensions.Add(QualifiedSignatureClassifier.BuildQcStatementsExtension(isSeal: isSeal));
                var serial = new byte[8];
                RandomNumberGenerator.Fill(serial);
                serial[0] &= 0x7F;
                using var pub = req.Create(ca, now.AddDays(-2), now.AddDays(60), serial);
                return pub.CopyWithPrivateKey(k);
            }

            using var qesLeaf = MakeLeaf("Joao Pessoa QES", isSeal: false);
            using var qsealLeaf = MakeLeaf("Entidade Publica QSeal", isSeal: true);

            var eutlXml = $"""
                <?xml version="1.0" encoding="utf-8"?>
                <TrustServiceStatusList xmlns="http://uri.etsi.org/02231/v2#">
                  <SchemeInformation><SchemeTerritory>PT</SchemeTerritory></SchemeInformation>
                  <TrustServiceProviderList>
                    <TrustServiceProvider>
                      <TSPInformation><TSPName><Name xml:lang="en">SCEE Portugal TSP</Name></TSPName></TSPInformation>
                      <TSPServices>
                        <TSPService>
                          <ServiceInformation>
                            <ServiceTypeIdentifier>http://uri.etsi.org/TrstSvc/Svctype/CA/QC</ServiceTypeIdentifier>
                            <ServiceName><Name xml:lang="en">SCEE QC CA</Name></ServiceName>
                            <ServiceDigitalIdentity><DigitalId><X509Certificate>{Convert.ToBase64String(ca.RawData)}</X509Certificate></DigitalId></ServiceDigitalIdentity>
                            <ServiceStatus>http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/granted</ServiceStatus>
                          </ServiceInformation>
                        </TSPService>
                      </TSPServices>
                    </TrustServiceProvider>
                  </TrustServiceProviderList>
                </TrustServiceStatusList>
                """;
            var eutl = EutlTrustList.ParseXml(eutlXml);

            var src = Path.Combine(tempDir.FullName, "base.pdf");
            var qesPdf = Path.Combine(tempDir.FullName, "signed-qes.pdf");
            var qsealPdf = Path.Combine(tempDir.FullName, "signed-qseal.pdf");
            File.WriteAllBytes(src, CreateBatch10Pdf("EUTL"));
            PdfDigitalSigner.SignPdf(src, qesPdf, qesLeaf, "Assinatura QES");
            PdfDigitalSigner.SignPdf(src, qsealPdf, qsealLeaf, "Selo QSeal");

            var winQes = new SignedRevisionsWindow(qesPdf, qesPdf, "QES", new SignatureVerificationOptions(EutlList: eutl))
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            winQes.Show();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (winQes.Signatures.Items.Count < 1) await Task.Delay(25, timeout.Token);
                var item = Assert.Single(winQes.Signatures.Items.Cast<PdfSignatureVerificationResult>());
                Assert.Equal(QualifiedSignatureLevel.QES, item.QualifiedAssessment!.Level);
                Assert.Contains("QES", item.QualifiedBadgeLabel);
            }
            finally
            {
                winQes.Close();
            }

            var winSeal = new SignedRevisionsWindow(qsealPdf, qsealPdf, "QSeal", new SignatureVerificationOptions(EutlList: eutl))
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            winSeal.Show();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (winSeal.Signatures.Items.Count < 1) await Task.Delay(25, timeout.Token);
                var item = Assert.Single(winSeal.Signatures.Items.Cast<PdfSignatureVerificationResult>());
                Assert.Equal(QualifiedSignatureLevel.QSeal, item.QualifiedAssessment!.Level);
                Assert.Contains("QSeal", item.QualifiedBadgeLabel);
            }
            finally
            {
                winSeal.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });
}
