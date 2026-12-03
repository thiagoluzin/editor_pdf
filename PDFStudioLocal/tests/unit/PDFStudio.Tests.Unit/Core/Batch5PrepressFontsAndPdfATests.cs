using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.Tests.Unit.Support;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch5PrepressFontsAndPdfATests
{
    private static byte[] BuildSimpleTextPdf(string text = "Documento PDF/A Batch 5")
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string content = $"BT /F1 14 Tf 36 220 Td ({text}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    private static byte[] BuildTwoSpotPdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content =
            "1 0 0 0 k 6 12 24 36 re f\n" +
            "/SpotA cs 1 scn 40 12 24 36 re f\n" +
            "/SpotB cs 1 scn 80 12 24 36 re f";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 144 72] /Resources << /ColorSpace << /SpotA [/Separation /SpotAlpha /DeviceCMYK 5 0 R] /SpotB [/Separation /SpotBeta /DeviceCMYK 5 0 R] >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 1 1 0] /N 1 >>")),
        ]);
    }

    [Theory]
    [InlineData("PDF/A-2u")]
    [InlineData("PDF/A-3u")]
    [InlineData("PDF/A-2a")]
    [InlineData("PDF/A-3a")]
    public async Task PrintCopyExporter_ExportsPdfAUnicodeAndAccessibleLevelsWithVeraPdfCompliance(string format)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-pdfa5-");
        try
        {
            var source = Path.Combine(folder.FullName, "fonte.pdf");
            var exported = Path.Combine(folder.FullName, $"saida-{format.Replace("/", "")}.pdf");
            await File.WriteAllBytesAsync(source, BuildSimpleTextPdf());

            await PrintCopyExporter.ExportAsync(source, exported, format, null, CancellationToken.None);

            Assert.True(File.Exists(exported));
            var level = PdfXmpPacket.ReadArchiveLevel(exported);
            Assert.Equal(format, level);
            var report = PdfAEngine.Validate(exported, format);
            Assert.True(report.IsCompliant, string.Join(Environment.NewLine, report.Issues.Select(i => i.Message)));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task InkManagerEngine_ReadsAliasesAndConvertsSpotInksToProcess()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-inks5-");
        try
        {
            var source = Path.Combine(folder.FullName, "duas-spots.pdf");
            var aliased = Path.Combine(folder.FullName, "alias.pdf");
            var converted = Path.Combine(folder.FullName, "cmyk.pdf");
            await File.WriteAllBytesAsync(source, BuildTwoSpotPdf());

            var initial = InkManagerEngine.ReadInks(source);
            var initialSpots = initial.Where(i => i.IsSpot).Select(i => i.Name).OrderBy(n => n).ToArray();
            Assert.Equal(["SpotAlpha", "SpotBeta"], initialSpots);

            await InkManagerEngine.ApplyAsync(source, aliased, new InkManagerOptions(
                ConvertAllSpotsToProcess: false,
                Aliases: new Dictionary<string, string> { ["SpotAlpha"] = "SpotBeta" }));

            var afterAlias = InkManagerEngine.ReadInks(aliased).Where(i => i.IsSpot).Select(i => i.Name).ToArray();
            Assert.Equal(["SpotBeta"], afterAlias);

            await InkManagerEngine.ApplyAsync(aliased, converted, new InkManagerOptions(ConvertAllSpotsToProcess: true));
            var afterConvert = InkManagerEngine.ReadInks(converted).Where(i => i.IsSpot).ToArray();
            Assert.Empty(afterConvert);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task FontOptimizer_InspectsAndUnembedsEmbeddedFontsAndReducesFileSize()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-fonts5-");
        try
        {
            var raw = Path.Combine(folder.FullName, "simples.pdf");
            var embedded = Path.Combine(folder.FullName, "incorporada.pdf");
            var unembedded = Path.Combine(folder.FullName, "sem-fonte.pdf");
            await File.WriteAllBytesAsync(raw, BuildSimpleTextPdf("Texto para desincorporar fonte"));

            await PrintCopyExporter.ExportAsync(raw, embedded, "PDF/A-2b", null, CancellationToken.None);

            var fontsBefore = FontOptimizer.InspectFonts(embedded);
            var embeddedNames = fontsBefore.Where(f => f.IsEmbedded).Select(f => f.FontName).ToHashSet(StringComparer.Ordinal);
            Assert.NotEmpty(embeddedNames);

            var report = FontOptimizer.UnembedFonts(embedded, unembedded, embeddedNames);
            Assert.True(report.UnembeddedCount >= 1);
            Assert.True(report.BytesAfter < report.BytesBefore, $"Esperava redução: before={report.BytesBefore}, after={report.BytesAfter}");

            var fontsAfter = FontOptimizer.InspectFonts(unembedded);
            Assert.All(fontsAfter, f => Assert.False(f.IsEmbedded));
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
