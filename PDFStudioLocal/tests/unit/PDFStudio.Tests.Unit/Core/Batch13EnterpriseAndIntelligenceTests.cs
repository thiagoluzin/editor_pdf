using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PDFStudio.Core.Ai;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Security;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch13EnterpriseAndIntelligenceTests
{
    private static byte[] BuildContractPdf(string textContent)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string safe = textContent.Replace("(", "\\(").Replace(")", "\\)");
        string stream = $"BT /F1 11 Tf 36 250 Td ({safe}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 500 320] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    private static X509Certificate2 CreateCert(string cn)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    [Fact]
    public async Task SecurityEnvelopeMipLabelsAndLdapLdifDirectoryOperateEndToEnd()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-sec13-unit-");
        try
        {
            var payloadFile = Path.Combine(dir.FullName, "segredo.txt");
            File.WriteAllText(payloadFile, "CONTEUDO CONFIDENCIAL DO ENVELOPE");
            var envelopePdf = Path.Combine(dir.FullName, "envelope.pdf");

            await SecurityEnvelopeBuilder.CreateEnvelopeAsync(
                envelopePdf,
                new SecurityEnvelopeOptions("Folha Salarial", "RH", "Anexos protegidos.", "EnvPass#1", [payloadFile]));

            var info = SecurityEnvelopeBuilder.Inspect(envelopePdf);
            Assert.True(info.IsSecurityEnvelope);
            Assert.Equal("Folha Salarial", info.Subject);
            Assert.True(info.AttachmentsEncrypted);
            Assert.Equal(["segredo.txt"], info.AttachmentNames);

            using (var coverDoc = PdfDocument.Open(envelopePdf))
                Assert.Contains("Envelope de Segurança PDF", coverDoc.GetPage(1).Text);

            var extractedDir = Path.Combine(dir.FullName, "out");
            var files = await SecurityEnvelopeBuilder.ExtractEncryptedAttachmentsAsync(envelopePdf, "EnvPass#1", extractedDir);
            Assert.Equal("CONTEUDO CONFIDENCIAL DO ENVELOPE", File.ReadAllText(Assert.Single(files)));

            var labeledPdf = Path.Combine(dir.FullName, "labeled.pdf");
            SensitivityLabelInspector.ApplyLabelToCopy(envelopePdf, labeledPdf, "lbl-conf", "Confidencial Corporativo", "site-01");
            var mip = SensitivityLabelInspector.Inspect(labeledPdf);
            Assert.NotNull(mip);
            Assert.Equal("Confidencial Corporativo", mip!.LabelName);
            Assert.Equal("lbl-conf", mip.LabelId);

            using var cert1 = CreateCert("Ana Silva");
            using var cert2 = CreateCert("Carlos Dias");
            string ldif = $"""
                dn: cn=Ana Silva,ou=Diretoria,dc=empresa,dc=local
                cn: Ana Silva
                mail: ana@empresa.local
                o: Diretoria
                userCertificate;binary:: {Convert.ToBase64String(cert1.RawData)}

                dn: cn=Carlos Dias,ou=Juridico,dc=empresa,dc=local
                cn: Carlos Dias
                mail: carlos@parceiro.org
                o: Juridico
                userCertificate;binary:: {Convert.ToBase64String(cert2.RawData)}
                """;
            var ldifDir = LdifRecipientDirectory.Parse(ldif);
            Assert.Equal(2, ldifDir.Entries.Count);
            Assert.Single(ldifDir.Search("(mail=*@empresa.local)"));
            Assert.Equal("Carlos Dias", Assert.Single(ldifDir.Search("Carlos")).CommonName);
            var parsedUri = LdapSearchUriParser.Parse("ldap://dir.empresa.local:389/dc=empresa,dc=local??sub?(mail=*@empresa.local)");
            Assert.Equal("dir.empresa.local", parsedUri.Host);
            Assert.Equal(389, parsedUri.Port);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void PdfX5ReferenceXObjectsEmbedInspectAndRejectTraversal()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-refx-unit-");
        try
        {
            var hostPdf = Path.Combine(dir.FullName, "host.pdf");
            var targetPdf = Path.Combine(dir.FullName, "externo.pdf");
            var withRefPdf = Path.Combine(dir.FullName, "with-ref.pdf");
            File.WriteAllBytes(hostPdf, BuildContractPdf("Documento Principal"));
            File.WriteAllBytes(targetPdf, BuildContractPdf("Figura Externa"));

            Assert.Throws<ArgumentException>(() =>
                PdfX5ReferenceXObjects.EmbedReferenceXObject(hostPdf, withRefPdf, "../segredo.pdf"));

            PdfX5ReferenceXObjects.EmbedReferenceXObject(hostPdf, withRefPdf, "externo.pdf", targetPageIndex0Based: 0);
            var refs = PdfX5ReferenceXObjects.ListReferences(withRefPdf);
            var entry = Assert.Single(refs);
            Assert.Equal("externo.pdf", entry.TargetFileName);
            Assert.True(entry.TargetExists);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ContractAnalysisChartsPresentationPodcastTranslationAndConversationalEditWork()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-intel13-unit-");
        try
        {
            var c1Pdf = Path.Combine(dir.FullName, "c1.pdf");
            var c2Pdf = Path.Combine(dir.FullName, "c2.pdf");
            File.WriteAllBytes(c1Pdf, BuildContractPdf("CONTRATANTE: Empresa Alfa Ltda. Valor R$ 15.000,00 em 10/03/2026 com confidencialidade e foro de Sao Paulo."));
            File.WriteAllBytes(c2Pdf, BuildContractPdf("CONTRATANTE: Empresa Beta S.A. Valor R$ 28.500,00 em 20/04/2026 com clausula de rescisao, multa e renovacao anual."));

            var k1 = ContractAnalyzer.AnalyzeContract(c1Pdf);
            Assert.Contains(k1.MonetaryAmounts, a => a.Contains("15.000,00"));
            Assert.Contains("Confidencialidade", k1.DetectedClauses);

            var cmp = ContractAnalyzer.CompareContracts([c1Pdf, c2Pdf]);
            Assert.Contains(cmp, r => r.Field == "Valores monetários" && r.HasDifferences);

            var metricsPdf = Path.Combine(dir.FullName, "metrics.pdf");
            File.WriteAllBytes(metricsPdf, BuildContractPdf("Q1: 120 Q2: 185 Q3: 240 Q4: 310 Contrato de Relatorio Pagamento"));
            var series = DocumentChartGenerator.ExtractSeriesFromPdf(metricsPdf);
            Assert.Equal(4, series.Count);
            var chartPng = Path.Combine(dir.FullName, "chart.png");
            var chartPdf = Path.Combine(dir.FullName, "chart.pdf");
            DocumentChartGenerator.RenderBarChartPng(series, "Receita Trimestral", chartPng);
            DocumentChartGenerator.ExportChartPdf(series, "Receita Trimestral", chartPdf);
            Assert.True(new FileInfo(chartPng).Length > 500);
            Assert.True(PdfDocument.Open(chartPdf).NumberOfPages == 1);

            var deckPdf = Path.Combine(dir.FullName, "deck.pdf");
            int slideCount = await PresentationDeckGenerator.GenerateDeckFromPdfAsync(c2Pdf, deckPdf);
            Assert.Equal(2, slideCount);
            using (var deckDoc = PdfDocument.Open(deckPdf))
            {
                Assert.Equal(2, deckDoc.NumberOfPages);
                Assert.True(deckDoc.GetPage(1).Width > deckDoc.GetPage(1).Height); // 16:9 widescreen
            }

            var wavPath = Path.Combine(dir.FullName, "overview.wav");
            var script = AudioOverviewGenerator.GenerateScript(c1Pdf);
            Assert.Equal(3, script.Count);
            AudioOverviewGenerator.WriteFallbackAudioWav(script, wavPath);
            var wavBytes = File.ReadAllBytes(wavPath);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(wavBytes, 0, 4));
            Assert.Equal("WAVE", Encoding.ASCII.GetString(wavBytes, 8, 4));

            var localAi = AiProviderFactory.Create(new AiProviderSettings(Enabled: true, ProviderKind: "LocalHeuristic"));
            var transPdf = Path.Combine(dir.FullName, "translated.pdf");
            var transRes = await DocumentTranslator.TranslateToPdfAsync(metricsPdf, transPdf, "en-US", localAi);
            Assert.Equal(1, transRes.PageCount);
            using (var tdoc = PdfDocument.Open(transPdf))
                Assert.Contains("Contract", tdoc.GetPage(1).Text);

            var plan = await ConversationalCommandPlanner.PlanAsync("definir titulo Novo Relatorio e adicionar rodape Uso Interno", localAi);
            Assert.Equal(2, plan.Action.Steps.Length);
            var outFolder = Directory.CreateDirectory(Path.Combine(dir.FullName, "edit-out")).FullName;
            var editedPdf = await ConversationalCommandPlanner.ExecuteConfirmedPlanAsync(plan, c1Pdf, outFolder);
            using (var editedDoc = PdfDocument.Open(editedPdf))
                Assert.Equal("Novo Relatorio", editedDoc.Information.Title);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
