using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Diagnostics;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch4PrepressAndLayersTests
{
    internal static byte[] BuildTransparentPdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string p1 = "BT /F1 14 Tf 36 220 Td (Transparencia Teste) Tj ET /GS1 gs 0.8 0.2 0.2 rg 36 60 120 80 re f";
        const string p2 = "BT /F1 14 Tf 36 220 Td (Pagina Opaca Vetorial) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 2 /Kids [3 0 R 7 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> /ExtGState << /GS1 6 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {p1.Length} >>\nstream\n{p1}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /ExtGState /CA 0.5 /ca 0.5 /BM /Multiply >>")),
            (7, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 8 0 R >>")),
            (8, B($"<< /Length {p2.Length} >>\nstream\n{p2}\nendstream")),
        ]);
    }

    internal static byte[] BuildTwoLayerPdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content =
            "/OC /L1 BDC\nBT /F1 14 Tf 36 240 Td (Texto Visivel) Tj ET\nEMC\n" +
            "/OC /L2 BDC\nBT /F1 14 Tf 36 180 Td (Texto Oculto) Tj ET\nEMC";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R 7 0 R] /D << /Order [6 0 R 7 0 R] /ON [6 0 R] /OFF [7 0 R] >> >> >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> /Properties << /L1 6 0 R /L2 7 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6, B("<< /Type /OCG /Name (Camada Visivel) >>")),
            (7, B("<< /Type /OCG /Name (Camada Oculta) >>")),
        ]);
    }

    [Fact]
    public async Task TransparencyFlattener_DetectsAndFlattensTransparentPdfToOpaquePdf13()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-flat-");
        try
        {
            var source = Path.Combine(folder.FullName, "transparente.pdf");
            var flattened = Path.Combine(folder.FullName, "achatado.pdf");
            await File.WriteAllBytesAsync(source, BuildTransparentPdf());

            var inspection = TransparencyFlattener.Inspect(source);
            Assert.True(inspection.HasTransparency);
            Assert.True(inspection.TotalTransparentObjects >= 1);
            Assert.Contains(inspection.Findings, f => f.PageNumber == 1);

            await TransparencyFlattener.FlattenAsync(source, flattened, dpi: 150);

            Assert.True(File.Exists(flattened));
            var after = TransparencyFlattener.Inspect(flattened);
            Assert.False(after.HasTransparency);
            Assert.Equal(0, after.TotalTransparentObjects);

            using var doc = PdfDocument.Open(flattened);
            Assert.Equal(2, doc.NumberOfPages);
            Assert.NotEmpty(doc.GetPage(1).GetImages());
            Assert.Contains("Pagina Opaca Vetorial", doc.GetPage(2).Text);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task PdfLayerFlattener_DiscardsHiddenLayerAndPreservesVisibleLayerWithoutOcProperties()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-ocgflat-");
        try
        {
            var source = Path.Combine(folder.FullName, "camadas.pdf");
            var output = Path.Combine(folder.FullName, "camadas-achatadas.pdf");
            await File.WriteAllBytesAsync(source, BuildTwoLayerPdf());

            await PdfLayerFlattener.DiscardHiddenAndFlattenAsync(source, output, [true, false]);

            Assert.True(File.Exists(output));
            using var doc = PdfDocument.Open(output);
            var text = doc.GetPage(1).Text;
            Assert.Contains("Texto Visivel", text);
            Assert.DoesNotContain("Texto Oculto", text);

            var qpdf = new QpdfTool().Run(["--warning-exit-0", "--json", "--json-key=qpdf", "--json-stream-data=none", output], CancellationToken.None);
            Assert.True(qpdf.Success, qpdf.StandardError);
            var objects = JsonNode.Parse(qpdf.StandardOutput)!["qpdf"]![1]!.AsObject();
            var rootRef = (string)objects["trailer"]!["value"]!["/Root"]!;
            Assert.Null(objects["obj:" + rootRef]!["value"]!["/OCProperties"]);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task PerformanceBudgets_MeasuresElapsedTimeAndReportsPassAndFail()
    {
        var fast = await PerformanceBudgets.MeasureAsync("Abrir PDF", 5000, () => Task.Delay(5));
        Assert.True(fast.WithinBudget);
        var slow = PerformanceBudgets.Measure("Operação Lenta", 1, () => Thread.Sleep(25));
        Assert.False(slow.WithinBudget);

        var okReport = new PerformanceBudgetReport([fast]);
        Assert.True(okReport.AllWithinBudget);
        Assert.Contains("Abrir PDF", okReport.Summary);

        var failReport = new PerformanceBudgetReport([fast, slow]);
        Assert.False(failReport.AllWithinBudget);
    }
}
