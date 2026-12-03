using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFStudio.App;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    private static byte[] BuildSpotProcessPdfForSession()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        const string content =
            "1 0 0 0 k 6 12 30 36 re f\n" +
            "0 0 0 1 k 52 12 30 36 re f\n" +
            "/Ink cs 1 scn 100 12 30 36 re f";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 144 72] /Resources << /ColorSpace << /Ink [/Separation /TintaEspecial /DeviceCMYK 5 0 R] >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {content.Length} >>\nstream\n{content}\nendstream")),
            (5, B("<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 1 1 0] /N 1 >>")),
        ]);
    }

    private static byte[] BuildSimpleHelveticaPdf(string text = "Batch 5 UI Test")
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

    [Fact]
    public Task PdfAAccessibleLevelsExportAndValidateThroughPrintCopyExporter() => Sta(async () =>
    {
        await using var f = new Fixture();
        foreach (var level in new[] { "PDF/A-2u", "PDF/A-3u", "PDF/A-2a", "PDF/A-3a" })
            Assert.Contains(level, PrintCopyExporter.Formats);

        var out2u = Path.Combine(f.Folder, "saida-2u.pdf");
        var out2a = Path.Combine(f.Folder, "saida-2a.pdf");
        await PrintCopyExporter.ExportAsync(f.Source, out2u, "PDF/A-2u", null, default);
        await PrintCopyExporter.ExportAsync(f.Source, out2a, "PDF/A-2a", null, default);

        Assert.Equal("PDF/A-2u", PdfXmpPacket.ReadArchiveLevel(out2u));
        Assert.Equal("PDF/A-2a", PdfXmpPacket.ReadArchiveLevel(out2a));
        Assert.True(PdfAEngine.Validate(out2u, "PDF/A-2u").IsCompliant);
        Assert.True(PdfAEngine.Validate(out2a, "PDF/A-2a").IsCompliant);
    });

    [Fact]
    public Task OutputPreviewSimulatesPaperAndInkAndAppliesInkManager() => Sta(async () =>
    {
        await using var f = new Fixture();
        File.WriteAllBytes(f.Source, BuildSpotProcessPdfForSession());
        var window = new OutputPreviewWindow(f.Source, 1) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            async Task Ready()
            {
                await window.CurrentWork;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                while (!window.Controls.IsEnabled) await Task.Delay(20, timeout.Token);
                Assert.True(window.Proof.Source is BitmapSource, window.Reading.Text);
            }
            static Color SampleAt(BitmapSource image, int pdfX, int pdfY)
            {
                var bitmap = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                var data = new byte[4];
                int px = Math.Clamp(pdfX * image.PixelWidth / 144, 0, image.PixelWidth - 1);
                int py = Math.Clamp(pdfY * image.PixelHeight / 72, 0, image.PixelHeight - 1);
                bitmap.CopyPixels(new System.Windows.Int32Rect(px, py, 1, 1), data, 4, 0);
                return Color.FromArgb(data[3], data[2], data[1], data[0]);
            }

            await Ready();
            var whiteBefore = SampleAt((BitmapSource)window.Proof.Source, 2, 2);
            var blackBefore = SampleAt((BitmapSource)window.Proof.Source, 66, 36);
            Assert.Equal(255, whiteBefore.R);
            Assert.True(blackBefore.R < 80, $"Esperava preto escuro antes da simulação, obtido R={blackBefore.R}");
            Assert.Contains("TintaEspecial", window.Plates.ItemsSource.Cast<string>());

            window.SimulatePaperInk.IsChecked = true;
            var paperWhite = SampleAt((BitmapSource)window.Proof.Source, 2, 2);
            var paperBlack = SampleAt((BitmapSource)window.Proof.Source, 66, 36);
            Assert.InRange(paperWhite.R, 246, 251);
            Assert.InRange(paperWhite.G, 241, 247);
            Assert.InRange(paperWhite.B, 231, 238);
            Assert.True(paperWhite.R > paperWhite.G && paperWhite.G > paperWhite.B);
            Assert.InRange(paperBlack.R, blackBefore.R + 1, 100);

            var aliasedOut = Path.Combine(f.Folder, "aliased-spot.pdf");
            var inkWindow = new InkManagerWindow(f.Source, _ => aliasedOut) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
            inkWindow.Show();
            try
            {
                var rows = inkWindow.InksList.ItemsSource.Cast<InkManagerWindow.InkRow>().ToArray();
                var spotRow = Assert.Single(rows, r => r.IsSpot && r.Name == "TintaEspecial");
                spotRow.SelectedAlias = "Cyan";
                inkWindow.SaveCopyButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await inkWindow.CurrentWork;
                Assert.True(File.Exists(aliasedOut));
                Assert.DoesNotContain(InkManagerEngine.ReadInks(aliasedOut), i => i.IsSpot);

                inkWindow.ConvertAllSpots.IsChecked = true;
                await inkWindow.ApplyAndCloseAsync();
                Assert.True(File.Exists(inkWindow.UpdatedPreviewPath));
                window.ApplyInkPreviewSource(inkWindow.UpdatedPreviewPath!);
            }
            finally
            {
                if (inkWindow.IsVisible) inkWindow.Close();
            }

            await Ready();
            Assert.DoesNotContain("TintaEspecial", window.Plates.ItemsSource.Cast<string>());
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task FontOptimizationWindowListsAndUnembedsEmbeddedFontsToCopy() => Sta(async () =>
    {
        await using var f = new Fixture();
        var rawPath = Path.Combine(f.Folder, "base.pdf");
        var embeddedPath = Path.Combine(f.Folder, "com-fonte.pdf");
        var destination = Path.Combine(f.Folder, "sem-fonte.pdf");
        File.WriteAllBytes(rawPath, BuildSimpleHelveticaPdf("Otimizar fontes incorporadas"));
        await PrintCopyExporter.ExportAsync(rawPath, embeddedPath, "PDF/A-2b", null, default);
        var beforeBytes = File.ReadAllBytes(embeddedPath);

        var window = new FontOptimizationWindow(embeddedPath, _ => destination)
        {
            Left = -16000, ShowInTaskbar = false, ShowActivated = false
        };
        window.Show();
        try
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                while (!window.CurrentWork.IsCompleted) await Task.Delay(20, timeout.Token);
            }
            window.SelectAllEmbeddedButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            window.UnembedButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await window.CurrentWork;

            Assert.True(File.Exists(destination));
            Assert.True(new FileInfo(destination).Length < beforeBytes.Length);
            Assert.All(FontOptimizer.InspectFonts(destination), font => Assert.False(font.IsEmbedded));
            Assert.Equal(beforeBytes, File.ReadAllBytes(embeddedPath));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task AccessibilitySetupAssistantConfiguresTagsLanguageTitleAndTabOrder() => Sta(async () =>
    {
        await using var f = new Fixture();
        var rawPath = Path.Combine(f.Folder, "sem-tags.pdf");
        var outputPath = Path.Combine(f.Folder, "configurado-acessivel.pdf");
        var sourceBytes = BuildSimpleHelveticaPdf("Assistente de acessibilidade");
        File.WriteAllBytes(rawPath, sourceBytes);

        var window = new AccessibilityAssistantWindow(rawPath, _ => outputPath)
        {
            Left = -16000, ShowInTaskbar = false, ShowActivated = false
        };
        window.Show();
        try
        {
            Assert.Equal(1, window.CurrentStep);
            window.LanguageBox.Text = "pt-BR";
            window.TitleBox.Text = "Manual Acessível Batch 5";
            window.NextStepButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(2, window.CurrentStep);
            window.AutoTagCheck.IsChecked = true;
            window.TabOrderCheck.IsChecked = true;
            window.NextStepButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(3, window.CurrentStep);

            window.ApplyButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await window.CurrentWork;

            Assert.True(File.Exists(outputPath));
            Assert.Equal(sourceBytes, File.ReadAllBytes(rawPath));
            using var reader = PdfTextObjectReader.OpenForNavigation(outputPath);
            var catalog = reader.DictionaryOf(reader.RootObjectNumber())!;
            Assert.Contains("/StructTreeRoot", catalog);
            Assert.Contains("/Lang", catalog);
            Assert.Contains("pt-BR", catalog);
            Assert.NotEmpty(window.DiagnosticText.Text);
            using var doc = PdfDocument.Open(outputPath);
            Assert.Equal("Manual Acessível Batch 5", doc.Information.Title);
        }
        finally
        {
            window.Close();
        }
    });
}
