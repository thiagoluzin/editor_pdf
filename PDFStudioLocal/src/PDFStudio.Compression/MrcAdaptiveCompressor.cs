using System.Globalization;
using System.IO.Compression;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using SkiaSharp;

namespace PDFStudio.Compression;

public sealed record MrcCompressionOptions(
    int MaskDpi = 200,
    int BackgroundScaleDivisor = 3,
    int ForegroundScaleDivisor = 2,
    int BackgroundJpegQuality = 55,
    int ForegroundJpegQuality = 65,
    int ThresholdBias = 0);

public sealed record MrcCompressionResult(
    string OutputPath,
    int PageCount,
    long InputBytes,
    long OutputBytes,
    double CompressionRatio,
    int MaskDpi,
    int BackgroundDpi);

/// <summary>
/// Compressor adaptativo MRC (Mixed Raster Content) em 3 camadas para digitalizações:
/// separa fundo comprimido em baixa resolução, camada de tinta (foreground) e máscara binária 1-bit Flate (/ImageMask).
/// </summary>
public static class MrcAdaptiveCompressor
{
    public static async Task<MrcCompressionResult> CompressPdfAsync(
        string sourcePdf,
        string destinationPdf,
        MrcCompressionOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new MrcCompressionOptions();
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource))
            throw new FileNotFoundException("PDF não encontrado.", fullSource);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um caminho de saída diferente do arquivo original.");

        var maskDpi = Math.Clamp(options.MaskDpi, 72, 600);
        var bgDiv = Math.Clamp(options.BackgroundScaleDivisor, 1, 8);
        long inputBytes = new FileInfo(fullSource).Length;

        var stage = Directory.CreateTempSubdirectory("pdfstudio-mrc-");
        try
        {
            await GhostscriptRunner.RunAsync(
                stage.FullName,
                [
                    "-sDEVICE=png16m",
                    $"-r{maskDpi}",
                    "-dUseCropBox",
                    "-sOutputFile=page-%04d.png",
                    "-f",
                    fullSource
                ],
                ct).ConfigureAwait(false);

            var pngFiles = Directory.EnumerateFiles(stage.FullName, "page-*.png")
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (pngFiles.Length == 0)
                throw new IOException("Nenhuma página rasterizada para compressão MRC.");

            var bitmaps = new List<SKBitmap>(pngFiles.Length);
            try
            {
                foreach (var png in pngFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    var bmp = SKBitmap.Decode(png) ?? throw new IOException($"Falha ao decodificar '{png}'.");
                    bitmaps.Add(bmp);
                }

                var rawMrcPdf = Path.Combine(stage.FullName, "raw-mrc.pdf");
                CompressBitmapsToPdf(bitmaps, rawMrcPdf, options, ct);

                var compactedPdf = Path.Combine(stage.FullName, "compacted.pdf");
                var qpdf = new QpdfTool();
                var res = qpdf.Run([rawMrcPdf, "--object-streams=generate", compactedPdf], ct);
                var finalSource = res.Success && File.Exists(compactedPdf) ? compactedPdf : rawMrcPdf;

                var destDir = Path.GetDirectoryName(fullDest);
                if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                File.Move(finalSource, fullDest, overwrite: true);

                long outputBytes = new FileInfo(fullDest).Length;
                double ratio = inputBytes > 0 ? (double)outputBytes / inputBytes : 1.0;
                return new MrcCompressionResult(
                    fullDest,
                    bitmaps.Count,
                    inputBytes,
                    outputBytes,
                    ratio,
                    maskDpi,
                    Math.Max(18, maskDpi / bgDiv));
            }
            finally
            {
                foreach (var bmp in bitmaps) bmp.Dispose();
            }
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    public static void CompressBitmapsToPdf(
        IReadOnlyList<SKBitmap> pages,
        string outputPdf,
        MrcCompressionOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0) throw new ArgumentException("Informe pelo menos uma página.", nameof(pages));
        options ??= new MrcCompressionOptions();

        var maskDpi = Math.Clamp(options.MaskDpi, 72, 600);
        var bgDiv = Math.Clamp(options.BackgroundScaleDivisor, 1, 8);
        var fgDiv = Math.Clamp(options.ForegroundScaleDivisor, 1, 6);
        var bgQuality = Math.Clamp(options.BackgroundJpegQuality, 15, 95);
        var fgQuality = Math.Clamp(options.ForegroundJpegQuality, 20, 95);

        using var ms = new MemoryStream();
        var offsets = new Dictionary<int, long>();
        void WriteAscii(string text) => ms.Write(Encoding.ASCII.GetBytes(text));

        WriteAscii("%PDF-1.5\n%\xE2\xE3\xCF\xD3\n");

        int nextObj = 3; // 1 = Catalog, 2 = Pages
        var pageObjNums = new List<int>(pages.Count);

        void EmitObject(int objNum, byte[] dictHeaderAndTail)
        {
            offsets[objNum] = ms.Position;
            WriteAscii($"{objNum} 0 obj\n");
            ms.Write(dictHeaderAndTail);
            WriteAscii("\nendobj\n");
        }

        void EmitStream(int objNum, string dictEntries, byte[] payload)
        {
            offsets[objNum] = ms.Position;
            WriteAscii($"{objNum} 0 obj\n<< {dictEntries} /Length {payload.Length} >>\nstream\n");
            ms.Write(payload);
            WriteAscii("\nendstream\nendobj\n");
        }

        foreach (var srcBitmap in pages)
        {
            ct.ThrowIfCancellationRequested();
            using var rgba = srcBitmap.ColorType == SKColorType.Rgba8888
                ? srcBitmap.Copy()
                : srcBitmap.Copy(SKColorType.Rgba8888);
            int w = rgba.Width;
            int h = rgba.Height;
            double pw = w * 72.0 / maskDpi;
            double ph = h * 72.0 / maskDpi;

            var (bgJpeg, fgJpeg, maskFlate, hasForeground) = BuildMrcLayers(
                rgba,
                bgDiv,
                fgDiv,
                bgQuality,
                fgQuality,
                options.ThresholdBias);

            int bgObj = nextObj++;
            EmitStream(
                bgObj,
                $"/Type /XObject /Subtype /Image /Width {bgJpeg.Width} /Height {bgJpeg.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",
                bgJpeg.Bytes);

            var contentSb = new StringBuilder();
            contentSb.Append(FormattableString.Invariant($"q {pw:0.###} 0 0 {ph:0.###} 0 0 cm /ImBg Do Q\n"));

            var xobjectsSb = new StringBuilder();
            xobjectsSb.Append($"/ImBg {bgObj} 0 R");

            if (hasForeground && fgJpeg.Bytes.Length > 0 && maskFlate.Length > 0)
            {
                int maskObj = nextObj++;
                EmitStream(
                    maskObj,
                    $"/Type /XObject /Subtype /Image /Width {w} /Height {h} /BitsPerComponent 1 /ImageMask true /Decode [0 1] /Filter /FlateDecode",
                    maskFlate);

                int fgObj = nextObj++;
                EmitStream(
                    fgObj,
                    $"/Type /XObject /Subtype /Image /Width {fgJpeg.Width} /Height {fgJpeg.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Mask {maskObj} 0 R /Filter /DCTDecode",
                    fgJpeg.Bytes);

                xobjectsSb.Append($" /ImFg {fgObj} 0 R");
                contentSb.Append(FormattableString.Invariant($"q {pw:0.###} 0 0 {ph:0.###} 0 0 cm /ImFg Do Q\n"));
            }

            int contentsObj = nextObj++;
            EmitStream(contentsObj, "", Encoding.ASCII.GetBytes(contentSb.ToString()));

            int pageObj = nextObj++;
            pageObjNums.Add(pageObj);
            EmitObject(
                pageObj,
                Encoding.ASCII.GetBytes(
                    FormattableString.Invariant(
                        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pw:0.###} {ph:0.###}] /Resources << /XObject << {xobjectsSb} >> >> /Contents {contentsObj} 0 R >>")));
        }

        EmitObject(1, Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        var kids = string.Join(" ", pageObjNums.Select(p => $"{p} 0 R"));
        EmitObject(2, Encoding.ASCII.GetBytes($"<< /Type /Pages /Count {pageObjNums.Count} /Kids [{kids}] >>"));

        long xrefStart = ms.Position;
        WriteAscii($"xref\n0 {nextObj}\n");
        WriteAscii("0000000000 65535 f \n");
        for (int i = 1; i < nextObj; i++)
        {
            long off = offsets.GetValueOrDefault(i, 0);
            WriteAscii(string.Create(CultureInfo.InvariantCulture, $"{off:D10} 00000 n \n"));
        }

        WriteAscii($"trailer\n<< /Size {nextObj} /Root 1 0 R >>\nstartxref\n{xrefStart}\n%%EOF\n");

        var fullOut = Path.GetFullPath(outputPdf);
        var outDir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        File.WriteAllBytes(fullOut, ms.ToArray());
    }

    private static (
        (byte[] Bytes, int Width, int Height) Background,
        (byte[] Bytes, int Width, int Height) Foreground,
        byte[] MaskFlate,
        bool HasForeground) BuildMrcLayers(
            SKBitmap rgba,
            int bgDiv,
            int fgDiv,
            int bgQuality,
            int fgQuality,
            int thresholdBias)
    {
        int w = rgba.Width;
        int h = rgba.Height;
        int count = w * h;
        var span = rgba.GetPixelSpan();
        var lum = new byte[count];
        var hist = new int[256];

        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            byte y = (byte)Math.Clamp((299 * span[p] + 587 * span[p + 1] + 114 * span[p + 2]) / 1000, 0, 255);
            lum[i] = y;
            hist[y]++;
        }

        int threshold = Math.Clamp(ComputeOtsuThreshold(hist, count) + thresholdBias, 24, 232);

        long bgR = 0, bgG = 0, bgB = 0, bgCount = 0;
        long fgR = 0, fgG = 0, fgB = 0, fgCount = 0;
        var isFg = new bool[count];

        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            bool fg = lum[i] <= threshold;
            isFg[i] = fg;
            if (fg)
            {
                fgR += span[p];
                fgG += span[p + 1];
                fgB += span[p + 2];
                fgCount++;
            }
            else
            {
                bgR += span[p];
                bgG += span[p + 1];
                bgB += span[p + 2];
                bgCount++;
            }
        }

        byte avgBgR = bgCount > 0 ? (byte)(bgR / bgCount) : (byte)255;
        byte avgBgG = bgCount > 0 ? (byte)(bgG / bgCount) : (byte)255;
        byte avgBgB = bgCount > 0 ? (byte)(bgB / bgCount) : (byte)255;
        byte avgFgR = fgCount > 0 ? (byte)(fgR / fgCount) : (byte)0;
        byte avgFgG = fgCount > 0 ? (byte)(fgG / fgCount) : (byte)0;
        byte avgFgB = fgCount > 0 ? (byte)(fgB / fgCount) : (byte)0;

        using var bgFull = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var bgSpan = bgFull.GetPixelSpan();

        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            if (isFg[i])
            {
                bgSpan[p] = avgBgR;
                bgSpan[p + 1] = avgBgG;
                bgSpan[p + 2] = avgBgB;
            }
            else
            {
                bgSpan[p] = span[p];
                bgSpan[p + 1] = span[p + 1];
                bgSpan[p + 2] = span[p + 2];
            }
            bgSpan[p + 3] = 255;
        }

        var bgResized = EncodeDownsampledJpeg(bgFull, Math.Max(1, w / bgDiv), Math.Max(1, h / bgDiv), bgQuality);

        if (fgCount == 0 || bgCount == 0)
            return (bgResized, ([], 0, 0), [], false);

        using var fgFull = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var fgSpan = fgFull.GetPixelSpan();
        int rowStride = (w + 7) / 8;
        var maskBits = new byte[rowStride * h];

        for (int y = 0; y < h; y++)
        {
            int rowBase = y * w;
            int bitRow = y * rowStride;
            for (int x = 0; x < w; x++)
            {
                int i = rowBase + x;
                int p = i * 4;
                if (isFg[i])
                {
                    // Explicit /Mask: bit 1 pinta o pixel correspondente de /ImFg
                    maskBits[bitRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    fgSpan[p] = span[p];
                    fgSpan[p + 1] = span[p + 1];
                    fgSpan[p + 2] = span[p + 2];
                }
                else
                {
                    fgSpan[p] = avgFgR;
                    fgSpan[p + 1] = avgFgG;
                    fgSpan[p + 2] = avgFgB;
                }
                fgSpan[p + 3] = 255;
            }
        }

        var fgResized = EncodeDownsampledJpeg(fgFull, Math.Max(1, w / fgDiv), Math.Max(1, h / fgDiv), fgQuality);

        using var flateStream = new MemoryStream();
        using (var zlib = new ZLibStream(flateStream, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(maskBits);

        return (bgResized, fgResized, flateStream.ToArray(), true);
    }

    private static (byte[] Bytes, int Width, int Height) EncodeDownsampledJpeg(
        SKBitmap source,
        int targetWidth,
        int targetHeight,
        int quality)
    {
        SKBitmap? owned = null;
        var active = source;
        if (targetWidth != source.Width || targetHeight != source.Height)
        {
            owned = source.Resize(new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Opaque),
                new SKSamplingOptions(SKFilterMode.Linear));
            if (owned is not null) active = owned;
        }

        try
        {
            using var image = SKImage.FromBitmap(active);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality);
            return (encoded.ToArray(), active.Width, active.Height);
        }
        finally
        {
            owned?.Dispose();
        }
    }

    private static int ComputeOtsuThreshold(int[] hist, int totalPixels)
    {
        double sum = 0;
        for (int t = 0; t < 256; t++) sum += t * hist[t];

        double sumB = 0;
        int wB = 0;
        double varMax = -1;
        int best = 128;

        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            int wF = totalPixels - wB;
            if (wF == 0) break;

            sumB += (double)t * hist[t];
            double mB = sumB / wB;
            double mF = (sum - sumB) / wF;
            double between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > varMax)
            {
                varMax = between;
                best = t;
            }
        }

        return best;
    }
}
