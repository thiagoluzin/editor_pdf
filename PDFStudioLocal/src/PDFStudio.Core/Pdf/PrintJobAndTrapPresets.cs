using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Pdf;

public sealed record JdfJobSummary(
    string JobId,
    string DescriptiveName,
    string? Status,
    int Copies,
    string? Sides,
    string? MediaDimension,
    IReadOnlyList<string> RunListFiles,
    IReadOnlyList<string> ProcessTypes);

/// <summary>
/// Leitor offline somente-leitura para definições de trabalho CIP4 JDF (Job Definition Format XML).
/// </summary>
public static class JdfJobReader
{
    public static JdfJobSummary LoadFile(string path) =>
        ParseXml(File.ReadAllText(Path.GetFullPath(path), Encoding.UTF8));

    public static JdfJobSummary ParseXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            throw new InvalidDataException("Conteúdo JDF XML vazio.");

        using var reader = XmlReader.Create(
            new StringReader(xml),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var doc = XDocument.Load(reader);
        var root = doc.Root ?? throw new InvalidDataException("Documento JDF sem elemento raiz.");

        var jobId = root.Attribute("JobID")?.Value
            ?? root.Attribute("ID")?.Value
            ?? "";
        var name = root.Attribute("DescriptiveName")?.Value
            ?? root.Attribute("JobPartID")?.Value
            ?? "Trabalho JDF";
        var status = root.Attribute("Status")?.Value;

        int copies = 1;
        var compLink = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "ComponentLink");
        if (compLink?.Attribute("Amount") is { } amtAttr && int.TryParse(amtAttr.Value, out var parsedCopies) && parsedCopies > 0)
            copies = parsedCopies;

        var sides = root.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "LayoutPreparationParams")
            ?.Attribute("Sides")?.Value;

        var media = root.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Media")
            ?.Attribute("Dimension")?.Value;

        var files = root.Descendants()
            .Where(e => e.Name.LocalName == "FileSpec")
            .Select(e => e.Attribute("URL")?.Value)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var types = (root.Attribute("Types")?.Value ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new JdfJobSummary(jobId, name, status, copies, sides, media, files, types);
    }
}

public sealed record TrapPreset(
    string Id,
    string Name,
    double DefaultTrapWidthPt = 0.25,
    double BlackTrapWidthPt = 0.50,
    double StepLimitPercent = 10.0,
    double BlackColorLimitPercent = 100.0,
    double BlackDensityLimit = 1.6,
    double SlidingTrapLimitPercent = 70.0,
    double TrapColorReductionPercent = 100.0,
    bool TrapImagesToObjects = true,
    bool TrapInternalImages = false);

/// <summary>
/// Repositório local de predefinições de trapping (sobreposição controlada entre tintas)
/// e incorporação de parâmetros como metadados em cópia do PDF.
/// </summary>
public sealed class TrapPresetStore
{
    public const string AttachmentKey = "__pdfstudio_trap_preset.json";
    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static IReadOnlyList<TrapPreset> BuiltInPresets { get; } =
    [
        new("trap-offset-padrao", "Offset Padrão (0,25 pt)", DefaultTrapWidthPt: 0.25, BlackTrapWidthPt: 0.50),
        new("trap-jornal", "Rotativa / Jornal (0,50 pt)", DefaultTrapWidthPt: 0.50, BlackTrapWidthPt: 0.75, StepLimitPercent: 15.0)
    ];

    public TrapPresetStore(string? filePath = null)
    {
        _filePath = Path.GetFullPath(filePath ?? Path.Combine(AppPaths.LocalAppDataRoot, "trap-presets.json"));
    }

    public IReadOnlyList<TrapPreset> LoadAll()
    {
        if (!File.Exists(_filePath))
            return BuiltInPresets;

        var items = JsonSerializer.Deserialize<List<TrapPreset>>(File.ReadAllText(_filePath)) ?? [];
        return items.Count == 0 ? BuiltInPresets : items;
    }

    public void Save(TrapPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (string.IsNullOrWhiteSpace(preset.Id) || string.IsNullOrWhiteSpace(preset.Name))
            throw new InvalidDataException("Informe identificador e nome para a predefinição de trapping.");

        var list = LoadAll().ToList();
        int idx = list.FindIndex(p => string.Equals(p.Id, preset.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list[idx] = preset;
        else list.Add(preset);

        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var stage = _filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(stage, JsonSerializer.Serialize(list, JsonOptions));
            File.Move(stage, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }

    public static void ApplyPresetMetadataToCopy(
        string sourcePdf,
        string destinationPdf,
        TrapPreset preset,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var stage = Directory.CreateTempSubdirectory("pdfstudio-trap-");
        try
        {
            var jsonPath = Path.Combine(stage.FullName, "trap-preset.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(preset, JsonOptions), Encoding.UTF8);

            var attached = Path.Combine(stage.FullName, "attached.pdf");
            var qpdf = new QpdfTool();
            var add = qpdf.Run(
                [
                    fullSource,
                    "--add-attachment",
                    jsonPath,
                    "--key=" + AttachmentKey,
                    "--filename=trap-preset.json",
                    "--mimetype=application/json",
                    "--description=PDF Studio Trap Preset",
                    "--replace",
                    "--",
                    attached
                ],
                ct);
            if (!add.Success)
                throw new IOException(add.StandardError.Trim());

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(attached, fullDest, overwrite: true);
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    public static TrapPreset? TryReadEmbeddedPreset(string pdfPath, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) return null;
        var show = new QpdfTool().Run(["--show-attachment=" + AttachmentKey, full], ct);
        if (!show.Success || string.IsNullOrWhiteSpace(show.StandardOutput)) return null;
        return JsonSerializer.Deserialize<TrapPreset>(show.StandardOutput);
    }
}
