using System.Diagnostics;
using System.Globalization;
using PDFStudio.Imaging;
using SkiaSharp;

namespace PDFStudio.OCR;

/// <summary>
/// Motor OCR plugável opcional baseado no executável local Tesseract CLI (100% offline).
/// </summary>
public sealed class TesseractOcrEngine : IOcrEngine
{
    private readonly string _executablePath;
    private readonly string _language;

    public TesseractOcrEngine(string? executablePath = null, string language = "por+eng")
    {
        _executablePath = executablePath ?? ResolveExecutable()
            ?? throw new FileNotFoundException("Executável tesseract.exe não encontrado para o motor OCR alternativo.");
        _language = string.IsNullOrWhiteSpace(language) ? "eng" : language.Trim();
    }

    public static string? ResolveExecutable()
    {
        var env = Environment.GetEnvironmentVariable("PDFSTUDIO_TESSERACT");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;

        string bundled = Path.Combine(AppContext.BaseDirectory, "tesseract", "tesseract.exe");
        if (File.Exists(bundled))
            return bundled;

        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (string dir in pathDirs)
        {
            string candidate = Path.Combine(dir.Trim(), "tesseract.exe");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    public OcrPage Recognize(SKBitmap page, PreprocessOptions? preprocessing = null, CancellationToken ct = default) =>
        Recognize(page, 0, preprocessing, ct);

    public OcrPage Recognize(SKBitmap page, int pageIndex, PreprocessOptions? preprocessing = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var sw = Stopwatch.StartNew();
        var tempPng = Path.Combine(Path.GetTempPath(), $"pdfstudio-tess-{Guid.NewGuid():N}.png");
        try
        {
            using (var encoded = page.Encode(SKEncodedImageFormat.Png, 100))
            using (var fs = File.Create(tempPng))
                encoded.SaveTo(fs);

            var psi = new ProcessStartInfo(_executablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { tempPng, "stdout", "-l", _language, "--psm", "6", "tsv" }
            };
            using var proc = Process.Start(psi) ?? throw new IOException("Falha ao iniciar o Tesseract local.");
            string tsv = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode != 0)
                throw new InvalidOperationException($"Tesseract retornou código {proc.ExitCode}.");

            var objects = ParseTsv(tsv, pageIndex);
            return new OcrPage
            {
                PageIndex = pageIndex,
                BitmapWidth = page.Width,
                BitmapHeight = page.Height,
                Objects = objects,
                MeanConfidence = objects.Count == 0 ? 0 : objects.Average(o => o.Confidence),
                Elapsed = sw.Elapsed
            };
        }
        finally
        {
            if (File.Exists(tempPng))
                try { File.Delete(tempPng); } catch { }
        }
    }

    public static List<OCRObject> ParseTsv(string tsv, int pageIndex)
    {
        var objects = new List<OCRObject>();
        var lines = tsv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string row in lines.Skip(1))
        {
            var cols = row.Split('\t');
            if (cols.Length < 12 || cols[0] != "5")
                continue;
            string text = cols[11].Trim();
            if (string.IsNullOrEmpty(text))
                continue;

            if (!double.TryParse(cols[6], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)) continue;
            if (!double.TryParse(cols[7], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)) continue;
            if (!double.TryParse(cols[8], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)) continue;
            if (!double.TryParse(cols[9], NumberStyles.Float, CultureInfo.InvariantCulture, out double h)) continue;
            double conf = double.TryParse(cols[10], NumberStyles.Float, CultureInfo.InvariantCulture, out double c)
                ? Math.Clamp(c / 100.0, 0.0, 1.0)
                : 0.9;

            var quad = new OcrQuad(
                new OcrPoint(x, y),
                new OcrPoint(x + w, y),
                new OcrPoint(x + w, y + h),
                new OcrPoint(x, y + h));

            objects.Add(new OCRObject
            {
                Id = $"p{pageIndex}/t{objects.Count}",
                PageIndex = pageIndex,
                Text = text,
                Confidence = conf,
                X = x,
                Y = y,
                Width = w,
                Height = h,
                Baseline = y + h * 0.85,
                Quad = quad,
                FontSizeEstimate = Math.Max(6, h * 0.8)
            });
        }
        return objects;
    }
}
