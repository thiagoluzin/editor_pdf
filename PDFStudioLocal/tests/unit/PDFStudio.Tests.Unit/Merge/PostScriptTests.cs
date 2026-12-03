using PDFStudio.Core.Editing;
using PDFStudio.Core.Merge;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.Unit.Merge;

public sealed class PostScriptTests
{
    [Fact]
    public async Task ExportedPostScriptAndEpsKeepSelectedPagesAndJpeg2000MatchesEveryPngPixel()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-exportar-formatos-");
        try
        {
            var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
            foreach (var (word, red) in new[] { ("PRIMEIRA", (byte)190), ("SEGUNDA", (byte)50), ("TERCEIRA", (byte)0) })
            {
                var page = builder.AddPage(200, 125);
                page.AddText(word, 14, new(30, 80), font);
                page.SetTextAndFillColor(red, 60, 155);
                page.DrawRectangle(new(40, 20), 32, 18, 0, true);
            }
            string source = Path.Combine(folder.FullName, "Três páginas.pdf");
            File.WriteAllBytes(source, builder.Build());
            async Task<FileInfo[]> Export(string format) => new DirectoryInfo(await PdfPageExport.ExportAsync(
                source, "Documento", 3, folder.FullName, new(format, "1,3", 72), default)).GetFiles().OrderBy(f => f.Name).ToArray();
            var ps = Assert.Single(await Export("ps"));
            var eps = await Export("eps");
            Assert.Equal(2, eps.Length);
            Assert.All(eps, f => Assert.Contains("EPSF", File.ReadLines(f.FullName).First()));
            var paths = new[] { ps }.Concat(eps).Select(f => new MergeItem { Path = f.FullName, Kind = MergeItem.Classify(f.FullName) }).ToList();
            string roundTrip = Path.Combine(folder.FullName, "reaberto.pdf");
            var result = await new MergePipeline(new QpdfTool()).RunAsync(paths, roundTrip, MergeOptions.A4);
            Assert.False(result.HasFailures, result.ToDisplayText());
            using var doc = PdfDocument.Open(roundTrip);
            Assert.Equal(4, doc.NumberOfPages);
            Assert.Equal(new[] { "PRIMEIRA", "TERCEIRA", "PRIMEIRA", "TERCEIRA" }, doc.GetPages().Select(p => p.Text.Trim()));
            var vectors = await Export("svg");
            Assert.Equal(new[] { "pagina-0001.svg", "pagina-0003.svg" }, vectors.Select(f => f.Name));
            for (int i = 0; i < vectors.Length; i++)
            {
                using var reader = System.Xml.XmlReader.Create(vectors[i].FullName, new System.Xml.XmlReaderSettings
                    { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null });
                var svg = System.Xml.Linq.XDocument.Load(reader).Root!;
                var ns = svg.Name.Namespace;
                Assert.Equal("http://www.w3.org/2000/svg", ns.NamespaceName);
                var box = svg.Attribute("viewBox")!.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                Assert.Equal(1.6, box[2] / box[3], 2);
                Assert.Contains(svg.Descendants(ns + "text"), t => t.Value.Contains(i == 0 ? "PRIMEIRA" : "TERCEIRA", StringComparison.Ordinal));
                string color = i == 0 ? "rgb(190,60,155)" : "rgb(0,60,155)";
                Assert.Contains(svg.Descendants(ns + "path"), p => p.AncestorsAndSelf().Any(a => a.Attribute("fill")?.Value == color));
            }
            var original = await Export("png");
            var jpeg2000 = await Export("jp2");
            Assert.Equal(2, jpeg2000.Length);
            for (int i = 0; i < original.Length; i++)
            {
                string decoded = Path.Combine(folder.FullName, $"aberto-{i}.png");
                await PDFStudio.Core.Pdf.GeospatialMap.Run("gdal_translate", ["-q", "-of", "PNG", jpeg2000[i].FullName, decoded], null, default);
                using var expected = SkiaSharp.SKBitmap.Decode(original[i].FullName);
                using var actual = SkiaSharp.SKBitmap.Decode(decoded);
                Assert.Equal((200, 125), (actual.Width, actual.Height));
                Assert.Equal(expected.Pixels, actual.Pixels);
            }
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task MergeConvertsMultipagePostScriptAndHonorsTheEpsBoundingBox()
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-impressao-");
        try
        {
            var ps = Path.Combine(folder.FullName, "duas páginas.ps");
            var eps = Path.Combine(folder.FullName, "figura.eps");
            var target = Path.Combine(folder.FullName, "resultado.pdf");
            File.WriteAllText(ps, "%!PS-Adobe-3.0\n/Helvetica 12 selectfont 20 40 moveto (Folha um) show showpage\n20 40 moveto (Folha dois) show showpage\n");
            File.WriteAllText(eps, "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 10 20 110 80\n/Helvetica 12 selectfont 20 40 moveto (Detalhe) show showpage\n");
            var items = new[] { ps, eps }.Select(path => new MergeItem { Path = path, Kind = MergeItem.Classify(path) }).ToList();
            var result = await new MergePipeline(new QpdfTool()).RunAsync(items, target, MergeOptions.A4);
            Assert.False(result.HasFailures, result.ToDisplayText());
            using var pdf = PdfDocument.Open(target);
            Assert.Equal(3, pdf.NumberOfPages);
            Assert.Contains("Folha dois", pdf.GetPage(2).Text);
            Assert.Contains("Detalhe", pdf.GetPage(3).Text);
            Assert.Equal(100, (double)pdf.GetPage(3).Width, 2);
            Assert.Equal(60, (double)pdf.GetPage(3).Height, 2);
        }
        finally { folder.Delete(recursive: true); }
    }
}
