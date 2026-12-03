using System.IO;
using System.Text;
using OpenCvSharp;
using PDFStudio.App;
using PDFStudio.Core.Ai;
using PDFStudio.Imaging;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] CreateBatch11ImageAndPiiPdf()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var pixels = new byte[12 * 12 * 3];
        for (int i = 0; i < pixels.Length; i += 3)
        {
            pixels[i] = 20;
            pixels[i + 1] = 80;
            pixels[i + 2] = 170;
        }
        var hex = Convert.ToHexString(pixels) + ">";
        const string body = "q 90 0 0 60 36 180 cm /Im1 Do Q BT /F1 12 Tf 36 150 Td (Grafico Vendas 2026) Tj 0 -24 Td (Email: privado@cliente.com.br) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 300] /Resources << /Font << /F1 6 0 R >> /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {body.Length} >>\nstream\n{body}\nendstream")),
            (5, B($"<< /Type /XObject /Subtype /Image /Width 12 /Height 12 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length {hex.Length} >>\nstream\n{hex}\nendstream")),
            (6, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    [Fact]
    public Task CameraDocumentTypesAppearAndProcessInImagePreprocessWindow() => Sta(async () =>
    {
        using var sample = new Mat(180, 260, MatType.CV_8UC3, new Scalar(235, 235, 230));
        Cv2.Rectangle(sample, new OpenCvSharp.Rect(20, 20, 220, 140), new Scalar(250, 250, 250), -1);
        Cv2.PutText(sample, "QUADRO", new OpenCvSharp.Point(40, 100), HersheyFonts.HersheySimplex, 0.9, new Scalar(15, 15, 15), 2);

        var window = new ImagePreprocessWindow(sample, PreprocessProfile.CameraWhiteboard)
        {
            Left = -16000, ShowInTaskbar = false, ShowActivated = false
        };
        window.Show();
        try
        {
            Assert.Contains(window.ViewModel.Profiles, p => p.Value == PreprocessProfile.CameraWhiteboard);
            Assert.Contains(window.ViewModel.Profiles, p => p.Value == PreprocessProfile.CameraBusinessCard);
            Assert.Contains(window.ViewModel.Profiles, p => p.Value == PreprocessProfile.CameraForm);

            foreach (var profile in new[] { PreprocessProfile.CameraWhiteboard, PreprocessProfile.CameraBusinessCard, PreprocessProfile.CameraForm })
            {
                window.ViewModel.SelectedProfile = window.ViewModel.Profiles.Single(p => p.Value == profile);
                await window.ViewModel.ApplyAsync();
                Assert.NotNull(window.ViewModel.AfterImage);
            }

            var cleanupWindow = new ImagePreprocessWindow(sample, PreprocessProfile.PaperBackground, cleanupOnly: true)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            try
            {
                Assert.Equal(5, cleanupWindow.ViewModel.Profiles.Count);
            }
            finally
            {
                cleanupWindow.Close();
            }
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task MrcCompressionWindowCompressesScannedPdfAndSavesSmallerCopy() => Sta(async () =>
    {
        await using var f = new Fixture();
        var scanPdf = Path.Combine(f.Folder, "raw-scan.pdf");
        var mrcOut = Path.Combine(f.Folder, "mrc-out.pdf");

        int w = 800, h = 1000;
        using var bmp = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(245, 243, 238));
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var font = new SKFont(SKTypeface.Default, 36f);
            canvas.DrawText("Documento Digitalizado MRC", 70f, 150f, SKTextAlign.Left, font, paint);
        }

        var rawRgb = new byte[w * h * 3];
        var span = bmp.GetPixelSpan();
        for (int i = 0, d = 0; i < w * h; i++, d += 3)
        {
            int p = i * 4;
            rawRgb[d] = span[p];
            rawRgb[d + 1] = span[p + 1];
            rawRgb[d + 2] = span[p + 2];
        }

        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        byte[] img = [
            ..B($"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length {rawRgb.Length} >>\nstream\n"),
            ..rawRgb,
            ..B("\nendstream")
        ];
        const string body = "q 595 0 0 743 0 0 cm /Im0 Do Q";
        File.WriteAllBytes(scanPdf, SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 743] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {body.Length} >>\nstream\n{body}\nendstream")),
            (5, img)
        ]));

        var window = new MrcCompressionWindow(scanPdf)
        {
            Left = -16000, ShowInTaskbar = false, ShowActivated = false
        };
        window.Show();
        try
        {
            window.DpiChoice.SelectedValue = "150";
            var res = await window.CompressToPathAsync(mrcOut);
            Assert.True(res.OutputBytes < res.InputBytes / 4);
            Assert.True(File.Exists(mrcOut));

            await f.Vm.OpenFileAsync(mrcOut);
            Assert.NotNull(f.Vm.Viewer);
            Assert.Equal(1, f.Vm.CurrentRevisionPageCount);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task WebPageToPdfWindowCreatesPdfAndInsertsPagesFromWeb() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-web-win-");
        try
        {
            var htmlPath = Path.Combine(tempDir.FullName, "pagina.html");
            File.WriteAllText(htmlPath, "<html><head><title>Ficha Web</title></head><body><h1>Conteudo Web Inserido</h1><p>Detalhe da pagina.</p></body></html>");

            var createdPdf = Path.Combine(tempDir.FullName, "web-criado.pdf");
            var createWin = new WebPageToPdfWindow()
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            createWin.Show();
            try
            {
                createWin.UrlBox.Text = htmlPath;
                var res = await createWin.ConvertToPathAsync(createdPdf);
                Assert.Equal(1, res.PageCount);
                using var doc = PdfDocument.Open(createdPdf);
                Assert.Contains("Conteudo Web Inserido", doc.GetPage(1).Text);
            }
            finally
            {
                createWin.Close();
            }

            var basePdf = Path.Combine(tempDir.FullName, "base.pdf");
            File.WriteAllBytes(basePdf, CreateBatch11ImageAndPiiPdf());
            var insertedPdf = Path.Combine(tempDir.FullName, "com-web.pdf");

            var insertWin = new WebPageToPdfWindow(basePdf, 1)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            insertWin.Show();
            try
            {
                insertWin.UrlBox.Text = htmlPath;
                var insRes = await insertWin.InsertIntoPathAsync(insertedPdf, 2);
                Assert.Equal(2, insRes.TotalPages);
                using var merged = PdfDocument.Open(insertedPdf);
                Assert.Contains("Grafico Vendas", merged.GetPage(1).Text);
                Assert.Contains("Conteudo Web Inserido", merged.GetPage(2).Text);
            }
            finally
            {
                insertWin.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });

    [Fact]
    public Task AiAssistantWindowRespectsOffByDefaultAndAppliesApprovedAltTextAndRedactions() => Sta(async () =>
    {
        var tempDir = Directory.CreateTempSubdirectory("pdfstudio-ai-win-");
        try
        {
            var srcPdf = Path.Combine(tempDir.FullName, "doc.pdf");
            var altOut = Path.Combine(tempDir.FullName, "doc-alt.pdf");
            var redactOut = Path.Combine(tempDir.FullName, "doc-redact.pdf");
            File.WriteAllBytes(srcPdf, CreateBatch11ImageAndPiiPdf());

            var store = new AiProviderStore(Path.Combine(tempDir.FullName, "ai-provider.json"));
            var window = new AiAssistantWindow(srcPdf, store)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            window.Show();
            try
            {
                Assert.False(window.EnableAiCheck.IsChecked == true);
                await Assert.ThrowsAsync<InvalidOperationException>(() => window.GenerateAltTextSuggestionsAsync());

                window.EnableAiCheck.IsChecked = true;
                window.ProviderKindChoice.SelectedItem = "LocalHeuristic";
                var saved = window.SaveProviderSettings();
                Assert.True(saved.Enabled);

                var altItems = await window.GenerateAltTextSuggestionsAsync();
                var alt = Assert.Single(altItems);
                Assert.False(alt.Approved);
                alt.SuggestedAltText = "Grafico de Vendas Revisado";
                alt.Approved = true;
                await window.ApplyApprovedAltTextsToPathAsync(altOut);
                Assert.Contains("Grafico de Vendas Revisado", Encoding.Latin1.GetString(File.ReadAllBytes(altOut)));

                var redactItems = await window.GenerateRedactionSuggestionsAsync();
                var email = Assert.Single(redactItems, r => r.Category == "E-mail");
                Assert.Equal("privado@cliente.com.br", email.MatchedText);
                Assert.False(email.Approved);
                email.Approved = true;
                await window.ApplyApprovedRedactionsToPathAsync(redactOut);
                using var clean = PdfDocument.Open(redactOut);
                Assert.DoesNotContain("privado@cliente.com.br", clean.GetPage(1).Text);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    });
}
