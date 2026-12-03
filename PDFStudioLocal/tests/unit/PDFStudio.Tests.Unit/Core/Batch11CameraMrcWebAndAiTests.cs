using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using OpenCvSharp;
using PDFStudio.Compression;
using PDFStudio.Core.Ai;
using PDFStudio.Core.Merge;
using PDFStudio.Imaging;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch11CameraMrcWebAndAiTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private static byte[] BuildPdfWithImageAndSensitiveText(string captionText, string sensitiveLine)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var rgbPixels = new byte[16 * 16 * 3];
        for (int i = 0; i < rgbPixels.Length; i += 3)
        {
            rgbPixels[i] = 30;
            rgbPixels[i + 1] = 110;
            rgbPixels[i + 2] = 200;
        }
        var hexImg = Convert.ToHexString(rgbPixels) + ">";
        string content = $"q 120 0 0 80 40 160 cm /Im1 Do Q BT /F1 12 Tf 40 130 Td ({captionText}) Tj 0 -24 Td ({sensitiveLine}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 320] /Resources << /Font << /F1 6 0 R >> /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B($"<< /Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length {hexImg.Length} >>\nstream\n{hexImg}\nendstream")),
            (6, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    [Fact]
    public void CameraDocumentTypeProfilesProcessWhiteboardCardAndFormImages()
    {
        using var sample = new Mat(220, 320, MatType.CV_8UC3, new Scalar(235, 232, 225));
        Cv2.Rectangle(sample, new Rect(20, 20, 280, 180), new Scalar(250, 250, 248), -1);
        Cv2.PutText(sample, "CONTRATO", new Point(45, 110), HersheyFonts.HersheySimplex, 1.0, new Scalar(20, 20, 20), 2);

        foreach (var profile in new[] { PreprocessProfile.CameraWhiteboard, PreprocessProfile.CameraBusinessCard, PreprocessProfile.CameraForm })
        {
            var opts = PreprocessOptions.FromProfile(profile);
            Assert.Equal(profile, opts.Profile);
            using var processed = ImagePreprocessor.Process(sample, opts);
            Assert.False(processed.Empty());
            Assert.True(processed.Width > 0 && processed.Height > 0);
        }
    }

    [Fact]
    public async Task MrcAdaptiveCompressorSeparatesLayersAndReducesScanPdfSize()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-mrc-unit-");
        try
        {
            var scanPdf = Path.Combine(dir.FullName, "large-scan.pdf");
            var mrcPdf = Path.Combine(dir.FullName, "compressed-mrc.pdf");

            // Gera um PDF digitalizado não comprimido em alta resolução via PDF stream direto
            int w = 900, h = 1200;
            using var bitmap = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using (var c = new SKCanvas(bitmap))
            {
                c.Clear(new SKColor(246, 244, 238));
                using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                using var font = new SKFont(SKTypeface.Default, 42f);
                for (int row = 0; row < 10; row++)
                    c.DrawText("Digitalizacao MRC Camada Separada", 80f, 120f + row * 90f, SKTextAlign.Left, font, ink);
            }

            // Monta PDF com bitmap cru uncompressed (~3.2 MB)
            var rawRgb = new byte[w * h * 3];
            var span = bitmap.GetPixelSpan();
            for (int i = 0, dst = 0; i < w * h; i++, dst += 3)
            {
                int p = i * 4;
                rawRgb[dst] = span[p];
                rawRgb[dst + 1] = span[p + 1];
                rawRgb[dst + 2] = span[p + 2];
            }

            static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
            byte[] imgObj = [
                ..B($"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length {rawRgb.Length} >>\nstream\n"),
                ..rawRgb,
                ..B("\nendstream")
            ];
            const string content = "q 595 0 0 793 0 0 cm /Im0 Do Q";
            File.WriteAllBytes(scanPdf, SyntheticPdf.Write([
                (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
                (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
                (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 793] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>")),
                (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
                (5, imgObj)
            ]));

            var res = await MrcAdaptiveCompressor.CompressPdfAsync(scanPdf, mrcPdf, new MrcCompressionOptions(MaskDpi: 150));
            Assert.Equal(1, res.PageCount);
            Assert.True(res.OutputBytes < res.InputBytes / 4);
            Assert.True(File.Exists(mrcPdf));

            using (var doc = PdfDocument.Open(mrcPdf))
                Assert.Equal(1, doc.NumberOfPages);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WebPageToPdfConverterCreatesAndInsertsWebPagesSafely()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-web-unit-");
        try
        {
            var htmlFile = Path.Combine(dir.FullName, "report.html");
            File.WriteAllText(htmlFile, """
                <!doctype html>
                <html><head><title>Relatório Web Teste</title></head>
                <body>
                  <h1>Resumo Executivo Web</h1>
                  <p>Paragrafo inicial convertido com fidelidade local.</p>
                  <ul><li>Item Um</li><li>Item Dois</li></ul>
                </body></html>
                """);

            var fromFilePdf = Path.Combine(dir.FullName, "from-file.pdf");
            var resFile = await WebPageToPdfConverter.ConvertUrlToPdfAsync(htmlFile, fromFilePdf);
            Assert.Equal("Relatório Web Teste", resFile.Title);
            using (var doc = PdfDocument.Open(fromFilePdf))
                Assert.Contains("Resumo Executivo Web", doc.GetPage(1).Text);

            using var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><head><title>Endpoint HTTP</title></head><body><h2>Conteudo HTTP Remoto</h2></body></html>")
            });
            var fromHttpPdf = Path.Combine(dir.FullName, "from-http.pdf");
            var resHttp = await WebPageToPdfConverter.ConvertUrlToPdfAsync("https://intranet.local/doc", fromHttpPdf, httpHandler: handler);
            Assert.Equal("Endpoint HTTP", resHttp.Title);
            using (var doc = PdfDocument.Open(fromHttpPdf))
                Assert.Contains("Conteudo HTTP Remoto", doc.GetPage(1).Text);

            await Assert.ThrowsAsync<NotSupportedException>(() =>
                WebPageToPdfConverter.ConvertUrlToPdfAsync("javascript:alert(1)", Path.Combine(dir.FullName, "bad.pdf")));

            var basePdf = Path.Combine(dir.FullName, "base.pdf");
            File.WriteAllBytes(basePdf, BuildPdfWithImageAndSensitiveText("PaginaBase", "TextoNormal"));
            var mergedPdf = Path.Combine(dir.FullName, "inserted.pdf");
            var insertRes = await WebPageToPdfConverter.InsertFromWebAsync(basePdf, htmlFile, 1, mergedPdf);
            Assert.Equal(2, insertRes.TotalPages);
            using (var merged = PdfDocument.Open(mergedPdf))
            {
                Assert.Contains("Resumo Executivo Web", merged.GetPage(1).Text);
                Assert.Contains("PaginaBase", merged.GetPage(2).Text);
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AiProviderRespectsOffDefaultSupportsHttpEndpointAndAppliesApprovedSuggestions()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-ai-unit-");
        try
        {
            var store = new AiProviderStore(Path.Combine(dir.FullName, "ai-provider.json"));
            var defaults = store.Load();
            Assert.False(defaults.Enabled);
            Assert.Equal("Off", defaults.ProviderKind);

            var disabled = AiProviderFactory.Create(defaults);
            Assert.False(disabled.IsEnabled);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                disabled.CompleteAsync(new AiCompletionRequest("alt-text", "", "[]")));

            var pdfPath = Path.Combine(dir.FullName, "source.pdf");
            File.WriteAllBytes(pdfPath, BuildPdfWithImageAndSensitiveText("Grafico Financeiro 2026", "Contato: sigilo@empresa.org.br"));

            var localProvider = AiProviderFactory.Create(new AiProviderSettings(Enabled: true, ProviderKind: "LocalHeuristic"));
            Assert.True(localProvider.IsEnabled);

            var altSuggestions = await AltTextSuggestionService.SuggestForPdfAsync(pdfPath, localProvider);
            var altItem = Assert.Single(altSuggestions);
            Assert.False(altItem.Approved);
            Assert.Contains("Grafico Financeiro", altItem.SuggestedAltText);

            var altOut = Path.Combine(dir.FullName, "with-alt.pdf");
            await AltTextSuggestionService.ApplyApprovedAltTextsAsync(
                pdfPath,
                altOut,
                [altItem with { Approved = true, SuggestedAltText = "Grafico aprovado humano" }]);
            var altRaw = Encoding.Latin1.GetString(File.ReadAllBytes(altOut));
            Assert.Contains("Grafico aprovado humano", altRaw);

            var redactSuggestions = await RedactionAiSuggestionService.SuggestForPdfAsync(pdfPath, localProvider);
            var emailSuggestion = Assert.Single(redactSuggestions, r => r.Category == "E-mail");
            Assert.Equal("sigilo@empresa.org.br", emailSuggestion.MatchedText);
            Assert.False(emailSuggestion.Approved);

            var redactedOut = Path.Combine(dir.FullName, "redacted.pdf");
            await RedactionAiSuggestionService.ApplyApprovedRedactionsAsync(
                pdfPath,
                redactedOut,
                [emailSuggestion with { Approved = true }]);
            using (var redDoc = PdfDocument.Open(redactedOut))
                Assert.DoesNotContain("sigilo@empresa.org.br", redDoc.GetPage(1).Text);

            // Testa provedor OpenAiCompatibleEndpoint com HttpMessageHandler mockado
            using var mockHttp = new StubHttpHandler(_ =>
            {
                var reply = new JsonObject
                {
                    ["choices"] = new JsonArray(new JsonObject
                    {
                        ["message"] = new JsonObject
                        {
                            ["content"] = "[{\"page\":1,\"figureIndex\":1,\"altText\":\"Descricao Endpoint\"}]",
                        }
                    })
                };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(reply.ToJsonString(), Encoding.UTF8, "application/json")
                };
            });

            var httpProvider = AiProviderFactory.Create(
                new AiProviderSettings(Enabled: true, ProviderKind: "OpenAiCompatibleEndpoint", EndpointUrl: "http://127.0.0.1:11434", ModelName: "llama3"),
                mockHttp);
            var httpAlt = await AltTextSuggestionService.SuggestForPdfAsync(pdfPath, httpProvider);
            Assert.Equal("Descricao Endpoint", Assert.Single(httpAlt).SuggestedAltText);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
