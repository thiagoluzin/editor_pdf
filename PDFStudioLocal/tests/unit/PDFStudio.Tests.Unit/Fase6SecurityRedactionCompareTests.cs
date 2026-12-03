using System.IO;
using System.Text;
using PDFStudio.Core.Compare;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Redaction;
using PDFStudio.Core.Signatures;
using PDFStudio.DocumentModel;
using PDFStudio.Tests.Unit.Analysis;

namespace PDFStudio.Tests.Unit;

public sealed class Fase6SecurityRedactionCompareTests
{
    [Theory]
    [InlineData("12.ABC.345/01DE-35")]
    [InlineData("12abc34501de35")]
    [InlineData("12.345.678/0001-99")]
    public void LocalRedactionRecognizesBothFormatsOfCnpj(string value)
    {
        var pattern = Assert.Single(PdfRedactionEngine.ResolvePatterns(RedactionPreset.Cnpj, null, false));
        Assert.Equal(value, Assert.Single(pattern.Matches($"Empresa {value} final").AsEnumerable()).Value);
        Assert.DoesNotMatch(pattern, "12.ABC.345/01DE-XX");
    }
    [Fact]
    public void TermAtEndOfLongLine_StaysInsideTextBounds()
    {
        var line = new string('x', 99) + ".";
        var obj = new TextObject { Id = "p0/1", PageIndex = 0, CurrentText = line, OriginalText = line,
            BoundingBox = new ModelBounds(20, 90, 100, 14) };
        var page = new PageModel { PageIndex = 0, TextObjects = [obj] };
        var bounds = Assert.Single(PdfRedactionEngine.FindCandidates([page], RedactionPreset.Custom, ".")).BlackoutBounds;
        Assert.Equal(119, bounds.Left);
        Assert.Equal(120, bounds.Right);
    }

    [Fact]
    public void Compare_LocatesThirdPageAndDetectsRepeatedLinesAndBlankPage()
    {
        var original = AnalysisTestSupport.CorpusPath("sample-02-texto-3paginas.pdf");
        var tmp = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllText(tmp, File.ReadAllText(original, Encoding.Latin1)
                .Replace("Pagina 3 de 3", "Trecho 3 de 3", StringComparison.Ordinal), Encoding.Latin1);
            var report = DocumentCompareEngine.CompareRawFiles(original, tmp);
            var change = Assert.Single(report.Pages, p => p.HasChanges);
            Assert.Equal(3, change.OneBasedPageNumber);
            Assert.Contains("Trecho 3 de 3", change.AddedLines);
            var t = new TextObject { Id = "p0/1", PageIndex = 0, CurrentText = "A" };
            var structural = DocumentCompareEngine.Compare([new PageModel { PageIndex = 0, TextObjects = [t,t] }],
                [new PageModel { PageIndex = 0, TextObjects = [t] }, new PageModel { PageIndex = 1 }]);
            Assert.Equal(2, structural.ChangedPageCount);
            Assert.Equal("A", Assert.Single(structural.Pages[0].RemovedLines));
        }
        finally { File.Delete(tmp); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Redaction_PublishesFreshPagesWithoutOriginalRevision(bool wizard)
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-redaction-");
        try
        {
            const string term = "teste@example.invalid";
            var original = Path.Combine(dir.FullName, "original.pdf");
            var output = Path.Combine(dir.FullName, "export.pdf");
            var sample = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            File.WriteAllText(original, File.ReadAllText(sample, Encoding.Latin1)
                .Replace("Amostra 01 - uma pagina", "X " + term, StringComparison.Ordinal), Encoding.Latin1);
            var model = new PDFStudio.Analysis.PdfAnalyzer().Analyze(original);
            if (wizard)
            {
                PDFStudio.Core.Automation.ActionWizardEngine.Execute(original, output, model.Pages,
                    PDFStudio.Core.Automation.ActionWizardEngine.BuiltInPresets[1]);
            }
            else
            {
                var matches = PdfRedactionEngine.FindCandidates(model.Pages, RedactionPreset.Email);
                Assert.Single(matches);
                new ApplyRedactionCommand(matches).Execute();
                var transaction = new DocumentSaveTransaction();
                // If the text engine did not apply a change, covering it visually cannot authorize publication.
                Assert.Throws<InvalidDataException>(() => transaction.Save(original, output, [], null, [],
                    overlayPages: model.Pages, publishRedactions: RedactedPdfPublication.Rewrite));
                Assert.False(File.Exists(output));
                var plans = EditPlanBuilder.CollectDirtyPlans(model.Pages, new TextEngine());
                using var session = new PdfDocumentSession(original, original);
                var snapshot = session.MaterializeWorkingRevision(plans, overlayPages: model.Pages,
                    publishRedactions: RedactedPdfPublication.Rewrite);
                Assert.False(File.ReadAllBytes(snapshot).AsSpan().StartsWith(File.ReadAllBytes(original)));
                using (var recovered = UglyToad.PdfPig.PdfDocument.Open(snapshot))
                    Assert.Empty(Assert.Single(recovered.GetPages()).Letters);
                transaction.Save(original, output, plans,
                    null, [], overlayPages: model.Pages, publishRedactions: RedactedPdfPublication.Rewrite);
            }
            var published = File.ReadAllBytes(output);
            Assert.False(published.AsSpan().StartsWith(File.ReadAllBytes(original)));
            Assert.DoesNotContain(term, Encoding.Latin1.GetString(published));
            using var parsed = UglyToad.PdfPig.PdfDocument.Open(output);
            var page = Assert.Single(parsed.GetPages());
            Assert.Empty(page.Letters);
            Assert.Single(page.GetImages());
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PDFSTUDIO_VERAPDF_JAR")))
            {
                var archival = PdfAEngine.Validate(output);
                Assert.True(archival.IsCompliant, string.Join(Environment.NewLine, archival.Issues));
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void PdfRedactionEngine_DetectsCpfCnpjEmail_AndUndoRestoresBeforeSave()
    {
        var t1 = new TextObject
        {
            Id = "p0/t1",
            PageIndex = 0,
            BoundingBox = new ModelBounds(50, 720, 260, 14),
            OriginalText = "CPF 123.456.789-00 — email@empresa.com.br",
            CurrentText = "CPF 123.456.789-00 — email@empresa.com.br",
        };
        var t2 = new TextObject
        {
            Id = "p0/t2",
            PageIndex = 0,
            BoundingBox = new ModelBounds(50, 700, 240, 14),
            OriginalText = "CNPJ: 12.345.678/0001-99",
            CurrentText = "CNPJ: 12.345.678/0001-99",
        };
        var page = new PageModel
        {
            PageIndex = 0,
            WidthPt = 595,
            HeightPt = 842,
            MediaBox = new ModelBounds(0, 0, 595, 842),
            CropBox = new ModelBounds(0, 0, 595, 842),
            TextObjects = [t1, t2],
        };

        var matches = PdfRedactionEngine.FindCandidates([page], RedactionPreset.AllSensitiveBrazil);
        Assert.Equal(2, matches.Count);
        Assert.DoesNotContain("123.456.789-00", matches[0].SanitizedText);
        Assert.DoesNotContain("email@empresa.com.br", matches[0].SanitizedText);
        Assert.DoesNotContain("12.345.678/0001-99", matches[1].SanitizedText);

        var stack = new CommandStack();
        stack.Push(new ApplyRedactionCommand(matches));
        Assert.Equal(2, page.Annotations.Count);
        Assert.All(page.Annotations, a => Assert.Equal(PdfAnnotationKind.Redaction, a.Kind));
        Assert.DoesNotContain("123.456.789-00", t1.CurrentText);

        stack.Undo();
        Assert.Empty(page.Annotations);
        Assert.Contains("123.456.789-00", t1.CurrentText);
        Assert.Contains("12.345.678/0001-99", t2.CurrentText);
    }

    [Fact]
    public void PdfDigitalSigner_SignsWithSelfSignedPfxAndDetectsTampering()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pdfstudio-f6sig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var src = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            var signedPdf = Path.Combine(tempDir, "signed.pdf");
            var tamperedPdf = Path.Combine(tempDir, "tampered.pdf");
            var pfxPath = Path.Combine(tempDir, "cert-teste.pfx");

            PdfDigitalSigner.CreateSelfSignedPfx("Dr. Joao Silva", "senha123", pfxPath);
            using var cert = PdfDigitalSigner.LoadPfx(pfxPath, "senha123");
            PdfDigitalSigner.SignPdf(src, signedPdf, cert, reason: "Aprovado ICP-Teste", pageIndex: 0);

            var validResults = PdfDigitalSigner.VerifyPdfSignatures(signedPdf);
            var sig = Assert.Single(validResults);
            Assert.True(sig.IsValid, sig.StatusSummary);
            Assert.True(sig.ByteRangeDigestValid);
            Assert.True(sig.CryptographicSignatureValid);
            Assert.Equal("Dr. Joao Silva", sig.SignerName);
            Assert.Equal("Aprovado ICP-Teste", sig.Reason);

            // Adultera 1 byte dentro do intervalo coberto e confirma rejeição criptográfica
            var bytes = File.ReadAllBytes(signedPdf);
            bytes[10] ^= 0xFF;
            File.WriteAllBytes(tamperedPdf, bytes);

            var tamperedResults = PdfDigitalSigner.VerifyPdfSignatures(tamperedPdf);
            var tamperedSig = Assert.Single(tamperedResults);
            Assert.False(tamperedSig.IsValid);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PdfAEngine_AndDocumentCompareEngine_ValidateConvertAndCompare()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pdfstudio-f6pfa-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var src = AnalysisTestSupport.CorpusPath("sample-01-texto-1pagina.pdf");
            var pdfaPath = Path.Combine(tempDir, "sample-pdfa2b.pdf");
            File.Copy(src, pdfaPath, overwrite: true);

            var before = PdfAEngine.Validate(pdfaPath);
            Assert.False(before.IsCompliant);

            PdfAEngine.ApplyPdfA2bComplianceMetadata(pdfaPath, pdfaPath, "Contrato PDF-A");
            var after = PdfAEngine.Validate(pdfaPath);
            Assert.False(after.IsCompliant);
            Assert.NotEmpty(after.Issues);

            var cmpSame = DocumentCompareEngine.CompareRawFiles(src, src);
            Assert.Equal(0, cmpSame.ChangedPageCount);

            var cmpDiff = DocumentCompareEngine.CompareRawFiles(src, pdfaPath);
            Assert.Equal(0, cmpDiff.ChangedPageCount);
            Assert.Contains("metadados", cmpDiff.Summary);

            var left = new PageModel
            {
                PageIndex = 0,
                WidthPt = 595,
                HeightPt = 842,
                TextObjects = [new TextObject { Id = "p0/1", PageIndex = 0, OriginalText = "Cláusula A", CurrentText = "Cláusula A" }],
            };
            var right = new PageModel
            {
                PageIndex = 0,
                WidthPt = 595,
                HeightPt = 842,
                TextObjects = [new TextObject { Id = "p0/1", PageIndex = 0, OriginalText = "Cláusula B", CurrentText = "Cláusula B" }],
            };

            var textDiff = DocumentCompareEngine.Compare([left], [right]);
            Assert.Equal(1, textDiff.ChangedPageCount);
            Assert.Contains("Cláusula A", textDiff.Pages[0].RemovedLines);
            Assert.Contains("Cláusula B", textDiff.Pages[0].AddedLines);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
