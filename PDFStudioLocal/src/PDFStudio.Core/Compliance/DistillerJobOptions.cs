using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Compliance;

public sealed record DistillerJobOptionsPreset(
    string Name,
    string CompatibilityLevel = "1.7",
    bool EmbedAllFonts = true,
    bool SubsetFonts = true,
    int ColorImageResolution = 300,
    int GrayImageResolution = 300,
    int MonoImageResolution = 1200,
    string ColorConversionStrategy = "LeaveColorUnchanged",
    bool OptimizeForFastWebView = false);

/// <summary>
/// Parser, formatador e executor offline de arquivos .joboptions compatíveis com Adobe Distiller / Ghostscript pdfwrite.
/// </summary>
public static partial class DistillerJobOptions
{
    public static IReadOnlyList<DistillerJobOptionsPreset> BuiltInPresets { get; } =
    [
        new(
            "Impressão de alta qualidade",
            CompatibilityLevel: "1.7",
            EmbedAllFonts: true,
            SubsetFonts: true,
            ColorImageResolution: 300,
            GrayImageResolution: 300,
            MonoImageResolution: 1200,
            ColorConversionStrategy: "LeaveColorUnchanged",
            OptimizeForFastWebView: false),
        new(
            "PDF/X-4 Gráfico (CMYK)",
            CompatibilityLevel: "1.6",
            EmbedAllFonts: true,
            SubsetFonts: true,
            ColorImageResolution: 300,
            GrayImageResolution: 300,
            MonoImageResolution: 1200,
            ColorConversionStrategy: "CMYK",
            OptimizeForFastWebView: false),
        new(
            "Publicação Web Compacta",
            CompatibilityLevel: "1.7",
            EmbedAllFonts: true,
            SubsetFonts: true,
            ColorImageResolution: 150,
            GrayImageResolution: 150,
            MonoImageResolution: 600,
            ColorConversionStrategy: "RGB",
            OptimizeForFastWebView: true)
    ];

    public static DistillerJobOptionsPreset Parse(string content, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        string compat = MatchValue(content, "CompatibilityLevel") ?? "1.7";
        bool embedAll = !string.Equals(MatchValue(content, "EmbedAllFonts"), "false", StringComparison.OrdinalIgnoreCase);
        bool subset = !string.Equals(MatchValue(content, "SubsetFonts"), "false", StringComparison.OrdinalIgnoreCase);
        int colorDpi = int.TryParse(MatchValue(content, "ColorImageResolution"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cd) ? cd : 300;
        int grayDpi = int.TryParse(MatchValue(content, "GrayImageResolution"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var gd) ? gd : 300;
        int monoDpi = int.TryParse(MatchValue(content, "MonoImageResolution"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var md) ? md : 1200;
        string colorStrat = (MatchValue(content, "ColorConversionStrategy") ?? "LeaveColorUnchanged").TrimStart('/');
        bool fastWeb = string.Equals(MatchValue(content, "Optimize"), "true", StringComparison.OrdinalIgnoreCase);

        return new DistillerJobOptionsPreset(
            string.IsNullOrWhiteSpace(name) ? "Personalizado" : name.Trim(),
            compat,
            embedAll,
            subset,
            Math.Clamp(colorDpi, 72, 2400),
            Math.Clamp(grayDpi, 72, 2400),
            Math.Clamp(monoDpi, 150, 2400),
            colorStrat,
            fastWeb);
    }

    public static DistillerJobOptionsPreset LoadFile(string path)
    {
        var full = Path.GetFullPath(path);
        return Parse(File.ReadAllText(full, Encoding.UTF8), Path.GetFileNameWithoutExtension(full));
    }

    public static string Format(DistillerJobOptionsPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var sb = new StringBuilder();
        sb.AppendLine("%!PS-Adobe-3.0");
        sb.AppendLine($"%%Title: ({preset.Name})");
        sb.AppendLine("<<");
        sb.AppendLine($"  /CompatibilityLevel {preset.CompatibilityLevel}");
        sb.AppendLine($"  /EmbedAllFonts {(preset.EmbedAllFonts ? "true" : "false")}");
        sb.AppendLine($"  /SubsetFonts {(preset.SubsetFonts ? "true" : "false")}");
        sb.AppendLine($"  /ColorImageResolution {preset.ColorImageResolution}");
        sb.AppendLine($"  /GrayImageResolution {preset.GrayImageResolution}");
        sb.AppendLine($"  /MonoImageResolution {preset.MonoImageResolution}");
        sb.AppendLine($"  /ColorConversionStrategy /{preset.ColorConversionStrategy}");
        sb.AppendLine($"  /Optimize {(preset.OptimizeForFastWebView ? "true" : "false")}");
        sb.AppendLine("  /NeverEmbed []");
        sb.AppendLine(">> setdistillerparams");
        return sb.ToString();
    }

    public static void SaveFile(string path, DistillerJobOptionsPreset preset)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(full, Format(preset), Encoding.UTF8);
    }

    public static async Task<string> ApplyToCopyAsync(
        string sourcePdf,
        string destinationPdf,
        DistillerJobOptionsPreset preset,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var stage = Directory.CreateTempSubdirectory("pdfstudio-jobopts-");
        try
        {
            var distillerPs = Path.Combine(stage.FullName, "preset.ps");
            var paramsPs = Format(preset) + "\n";
            if (!preset.EmbedAllFonts)
                paramsPs = paramsPs.Replace("/EmbedAllFonts true", "/EmbedAllFonts false", StringComparison.Ordinal);
            await File.WriteAllTextAsync(distillerPs, paramsPs, Encoding.ASCII, ct).ConfigureAwait(false);

            var gsOut = Path.Combine(stage.FullName, "gs-out.pdf");
            var args = new List<string>
            {
                "-sDEVICE=pdfwrite",
                $"-dCompatibilityLevel={preset.CompatibilityLevel}",
                $"-dEmbedAllFonts={(preset.EmbedAllFonts ? "true" : "false")}",
                $"-dSubsetFonts={(preset.SubsetFonts ? "true" : "false")}",
                $"-sColorConversionStrategy={preset.ColorConversionStrategy}",
                $"-dColorImageResolution={preset.ColorImageResolution}",
                $"-dGrayImageResolution={preset.GrayImageResolution}",
                $"-dMonoImageResolution={preset.MonoImageResolution}",
                "-sOutputFile=gs-out.pdf",
                "-f",
                "preset.ps",
                fullSource
            };

            await GhostscriptRunner.RunAsync(stage.FullName, args.ToArray(), ct).ConfigureAwait(false);

            var finalSource = gsOut;
            if (preset.OptimizeForFastWebView)
            {
                var linearized = Path.Combine(stage.FullName, "linearized.pdf");
                var linRes = new QpdfTool().Run(["--linearize", gsOut, linearized], ct);
                if (!linRes.Success)
                    throw new IOException(linRes.StandardError.Trim());
                finalSource = linearized;
            }

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(finalSource, fullDest, overwrite: true);
            return fullDest;
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    private static string? MatchValue(string content, string key)
    {
        var m = Regex.Match(content, $@"/{Regex.Escape(key)}\s+([^\s\]\>>]+)", RegexOptions.CultureInvariant);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }
}
