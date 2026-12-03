using System.Text.Json;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Compliance;

public sealed record PreflightDropletConfig(
    string Id,
    string Name,
    string Profile,
    string? SuccessFolder,
    string? ErrorFolder,
    bool ConvertOnSuccess = false,
    string? ConvertFormat = null,
    string? CmykProfilePath = null,
    bool IncludeSubfolders = false,
    bool WriteJsonReport = true);

public sealed record PreflightDropletFileResult(
    string SourceFile,
    bool Passed,
    IReadOnlyList<string> Issues,
    string? OutputFile,
    string? ReportFile);

public sealed record PreflightDropletBatchResult(
    string DropletName,
    string Profile,
    int TotalFiles,
    int PassedCount,
    int FailedCount,
    IReadOnlyList<PreflightDropletFileResult> Files);

/// <summary>
/// Droplets e preflight em lote: inspeciona pastas de PDFs segundo um perfil de conformidade,
/// encaminha aprovados/reprovados, opcionalmente converte e gera relatórios JSON.
/// </summary>
public static class PreflightDroplet
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static IReadOnlyList<string> SupportedProfiles { get; } =
    [
        "PDF/X-1a:2001",
        "PDF/X-3:2002",
        "PDF/X-4",
        "PDF/E-1",
        "PDF/VT-1",
        "PDF/A-1b",
        "PDF/A-2b",
        "PDF/A-3b",
        "Arlington"
    ];

    public static void Save(string path, PreflightDropletConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(config);
        ValidateConfig(config);

        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var stage = full + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(stage, JsonSerializer.Serialize(config, JsonOptions));
            File.Move(stage, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }

    public static PreflightDropletConfig Load(string path)
    {
        var config = JsonSerializer.Deserialize<PreflightDropletConfig>(File.ReadAllText(Path.GetFullPath(path)))
            ?? throw new InvalidDataException("Arquivo .pdfdroplet vazio ou inválido.");
        ValidateConfig(config);
        return config;
    }

    public static IReadOnlyList<string> InspectSingleFile(string pdfPath, string profile, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        if (string.Equals(profile, "Arlington", StringComparison.OrdinalIgnoreCase))
        {
            var report = ArlingtonPdfValidator.Validate(full);
            return report.IsValid
                ? []
                : report.Findings.Select(f => $"[{f.RuleId}] {f.ObjectPath}: {f.Message}").ToArray();
        }

        if (profile.StartsWith("PDF/A-", StringComparison.OrdinalIgnoreCase))
        {
            var pdfa = PdfAEngine.Validate(full, profile);
            return pdfa.IsCompliant
                ? []
                : pdfa.Issues.Select(i => i.Message).ToArray();
        }

        return PrintPreflight.Inspect(full, profile, ct);
    }

    public static Task<PreflightDropletBatchResult> RunFolderAsync(
        PreflightDropletConfig config,
        string inputFolder,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ValidateConfig(config);
        var fullFolder = Path.GetFullPath(inputFolder);
        if (!Directory.Exists(fullFolder))
            throw new DirectoryNotFoundException($"Pasta de entrada não encontrada: {fullFolder}");

        var searchOption = config.IncludeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var files = Directory.EnumerateFiles(fullFolder, "*.pdf", searchOption)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return RunFilesAsync(config, files, ct);
    }

    public static async Task<PreflightDropletBatchResult> RunFilesAsync(
        PreflightDropletConfig config,
        IReadOnlyList<string> files,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(files);
        ValidateConfig(config);

        if (!string.IsNullOrWhiteSpace(config.SuccessFolder))
            Directory.CreateDirectory(config.SuccessFolder);
        if (!string.IsNullOrWhiteSpace(config.ErrorFolder))
            Directory.CreateDirectory(config.ErrorFolder);

        var results = new List<PreflightDropletFileResult>(files.Count);
        int passed = 0, failed = 0;

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var fullSource = Path.GetFullPath(file);
            var fileName = Path.GetFileName(fullSource);

            IReadOnlyList<string> issues;
            try
            {
                issues = await Task.Run(() => InspectSingleFile(fullSource, config.Profile, ct), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                issues = [ex.Message];
            }

            bool ok = issues.Count == 0;
            string? outputFile = null;
            string? reportFile = null;

            var targetDir = ok ? config.SuccessFolder : config.ErrorFolder;
            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                outputFile = UniquePath(targetDir, fileName);
                if (ok && config.ConvertOnSuccess && !string.IsNullOrWhiteSpace(config.ConvertFormat))
                {
                    await PrintCopyExporter.ExportAsync(
                        fullSource,
                        outputFile,
                        config.ConvertFormat,
                        config.CmykProfilePath,
                        ct).ConfigureAwait(false);
                }
                else
                {
                    File.Copy(fullSource, outputFile, overwrite: false);
                }

                if (config.WriteJsonReport)
                {
                    reportFile = outputFile + ".preflight.json";
                    await File.WriteAllTextAsync(
                        reportFile,
                        JsonSerializer.Serialize(new
                        {
                            sourceFile = fullSource,
                            profile = config.Profile,
                            passed = ok,
                            issues
                        }, JsonOptions),
                        ct).ConfigureAwait(false);
                }
            }

            if (ok) passed++;
            else failed++;

            results.Add(new PreflightDropletFileResult(fullSource, ok, issues, outputFile, reportFile));
        }

        return new PreflightDropletBatchResult(config.Name, config.Profile, files.Count, passed, failed, results);
    }

    private static void ValidateConfig(PreflightDropletConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Name))
            throw new InvalidDataException("Informe um nome para o droplet.");
        if (!SupportedProfiles.Contains(config.Profile))
            throw new InvalidDataException($"Perfil de preflight desconhecido: '{config.Profile}'.");
    }

    private static string UniquePath(string directory, string fileName)
    {
        var candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int n = 2; ; n++)
        {
            var next = Path.Combine(directory, $"{stem} ({n}){ext}");
            if (!File.Exists(next)) return next;
        }
    }
}
