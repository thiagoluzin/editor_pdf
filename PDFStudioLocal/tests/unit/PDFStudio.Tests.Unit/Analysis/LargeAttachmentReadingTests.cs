using PDFStudio.Tests.Unit.Support;
using PDFStudio.Analysis;

namespace PDFStudio.Tests.Unit.Analysis;

public sealed class LargeAttachmentReadingTests
{
    [Fact]
    public void SearchAndAnalysisReadThePageWithoutAllocatingTheUnopenedAttachment()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-attachment-memory-");
        try
        {
            string small = Path.Combine(folder.FullName, "small.pdf");
            string large = Path.Combine(folder.FullName, "large.pdf");
            SyntheticPdf.WriteWithAttachment(small, 16);
            SyntheticPdf.WriteWithAttachment(large, 32 * 1024 * 1024);
            ReadPage(small);
            long baseline = ReadPage(small);
            long allocated = ReadPage(large);
            Assert.True(allocated <= baseline + 4 * 1024 * 1024,
                $"A análise e a busca alocaram {allocated:N0} bytes com o anexo e {baseline:N0} no documento de controle.");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static long ReadPage(string path)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        using var search = new PdfPigTextExtractor(path);
        Assert.Contains(search.Extract(0).Words, word => word.Text == "Contrato");
        var page = Assert.Single(new PdfAnalyzer().Analyze(path).Pages);
        Assert.Contains(page.TextObjects, item => item.CurrentText == "Contrato");
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
