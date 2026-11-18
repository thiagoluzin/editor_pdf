using System.IO;
using System.Text;
using PDFStudio.Core.Automation;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Signatures;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit;

public sealed class Fase7ActionWizardAndSummaryTests
{
    [Fact]
    public void ActionWizardEngine_ExecutesBuiltInPresetAndProducesValidSignedPdfA()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pdfstudio-f7u-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var src = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            var outPdf = Path.Combine(tempDir, "processo-juridico.pdf");
            var pfxPath = Path.Combine(tempDir, "wizard-cert.pfx");

            PdfDigitalSigner.CreateSelfSignedPfx("Wizard Signer", "pw123", pfxPath);
            using var cert = PdfDigitalSigner.LoadPfx(pfxPath, "pw123");

            var page = new PageModel
            {
                PageIndex = 0,
                WidthPt = 595,
                HeightPt = 842,
                MediaBox = new ModelBounds(0, 0, 595, 842),
                CropBox = new ModelBounds(0, 0, 595, 842),
                TextObjects =
                [
                    new TextObject
                    {
                        Id = "p0/t1",
                        PageIndex = 0,
                        BoundingBox = new ModelBounds(50, 700, 220, 14),
                        OriginalText = "Parte: 111.222.333-44",
                        CurrentText = "Parte: 111.222.333-44",
                    },
                ],
            };

            var customPreset = new ActionWizardPreset(
                "Fluxo Completo Jurídico",
                "Marca d'água + Bates + PDF/A + Assinatura",
                [
                    new(ActionWizardStepKind.Watermark, "SIGILOSO"),
                    new(ActionWizardStepKind.BatesNumbering, "JUR-"),
                    new(ActionWizardStepKind.PdfA2bMetadata),
                    new(ActionWizardStepKind.DigitalSignPfx),
                ]);

            var report = ActionWizardEngine.Execute(src, outPdf, [page], customPreset, cert);

            Assert.Equal(4, report.StepsExecuted);
            Assert.True(File.Exists(outPdf));
            Assert.True(PdfAEngine.Validate(outPdf).IsCompliant);

            var sigs = PdfDigitalSigner.VerifyPdfSignatures(outPdf);
            var sig = Assert.Single(sigs);
            Assert.True(sig.IsValid, sig.StatusSummary);

            var raw = Encoding.Latin1.GetString(File.ReadAllBytes(outPdf));
            Assert.Contains("SIGILOSO", raw);
            Assert.Contains("JUR-000001", raw);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LocalDocumentSummarizer_SummarizesExtractsEntitiesAndAnswersQuestionsWithPageCitations()
    {
        var pages = new PageModel[]
        {
            new()
            {
                PageIndex = 0,
                WidthPt = 595,
                HeightPt = 842,
                TextObjects =
                [
                    new TextObject
                    {
                        Id = "p0/1",
                        PageIndex = 0,
                        OriginalText = "Contrato de Prestação de Serviços — CPF 123.456.789-00",
                        CurrentText = "Contrato de Prestação de Serviços — CPF 123.456.789-00",
                    },
                ],
            },
            new()
            {
                PageIndex = 1,
                WidthPt = 595,
                HeightPt = 842,
                TextObjects =
                [
                    new TextObject
                    {
                        Id = "p1/1",
                        PageIndex = 1,
                        OriginalText = "Cláusula de Valor: o pagamento total será de R$ 15.000,00.",
                        CurrentText = "Cláusula de Valor: o pagamento total será de R$ 15.000,00.",
                    },
                ],
            },
        };

        var summary = LocalDocumentSummarizer.Summarize(pages, "Contrato.pdf");
        Assert.Contains("Páginas: 2", summary.SummaryText);
        Assert.Contains("CPF/CNPJ", summary.SummaryText);
        Assert.Contains("R$ 15.000,00", summary.SummaryText);
        Assert.Equal(2, summary.Citations.Count);

        var answer = LocalDocumentSummarizer.AnswerQuestion(pages, "qual pagamento total");
        var citation = Assert.Single(answer.Citations);
        Assert.Equal(2, citation.OneBasedPageNumber);
        Assert.Contains("15.000,00", citation.Excerpt);
    }
}
