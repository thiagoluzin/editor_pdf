using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFStudio.App;
using PDFStudio.Core.Ai;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Security;
using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] BuildBatch13Pdf(string bodyText)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string safe = bodyText.Replace("(", "\\(").Replace(")", "\\)");
        string stream = $"BT /F1 11 Tf 36 250 Td ({safe}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 500 320] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    [Fact]
    public Task SecurityEnvelopeMipLabelsAndLdapDirectoryWorkInAppWindows() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-b13-sec-");
        try
        {
            var srcPdf = Path.Combine(tempDir.FullName, "doc.pdf");
            var envPdf = Path.Combine(tempDir.FullName, "envelope.pdf");
            var mipPdf = Path.Combine(tempDir.FullName, "labeled.pdf");
            var pubSecPdf = Path.Combine(tempDir.FullName, "pubsec.pdf");
            File.WriteAllBytes(srcPdf, BuildBatch13Pdf("Contrato Interno"));

            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=Usuario Diretorio", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var dirCert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            var ldif = $"""
                dn: cn=Usuario Diretorio,dc=empresa,dc=local
                cn: Usuario Diretorio
                mail: usuario@empresa.local
                userCertificate;binary:: {Convert.ToBase64String(dirCert.RawData)}
                """;
            var directory = LdifRecipientDirectory.Parse(ldif);

            var certWin = new CertificateSecurityWindow(srcPdf, _ => pubSecPdf)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            certWin.Show();
            try
            {
                int imported = certWin.ImportRecipientsFromDirectory(directory, "(mail=*@empresa.local)", PdfPermissions.SomenteLeitura);
                Assert.Equal(1, imported);
            }
            finally
            {
                certWin.Close();
            }

            var studioWin = new DocumentStudioToolsWindow(srcPdf, initialTabIndex: 0)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            studioWin.Show();
            try
            {
                var envInfo = await studioWin.CreateEnvelopeToPathAsync(envPdf, "Envelope RH", "Segredo#13");
                Assert.True(envInfo.IsSecurityEnvelope);
                Assert.True(envInfo.AttachmentsEncrypted);

                var mip = studioWin.ApplyMipLabelToPath(mipPdf, "conf-id", "Restrito Diretoria");
                Assert.NotNull(mip);
                Assert.Equal("Restrito Diretoria", mip!.LabelName);
            }
            finally
            {
                studioWin.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task PdfX5ReferenceXObjectsAndContractAnalysisWorkInStudioWindow() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-b13-refx-");
        try
        {
            var c1 = Path.Combine(tempDir.FullName, "contrato1.pdf");
            var c2 = Path.Combine(tempDir.FullName, "contrato2.pdf");
            var externalTarget = Path.Combine(tempDir.FullName, "lamina.pdf");
            var withRefPdf = Path.Combine(tempDir.FullName, "com-refx.pdf");

            File.WriteAllBytes(c1, BuildBatch13Pdf("CONTRATANTE: Alfa SA Valor R$ 10.000,00 confidencialidade."));
            File.WriteAllBytes(c2, BuildBatch13Pdf("CONTRATANTE: Beta Ltda Valor R$ 22.000,00 rescisao e multa."));
            File.WriteAllBytes(externalTarget, BuildBatch13Pdf("Lamina Externa"));

            var win = new DocumentStudioToolsWindow(c1, initialTabIndex: 1)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            win.Show();
            try
            {
                var refs = win.EmbedRefXToPath(withRefPdf, "lamina.pdf");
                var singleRef = Assert.Single(refs);
                Assert.True(singleRef.TargetExists);

                var cmp = win.CompareWithContracts([c2]);
                Assert.Contains(cmp, r => r.Field == "Valores monetários" && r.HasDifferences);
                Assert.Contains("DIVERGENTE", win.ContractOutputBox.Text);
            }
            finally
            {
                win.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task ConversationalEditTranslationChartsPresentationAndPodcastWorkInStudioWindow() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-b13-intel-");
        try
        {
            var srcPdf = Path.Combine(tempDir.FullName, "dados.pdf");
            File.WriteAllBytes(srcPdf, BuildBatch13Pdf("Contrato Jan: 120 Fev: 210 Mar: 340 Pagamento pendente."));

            var aiStore = new AiProviderStore(Path.Combine(tempDir.FullName, "ai.json"));
            aiStore.Save(new AiProviderSettings(Enabled: true, ProviderKind: "LocalHeuristic"));

            var win = new DocumentStudioToolsWindow(srcPdf, aiStore, initialTabIndex: 2)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            win.Show();
            try
            {
                var plan = await win.PlanNaturalInstructionAsync("definir titulo Painel Trimestral");
                Assert.Single(plan.HumanSummary);
                var editDir = Directory.CreateDirectory(Path.Combine(tempDir.FullName, "edited")).FullName;
                var edited = await win.ExecutePlannedEditToFolderAsync(editDir);
                using (var doc = PdfDocument.Open(edited))
                    Assert.Equal("Painel Trimestral", doc.Information.Title);

                var transOut = Path.Combine(tempDir.FullName, "traduzido.pdf");
                await win.TranslateToPathAsync(transOut, "en-US");
                using (var tdoc = PdfDocument.Open(transOut))
                    Assert.Contains("Contract", tdoc.GetPage(1).Text);

                var chartPng = Path.Combine(tempDir.FullName, "grafico.png");
                var chartPdf = Path.Combine(tempDir.FullName, "grafico.pdf");
                win.ExportChartsToPaths(chartPng, chartPdf);
                Assert.True(File.Exists(chartPng));
                Assert.True(File.Exists(chartPdf));

                var deckOut = Path.Combine(tempDir.FullName, "slides.pdf");
                int slides = await win.ExportPresentationToPathAsync(deckOut);
                Assert.Equal(2, slides);
                Assert.True(File.Exists(deckOut));

                var wavOut = Path.Combine(tempDir.FullName, "resumo.wav");
                var script = win.ExportAudioOverviewToWav(wavOut);
                Assert.Equal(3, script.Count);
                Assert.Equal("RIFF", Encoding.ASCII.GetString(File.ReadAllBytes(wavOut), 0, 4));
            }
            finally
            {
                win.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });
}
