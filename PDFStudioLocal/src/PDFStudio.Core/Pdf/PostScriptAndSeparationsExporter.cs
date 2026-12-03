using System.Text;
using BitMiracle.LibTiff.Classic;
using PDFStudio.Security;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Pdf;

public enum SeparationPrintMode
{
    HostBasedSeparationsPdf,
    InRipSeparationsPostScript
}

public sealed record SeparationPrintOptions(
    SeparationPrintMode Mode,
    IReadOnlyList<string>? SelectedPlates = null,
    int Dpi = 150,
    bool IncludeRegistrationMarks = true,
    bool SimulateOverprint = true);

public sealed record SeparationExportResult(
    string OutputPath,
    SeparationPrintMode Mode,
    IReadOnlyList<string> Plates,
    int PageCount);

/// <summary>
/// Exportação de PostScript Nível 3 (-sDEVICE=ps2write) e impressão de separações por chapa
/// (host-based PDF por chapa ou PostScript Level 3 In-RIP Separations).
/// </summary>
public static class PostScriptAndSeparationsExporter
{
    private static readonly string[] ProcessOrder = ["Cyan", "Magenta", "Yellow", "Black"];

    public static async Task<string> ExportPostScriptLevel3Async(
        string sourcePdf,
        string outputPsPath,
        int? firstPage = null,
        int? lastPage = null,
        CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(outputPsPath);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);

        var stage = Directory.CreateTempSubdirectory("pdfstudio-ps3-");
        try
        {
            var args = new List<string>
            {
                "-sDEVICE=ps2write",
                "-dLanguageLevel=3"
            };
            if (firstPage.HasValue) args.Add($"-dFirstPage={firstPage.Value}");
            if (lastPage.HasValue) args.Add($"-dLastPage={lastPage.Value}");
            args.Add("-sOutputFile=output.ps");
            args.Add("-f");
            args.Add(fullSource);

            await GhostscriptRunner.RunAsync(stage.FullName, args.ToArray(), ct).ConfigureAwait(false);
            var stagedPs = Path.Combine(stage.FullName, "output.ps");
            if (!File.Exists(stagedPs) || new FileInfo(stagedPs).Length == 0)
                throw new IOException("Ghostscript não gerou saída PostScript.");

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(stagedPs, fullDest, overwrite: true);
            return fullDest;
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    public static async Task<SeparationExportResult> ExportSeparationsAsync(
        string sourcePdf,
        string outputPath,
        SeparationPrintOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(outputPath);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);

        int pageCount;
        var pageSizes = new List<(double Width, double Height)>();
        using (var pdf = PdfDocument.Open(fullSource, PdfReadOptions.Create()))
        {
            pageCount = pdf.NumberOfPages;
            for (int p = 1; p <= pageCount; p++)
            {
                var page = pdf.GetPage(p);
                pageSizes.Add((page.Width, page.Height));
            }
        }

        if (options.Mode == SeparationPrintMode.InRipSeparationsPostScript)
        {
            var inks = InkManagerEngine.ReadInks(fullSource, ct);
            var discovered = inks.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (discovered.Count == 0)
                discovered.AddRange(ProcessOrder);

            var activePlates = options.SelectedPlates is { Count: > 0 }
                ? discovered.Where(p => options.SelectedPlates.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList()
                : discovered;
            if (activePlates.Count == 0)
                activePlates = [.. ProcessOrder];

            var stage = Directory.CreateTempSubdirectory("pdfstudio-inrip-");
            try
            {
                var rawPs = Path.Combine(stage.FullName, "raw.ps");
                await ExportPostScriptLevel3Async(fullSource, rawPs, ct: ct).ConfigureAwait(false);
                var rawText = await File.ReadAllTextAsync(rawPs, Encoding.Latin1, ct).ConfigureAwait(false);

                var orderTokens = string.Join(" ", activePlates.Select(p => $"({EscapePsLiteral(p)})"));
                var setupBlock = new StringBuilder();
                setupBlock.AppendLine($"%%DocumentProcessColors: {string.Join(" ", ProcessOrder)}");
                setupBlock.AppendLine("%%BeginSetup");
                setupBlock.AppendLine($"<< /Separations true /SeparationOrder [ {orderTokens} ] >> setpagedevice");
                setupBlock.AppendLine("%%EndSetup");

                int firstNewLine = rawText.IndexOf('\n');
                string finalPs = firstNewLine >= 0
                    ? rawText.Insert(firstNewLine + 1, setupBlock.ToString())
                    : rawText + "\n" + setupBlock;

                var destDir = Path.GetDirectoryName(fullDest);
                if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                var stageOut = fullDest + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    await File.WriteAllTextAsync(stageOut, finalPs, Encoding.Latin1, ct).ConfigureAwait(false);
                    File.Move(stageOut, fullDest, overwrite: true);
                }
                finally
                {
                    if (File.Exists(stageOut)) File.Delete(stageOut);
                }

                return new SeparationExportResult(fullDest, options.Mode, activePlates, pageCount);
            }
            finally
            {
                try { stage.Delete(recursive: true); } catch { }
            }
        }

        // Host-based separation PDF (1 página por chapa separada)
        var dpi = Math.Clamp(options.Dpi, 72, 600);
        var hostStage = Directory.CreateTempSubdirectory("pdfstudio-hostsep-");
        try
        {
            await GhostscriptRunner.RunAsync(
                hostStage.FullName,
                [
                    "-sDEVICE=tiffsep",
                    options.SimulateOverprint ? "-dOverprint=/enable" : "-dOverprint=/disable",
                    "-dUseCropBox",
                    $"-r{dpi}",
                    "-sOutputFile=sep-%04d.tif",
                    "-f",
                    fullSource
                ],
                ct).ConfigureAwait(false);

            var plateNames = new List<string>();
            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            var stagedPdf = fullDest + $".{Guid.NewGuid():N}.tmp";
            int exportedPages = 0;

            try
            {
                using (var outStream = new FileStream(stagedPdf, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var doc = SKDocument.CreatePdf(outStream))
                {
                    for (int p = 1; p <= pageCount; p++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var (pw, ph) = pageSizes[p - 1];
                        string prefix = $"sep-{p:D4}(";
                        var tifs = Directory.EnumerateFiles(hostStage.FullName, $"sep-{p:D4}(*).tif")
                            .Select(path =>
                            {
                                var file = Path.GetFileName(path);
                                var plate = file[prefix.Length..^5];
                                return (Path: path, Plate: plate);
                            })
                            .OrderBy(item => PlateSortKey(item.Plate))
                            .ThenBy(item => item.Plate, StringComparer.OrdinalIgnoreCase)
                            .ToList();

                        if (options.SelectedPlates is { Count: > 0 })
                        {
                            tifs = tifs
                                .Where(t => options.SelectedPlates.Contains(t.Plate, StringComparer.OrdinalIgnoreCase))
                                .ToList();
                        }

                        foreach (var (tifPath, plate) in tifs)
                        {
                            if (!plateNames.Contains(plate, StringComparer.OrdinalIgnoreCase))
                                plateNames.Add(plate);

                            using var bitmap = LoadGrayscaleTiffAsSkBitmap(tifPath);
                            using var skImage = SKImage.FromBitmap(bitmap);
                            using var canvas = doc.BeginPage((float)pw, (float)ph);
                            canvas.Clear(SKColors.White);

                            float margin = options.IncludeRegistrationMarks ? 22f : 8f;
                            var targetRect = new SKRect(margin, margin + 12f, (float)pw - margin, (float)ph - margin);
                            canvas.DrawImage(skImage, targetRect, new SKSamplingOptions(SKFilterMode.Linear));

                            using var labelPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                            using var labelFont = new SKFont(SKTypeface.Default, 9f);
                            canvas.DrawText($"Página {p} · Chapa: {plate}", margin, 14f, SKTextAlign.Left, labelFont, labelPaint);

                            if (options.IncludeRegistrationMarks)
                                DrawRegistrationMarks(canvas, (float)pw, (float)ph);

                            doc.EndPage();
                            exportedPages++;
                        }
                    }

                    doc.Close();
                }

                if (exportedPages == 0)
                    throw new IOException("Nenhuma chapa selecionada foi gerada.");

                File.Move(stagedPdf, fullDest, overwrite: true);
                return new SeparationExportResult(fullDest, options.Mode, plateNames, exportedPages);
            }
            finally
            {
                if (File.Exists(stagedPdf)) File.Delete(stagedPdf);
            }
        }
        finally
        {
            try { hostStage.Delete(recursive: true); } catch { }
        }
    }

    private static int PlateSortKey(string plate)
    {
        int idx = Array.FindIndex(ProcessOrder, p => string.Equals(p, plate, StringComparison.OrdinalIgnoreCase));
        return idx >= 0 ? idx : ProcessOrder.Length;
    }

    private static SKBitmap LoadGrayscaleTiffAsSkBitmap(string path)
    {
        using var tiff = Tiff.Open(path, "r") ?? throw new IOException($"Falha ao abrir TIFF '{path}'.");
        int width = tiff.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
        int height = tiff.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        int photometric = tiff.GetField(TiffTag.PHOTOMETRIC)?[0].ToInt() ?? (int)Photometric.MINISWHITE;
        int stride = tiff.ScanlineSize();
        var scanline = new byte[stride];

        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var pixels = bitmap.GetPixelSpan();

        for (int y = 0; y < height; y++)
        {
            tiff.ReadScanline(scanline, y);
            int rowOffset = y * width * 4;
            for (int x = 0; x < width && x < scanline.Length; x++)
            {
                byte v = scanline[x];
                byte luminance = photometric == (int)Photometric.MINISBLACK ? v : (byte)(255 - v);
                int idx = rowOffset + (x * 4);
                pixels[idx] = luminance;
                pixels[idx + 1] = luminance;
                pixels[idx + 2] = luminance;
                pixels[idx + 3] = 255;
            }
        }

        return bitmap;
    }

    private static void DrawRegistrationMarks(SKCanvas canvas, float w, float h)
    {
        using var paint = new SKPaint
        {
            Color = SKColors.Black,
            StrokeWidth = 0.75f,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke
        };

        var centers = new[]
        {
            new SKPoint(11f, 11f),
            new SKPoint(w - 11f, 11f),
            new SKPoint(11f, h - 11f),
            new SKPoint(w - 11f, h - 11f)
        };
        foreach (var c in centers)
        {
            canvas.DrawCircle(c, 4.5f, paint);
            canvas.DrawLine(c.X - 7f, c.Y, c.X + 7f, c.Y, paint);
            canvas.DrawLine(c.X, c.Y - 7f, c.X, c.Y + 7f, paint);
        }
    }

    private static string EscapePsLiteral(string plate) =>
        plate.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("(", "\\(", StringComparison.Ordinal)
             .Replace(")", "\\)", StringComparison.Ordinal);
}
