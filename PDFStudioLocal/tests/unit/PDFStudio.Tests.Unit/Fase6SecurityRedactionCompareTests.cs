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
            Assert.True(after.IsCompliant);

            var cmpSame = DocumentCompareEngine.CompareRawFiles(src, src);
            Assert.Equal(0, cmpSame.ChangedPageCount);

            var cmpDiff = DocumentCompareEngine.CompareRawFiles(src, pdfaPath);
            Assert.Equal(1, cmpDiff.ChangedPageCount);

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
