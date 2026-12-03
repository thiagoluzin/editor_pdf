using System.IO;
using System.Text;
using PDFStudio.App;
using PDFStudio.Core.Multimedia;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] BuildBatch14Pdf(string label)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string safe = label.Replace("(", "\\(").Replace(")", "\\)");
        string stream = $"BT /F1 11 Tf 40 260 Td ({safe}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 400] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    [Fact]
    public Task MultimediaSoundRichMediaPosterAndPreservationWorkInStudioWindow() => Sta(() =>
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-app-b14-media-");
        try
        {
            var srcPdf = Path.Combine(dir.FullName, "doc.pdf");
            var p1 = Path.Combine(dir.FullName, "p1.pdf");
            var p2 = Path.Combine(dir.FullName, "p2.pdf");
            var p3 = Path.Combine(dir.FullName, "p3.pdf");
            var p4 = Path.Combine(dir.FullName, "p4.pdf");
            var mediaClip = Path.Combine(dir.FullName, "clip.mp4");
            var posterPng = Path.Combine(dir.FullName, "poster-out.png");
            File.WriteAllBytes(srcPdf, BuildBatch14Pdf("Pagina Studio Multimida"));
            File.WriteAllBytes(mediaClip, Encoding.ASCII.GetBytes("FAKE_MP4_STREAM_FOR_APP_TEST"));

            var win = new MultimediaAnd3DStudioWindow(srcPdf, initialTabIndex: 0)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            win.Show();
            try
            {
                Assert.Equal(0, win.SelectedTabIndex);
                _ = win.AddSoundToPath(p1);
                _ = win.AddScreenToPath(p2, mediaClip);
                _ = win.AddRichMediaToPath(p3, mediaClip);
                _ = win.AddActionToPath(p4, "Sound", "Tocar Nota");

                Assert.Equal(4, win.MediaAnnotationCount);
                var renderedPoster = win.RenderPosterToPath(2, posterPng);
                Assert.True(new FileInfo(renderedPoster).Length > 400);

                var extractedWav = win.ExtractMediaToDirectory(0, Path.Combine(dir.FullName, "play"));
                Assert.True(File.Exists(extractedWav));
                Assert.EndsWith(".wav", extractedWav, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                win.Close();
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ThreeDModelTreeAndViewportRenderWorkInStudioWindow() => Sta(() =>
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-app-b14-3d-");
        try
        {
            var srcPdf = Path.Combine(dir.FullName, "base.pdf");
            var pdf3d = Path.Combine(dir.FullName, "com-3d.pdf");
            File.WriteAllBytes(srcPdf, BuildBatch14Pdf("Vista 3D"));

            var win = new MultimediaAnd3DStudioWindow(srcPdf, initialTabIndex: 1)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            win.Show();
            try
            {
                Assert.Equal(1, win.SelectedTabIndex);
                _ = win.EmbedMinimal3DToPath(pdf3d, "MotorTeste", ["BlocoMotor", "Eixo", "Carcaca"]);
                Assert.Equal(1, win.Model3DCount);
                Assert.NotNull(win.LastRendered3DPngBytes);
                var beforeBytes = win.LastRendered3DPngBytes!.ToArray();

                win.SetNodeVisibility("mesh:0", visible: false);
                Assert.NotNull(win.LastRendered3DPngBytes);
                Assert.False(beforeBytes.SequenceEqual(win.LastRendered3DPngBytes!));
            }
            finally
            {
                win.Close();
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task VirtualPdfPrinterTabConvertsSpoolJobsInStudioWindow() => Sta(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-app-b14-print-");
        try
        {
            var spoolDir = Path.Combine(dir.FullName, "spool");
            var outDir = Path.Combine(dir.FullName, "saida");
            Directory.CreateDirectory(spoolDir);
            Directory.CreateDirectory(outDir);

            File.WriteAllText(
                Path.Combine(spoolDir, "nota_spool.ps"),
                "%!PS-Adobe-3.0\n/Helvetica findfont 14 scalefont setfont\n72 700 moveto (Impressora Virtual App STA) show\nshowpage\n%%EOF\n",
                Encoding.ASCII);

            var win = new MultimediaAnd3DStudioWindow(initialTabIndex: 2)
            {
                Left = -16000, ShowInTaskbar = false, ShowActivated = false
            };
            win.Show();
            try
            {
                Assert.Equal(2, win.SelectedTabIndex);
                Assert.True(win.InstalledPrinterCount >= 1);
                var results = await win.ProcessSpoolToResultsAsync(spoolDir, outDir);
                var single = Assert.Single(results);
                Assert.True(single.Success, single.Message);
                using var doc = PdfDocument.Open(single.OutputPdf);
                Assert.Contains("App STA", doc.GetPage(1).Text);
            }
            finally
            {
                win.Close();
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    });
}
