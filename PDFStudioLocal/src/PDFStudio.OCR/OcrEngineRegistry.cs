namespace PDFStudio.OCR;

public sealed record OcrEngineDescriptor(
    string Id,
    string DisplayName,
    bool IsDefault,
    bool IsAvailable,
    string? Location = null);

/// <summary>
/// Registro de motores OCR plugáveis (RapidOCR/ONNX padrão + Tesseract CLI opcional + provedores registrados).
/// </summary>
public sealed class OcrEngineRegistry
{
    private sealed record RegisteredEngine(
        string Id,
        string DisplayName,
        bool IsDefault,
        Func<OcrEngineOptions, IOcrEngine> Factory,
        Func<bool> IsAvailable,
        Func<string?> Location);

    private readonly Dictionary<string, RegisteredEngine> _engines = new(StringComparer.OrdinalIgnoreCase);

    public string ActiveEngineId { get; private set; } = "rapidocr";

    public static OcrEngineRegistry CreateDefault()
    {
        var registry = new OcrEngineRegistry();
        registry.Register(
            "rapidocr",
            "RapidOCR (ONNX local integrado · padrão)",
            options =>
            {
                var found = OcrModelLocator.Localizar();
                if (!found.Disponivel || found.Modelos is null)
                    throw new FileNotFoundException(found.Motivo);
                return new RapidOcrEngine(found.Modelos, options);
            },
            () => OcrModelLocator.Localizar().Disponivel,
            () => OcrModelLocator.Localizar().Caminho,
            isDefault: true);

        registry.Register(
            "tesseract",
            "Tesseract CLI (local offline)",
            _ => new TesseractOcrEngine(),
            () => TesseractOcrEngine.ResolveExecutable() is not null,
            TesseractOcrEngine.ResolveExecutable);

        return registry;
    }

    public void Register(
        string id,
        string displayName,
        Func<OcrEngineOptions, IOcrEngine> factory,
        Func<bool> isAvailable,
        Func<string?>? location = null,
        bool isDefault = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(isAvailable);

        _engines[id.Trim()] = new RegisteredEngine(
            id.Trim(),
            displayName.Trim(),
            isDefault,
            factory,
            isAvailable,
            location ?? (() => null));
    }

    public IReadOnlyList<OcrEngineDescriptor> ListEngines() =>
        _engines.Values
            .Select(e => new OcrEngineDescriptor(e.Id, e.DisplayName, e.IsDefault, e.IsAvailable(), e.Location()))
            .ToArray();

    public void SelectActiveEngine(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!_engines.ContainsKey(id.Trim()))
            throw new KeyNotFoundException($"Motor OCR '{id}' não registrado.");
        ActiveEngineId = id.Trim();
    }

    public IOcrEngine CreateEngine(string? id = null, OcrEngineOptions? options = null)
    {
        string target = string.IsNullOrWhiteSpace(id) ? ActiveEngineId : id.Trim();
        if (!_engines.TryGetValue(target, out var entry))
            throw new KeyNotFoundException($"Motor OCR '{target}' não registrado.");
        return entry.Factory(options ?? OcrEngineOptions.Default);
    }
}
