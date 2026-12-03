using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Multimedia;
using PDFStudio.Core.Printing;
using PDFStudio.Tests.Unit.Support;
using SkiaSharp;
using UglyToad.PdfPig;
using Xunit;

namespace PDFStudio.Tests.Unit.Core;

public sealed class Batch14Multimedia3DAndPdfPrinterTests
{
    private static byte[] BuildSimplePdf(string label)
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        string stream = $"BT /F1 12 Tf 48 260 Td ({label}) Tj ET";
        return SyntheticPdf.Write([
            (1, B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2, B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3, B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 400] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4, B($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream")),
            (5, B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
        ]);
    }

    private static byte[] BuildCustomPosterPng()
    {
        using var bmp = new SKBitmap(160, 90, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(185, 28, 28));
        using var p = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var font = new SKFont { Size = 18 };
        canvas.DrawText("POSTER TESTE", 16, 52, SKTextAlign.Left, font, p);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void SoundCommentsScreenRenditionsRichMediaPosterActionsAndPreservationWork()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-b14-media-");
        try
        {
            var basePdf = Path.Combine(dir.FullName, "base.pdf");
            var step1 = Path.Combine(dir.FullName, "s1-sound.pdf");
            var step2 = Path.Combine(dir.FullName, "s2-screen.pdf");
            var step3 = Path.Combine(dir.FullName, "s3-richmedia.pdf");
            var step4 = Path.Combine(dir.FullName, "s4-3d.pdf");
            var step5 = Path.Combine(dir.FullName, "s5-actions.pdf");
            var rewritten = Path.Combine(dir.FullName, "rewritten.pdf");
            File.WriteAllBytes(basePdf, BuildSimplePdf("Pagina Multimida"));

            var wav = PdfMultimediaAndSoundEngine.GenerateToneWav(523.25, 0.25, 8000);
            int soundObj = PdfMultimediaAndSoundEngine.AddSoundComment(basePdf, step1, 1, wav, "Nota Voz 1");

            var fakeMp4 = Encoding.ASCII.GetBytes("\0\0\0\x18ftypmp42\0\0\0\0mp42isomFAKE_VIDEO_PAYLOAD_BATCH14");
            var mediaFile = Path.Combine(dir.FullName, "demo-clip.mp4");
            File.WriteAllBytes(mediaFile, fakeMp4);

            int screenObj = PdfMultimediaAndSoundEngine.AddScreenRenditionAnnotation(step1, step2, 1, mediaFile, "video/mp4", "Clipe Legado");
            int richObj = PdfMultimediaAndSoundEngine.AddRichMediaAnnotation(step2, step3, 1, mediaFile, "Video RichMedia", posterPngBytes: BuildCustomPosterPng());
            int model3dObj = Pdf3DModelEngine.Add3DAnnotation(step3, step4, 1, Pdf3DModelEngine.CreateMinimalU3DModel("Turbina"), "Turbina");
            int actionSoundObj = PdfMultimediaAndSoundEngine.AddMediaAction(step4, step5, 1, "Sound", "Botao Tocar Som", soundWavBytes: wav);
            var step6 = Path.Combine(dir.FullName, "s6-goto3d.pdf");
            int action3dObj = PdfMultimediaAndSoundEngine.AddMediaAction(step5, step6, 1, "GoTo3DView", "Ir Vista Frontal", target3DAnnotObjNum: model3dObj, viewName: "Frontal");

            var items = PdfMultimediaAndSoundEngine.InspectMultimedia(step6);
            Assert.Equal(6, items.Count);
            Assert.Contains(items, i => i.ObjectNumber == soundObj && i.Subtype == "Sound" && i.HasPosterAppearance);
            Assert.Contains(items, i => i.ObjectNumber == screenObj && i.Subtype == "Screen" && i.MediaFileName == "demo-clip.mp4");
            Assert.Contains(items, i => i.ObjectNumber == richObj && i.Subtype == "RichMedia" && i.HasPosterAppearance);
            Assert.Contains(items, i => i.ObjectNumber == actionSoundObj && i.ActionType == "Sound");
            Assert.Contains(items, i => i.ObjectNumber == action3dObj && i.ActionType == "GoTo3DView");

            var extractedDir = Path.Combine(dir.FullName, "extracted");
            var extractedWav = PdfMultimediaAndSoundEngine.ExtractMediaForPlayback(step6, soundObj, extractedDir);
            var roundtripWav = PdfMultimediaAndSoundEngine.ParseWav(File.ReadAllBytes(extractedWav));
            Assert.Equal(8000, roundtripWav.SampleRate);
            Assert.Equal(1, roundtripWav.Channels);
            Assert.True(roundtripWav.PcmData.Length >= 3900);

            var extractedMp4 = PdfMultimediaAndSoundEngine.ExtractMediaForPlayback(step6, screenObj, extractedDir);
            Assert.Equal(fakeMp4, File.ReadAllBytes(extractedMp4));

            var extractedRichDir = Path.Combine(dir.FullName, "extracted-rich");
            var extractedRich = PdfMultimediaAndSoundEngine.ExtractMediaForPlayback(step6, richObj, extractedRichDir);
            Assert.Equal(fakeMp4, File.ReadAllBytes(extractedRich));

            var posterOut = Path.Combine(dir.FullName, "poster.png");
            PdfMultimediaAndSoundEngine.RenderPosterPng(step6, richObj, posterOut, 320, 180);
            using (var decodedPoster = SKBitmap.Decode(posterOut))
            {
                Assert.NotNull(decodedPoster);
                Assert.Equal(320, decodedPoster!.Width);
                Assert.Equal(180, decodedPoster.Height);
            }

            var qpdf = new QpdfTool();
            var rwRes = qpdf.Run([step6, rewritten], CancellationToken.None);
            Assert.True(rwRes.Success, rwRes.StandardError);
            var preservation = PdfMultimediaAndSoundEngine.VerifyPreservationRoundTrip(step6, rewritten);
            Assert.True(preservation.AllPreserved, string.Join("; ", preservation.Differences));
            Assert.Equal(5, preservation.OutputMediaCount);
            Assert.Equal(1, preservation.Output3DCount);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ThreeDU3DPrcEmbedInspectModelTreeAndRenderModesWork()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-b14-3d-");
        try
        {
            var basePdf = Path.Combine(dir.FullName, "base.pdf");
            var pdfWithU3d = Path.Combine(dir.FullName, "u3d.pdf");
            var pdfWithBoth = Path.Combine(dir.FullName, "u3d-prc.pdf");
            File.WriteAllBytes(basePdf, BuildSimplePdf("Cena 3D"));

            var u3dBytes = Pdf3DModelEngine.CreateMinimalU3DModel("EngrenagemCAD", ["CorpoPrincipal", "EixoCentral", "FlangeExterno"]);
            Pdf3DModelEngine.Add3DAnnotation(basePdf, pdfWithU3d, 1, u3dBytes, "Engrenagem U3D");

            var prcBytes = Encoding.ASCII.GetBytes("PRC\x01\0\0\0\0\nPARTS:CascoPRC;TampaSuperior\nEND");
            Pdf3DModelEngine.Add3DAnnotation(pdfWithU3d, pdfWithBoth, 1, prcBytes, "Conjunto PRC");

            var models = Pdf3DModelEngine.Inspect3DAnnotations(pdfWithBoth);
            Assert.Equal(2, models.Count);
            var u3dModel = Assert.Single(models, m => m.Format == "U3D");
            var prcModel = Assert.Single(models, m => m.Format == "PRC");

            Assert.Equal(3, u3dModel.Views.Count);
            Assert.Contains(u3dModel.Views, v => v.ExternalName == "Isometric");
            Assert.Contains(u3dModel.Views, v => v.ExternalName == "Frontal");

            var sceneGroup = Assert.Single(u3dModel.ModelTreeRoot.Children, n => n.Kind == "Group");
            var meshes = sceneGroup.Children.Where(c => c.Kind == "Mesh").ToArray();
            Assert.Equal(3, meshes.Length);
            Assert.Contains(meshes, m => m.Name == "CorpoPrincipal");

            var prcGroup = Assert.Single(prcModel.ModelTreeRoot.Children, n => n.Kind == "Group");
            Assert.Contains(prcGroup.Children, n => n.Name == "CascoPRC");

            var pngDefault = Pdf3DModelEngine.Render3DPreviewPngBytes(u3dModel, new Pdf3DRenderState("SolidWireframe", 35, 25));
            var pngHidden = Pdf3DModelEngine.Render3DPreviewPngBytes(u3dModel, new Pdf3DRenderState("SolidWireframe", 35, 25, 1.0, new HashSet<string> { meshes[0].Id }));
            var pngWire = Pdf3DModelEngine.Render3DPreviewPngBytes(u3dModel, new Pdf3DRenderState("Wireframe", 0, 0));

            Assert.False(pngDefault.SequenceEqual(pngHidden));
            Assert.False(pngDefault.SequenceEqual(pngWire));

            var previewOut = Path.Combine(dir.FullName, "viewport.png");
            Pdf3DModelEngine.Render3DPreviewPng(u3dModel, new Pdf3DRenderState("Transparent", 45, 20), previewOut);
            Assert.True(new FileInfo(previewOut).Length > 1000);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task VirtualPdfPrinterListsSpoolersAndConvertsPostScriptImageAndTextJobs()
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-b14-printer-");
        try
        {
            var printers = VirtualPdfPrinterService.ListInstalledPrinters();
            Assert.NotNull(printers);

            var spoolDir = Path.Combine(dir.FullName, "spool");
            var outputDir = Path.Combine(dir.FullName, "out");
            var cfgPath = Path.Combine(dir.FullName, "printer-cfg.json");
            var cfg = new PdfPrinterQueueConfig("PDF Studio Local PDF Printer", spoolDir, outputDir, DeleteProcessedSpoolFiles: false);
            VirtualPdfPrinterService.SaveConfig(cfg, cfgPath);
            var loaded = VirtualPdfPrinterService.LoadConfig(cfgPath);
            Assert.Equal(cfg.PrinterName, loaded.PrinterName);
            Assert.Equal(cfg.SpoolDirectory, loaded.SpoolDirectory);

            var psFile = Path.Combine(spoolDir, "trabalho_postscript.ps");
            File.WriteAllText(psFile, "%!PS-Adobe-3.0\n/Helvetica findfont 14 scalefont setfont\n72 700 moveto (Impressao PostScript Batch 14) show\nshowpage\n%%EOF\n", Encoding.ASCII);

            var imgFile = Path.Combine(spoolDir, "trabalho_imagem.png");
            File.WriteAllBytes(imgFile, BuildCustomPosterPng());

            var txtFile = Path.Combine(spoolDir, "trabalho_texto.txt");
            File.WriteAllText(txtFile, "Relatorio de impressao virtual PDF Studio Local\nLinha 2 de teste.", Encoding.UTF8);

            var results = await VirtualPdfPrinterService.ProcessSpoolFolderAsync(loaded);
            Assert.Equal(3, results.Count);
            Assert.All(results, r =>
            {
                Assert.True(r.Success, r.Message);
                Assert.True(File.Exists(r.OutputPdf));
                using var doc = PdfDocument.Open(r.OutputPdf);
                Assert.True(doc.NumberOfPages >= 1);
            });

            var psResult = Assert.Single(results, r => r.SourceFile.EndsWith(".ps", StringComparison.OrdinalIgnoreCase));
            using (var psPdf = PdfDocument.Open(psResult.OutputPdf))
                Assert.Contains("Batch 14", psPdf.GetPage(1).Text);

            var script = VirtualPdfPrinterService.BuildWindowsPrintPortScript(loaded);
            Assert.Contains("Add-PrinterPort", script);
            Assert.Contains(loaded.PrinterName, script);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
