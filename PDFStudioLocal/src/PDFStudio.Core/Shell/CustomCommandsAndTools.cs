using System.Text.Json;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Shell;

public sealed record CustomCommandDefinition(
    string Id,
    string Name,
    string Category,
    string StepType,
    string? DefaultParameter = null,
    bool PromptForParameter = false,
    string? Description = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
            throw new InvalidDataException("Informe um identificador para o comando.");
        if (string.IsNullOrWhiteSpace(Name))
            throw new InvalidDataException("Informe um nome para o comando personalizado.");
        var step = GuidedAction.Types.FirstOrDefault(t => string.Equals(t.Id, StepType, StringComparison.Ordinal))
            ?? throw new InvalidDataException($"Tipo de etapa desconhecido: '{StepType}'.");
        if (step.UsesText && !PromptForParameter && string.IsNullOrWhiteSpace(DefaultParameter))
            throw new InvalidDataException($"A etapa «{step.Label}» requer um parâmetro padrão ou solicitação interativa.");
    }
}

public sealed class CustomCommandStore
{
    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public CustomCommandStore(string? filePath = null)
    {
        _filePath = Path.GetFullPath(filePath ?? Path.Combine(AppPaths.LocalAppDataRoot, "custom-commands.json"));
    }

    public string FilePath => _filePath;

    public IReadOnlyList<CustomCommandDefinition> LoadAll()
    {
        if (!File.Exists(_filePath))
            return [];

        var json = File.ReadAllText(_filePath);
        if (string.IsNullOrWhiteSpace(json))
            return [];

        var items = JsonSerializer.Deserialize<List<CustomCommandDefinition>>(json) ?? [];
        return items
            .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Name))
            .ToArray();
    }

    public void Save(CustomCommandDefinition command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.Validate();

        var items = LoadAll().ToList();
        int idx = items.FindIndex(c => string.Equals(c.Id, command.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            items[idx] = command;
        else
            items.Add(command);

        WriteAll(items);
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var items = LoadAll().ToList();
        int removed = items.RemoveAll(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return false;
        WriteAll(items);
        return true;
    }

    public void ExportToFile(string path)
    {
        var items = LoadAll();
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(items, JsonOptions));
    }

    public IReadOnlyList<CustomCommandDefinition> ImportFromFile(string path)
    {
        var imported = JsonSerializer.Deserialize<List<CustomCommandDefinition>>(File.ReadAllText(path)) ?? [];
        var existing = LoadAll().ToList();
        foreach (var item in imported)
        {
            if (item is null) continue;
            item.Validate();
            int idx = existing.FindIndex(c => string.Equals(c.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) existing[idx] = item;
            else existing.Add(item);
        }
        WriteAll(existing);
        return existing;
    }

    public static async Task<string> ExecuteOnCopyAsync(
        CustomCommandDefinition command,
        string sourcePdf,
        string destinationFolder,
        string? parameterOverride = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.Validate();

        var stepType = GuidedAction.Types.First(t => t.Id == command.StepType);
        string? arg = command.DefaultParameter;
        bool ask = command.PromptForParameter && string.IsNullOrWhiteSpace(parameterOverride);

        if (!string.IsNullOrWhiteSpace(parameterOverride))
        {
            arg = parameterOverride.Trim();
            ask = false;
        }

        if (ask)
            throw new InvalidOperationException($"O comando '{command.Name}' exige um parâmetro para execução.");

        var action = new GuidedAction(command.Name, [new GuidedStep(stepType.Id, arg, Ask: false)]);
        return await action.ApplyToCopyAsync(sourcePdf, destinationFolder, ct).ConfigureAwait(false);
    }

    private void WriteAll(List<CustomCommandDefinition> items)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var stage = _filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(stage, JsonSerializer.Serialize(items, JsonOptions));
            File.Move(stage, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }
}

public sealed record CustomToolSet(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> ToolIds);

public sealed record CustomToolSetState(
    IReadOnlyList<CustomToolSet> Sets,
    string? ActiveSetId);

public sealed class CustomToolSetStore
{
    private sealed record PersistedToolSets(List<CustomToolSet> Sets, string? ActiveSetId);

    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static IReadOnlyList<CustomToolSet> BuiltInSets { get; } =
    [
        new(
            "revisao",
            "Revisão e comentários",
            "Ferramentas principais para revisão, busca de conteúdo e comparação.",
            ["document-content-search", "find-replace", "compare-pdfs", "bookmarks"]),
        new(
            "seguranca",
            "Segurança e assinatura",
            "Ferramentas para proteção, assinatura digital, certificados e validação.",
            ["protect-pdf", "certificate-security", "sign-pdf", "arlington-validate"])
    ];

    public CustomToolSetStore(string? filePath = null)
    {
        _filePath = Path.GetFullPath(filePath ?? Path.Combine(AppPaths.LocalAppDataRoot, "custom-tool-sets.json"));
    }

    public CustomToolSetState LoadState()
    {
        if (!File.Exists(_filePath))
            return new(BuiltInSets, null);

        var json = File.ReadAllText(_filePath);
        if (string.IsNullOrWhiteSpace(json))
            return new(BuiltInSets, null);

        var parsed = JsonSerializer.Deserialize<PersistedToolSets>(json);
        if (parsed?.Sets is not { Count: > 0 })
            return new(BuiltInSets, parsed?.ActiveSetId);

        return new(parsed.Sets, parsed.ActiveSetId);
    }

    public CustomToolSetState SaveSet(CustomToolSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (string.IsNullOrWhiteSpace(set.Id) || string.IsNullOrWhiteSpace(set.Name))
            throw new InvalidDataException("Informe identificador e nome para o conjunto de ferramentas.");
        if (set.ToolIds is not { Count: > 0 })
            throw new InvalidDataException("Inclua pelo menos uma ferramenta no conjunto.");

        var normalized = set with
        {
            Id = set.Id.Trim(),
            Name = set.Name.Trim(),
            Description = set.Description?.Trim() ?? "",
            ToolIds = set.ToolIds.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        };

        var current = LoadState();
        var list = current.Sets.ToList();
        int idx = list.FindIndex(s => string.Equals(s.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list[idx] = normalized;
        else list.Add(normalized);

        return Persist(list, current.ActiveSetId);
    }

    public CustomToolSetState DeleteSet(string id)
    {
        var current = LoadState();
        var list = current.Sets.Where(s => !string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();
        var active = string.Equals(current.ActiveSetId, id, StringComparison.OrdinalIgnoreCase) ? null : current.ActiveSetId;
        return Persist(list, active);
    }

    public CustomToolSetState SetActiveSet(string? id)
    {
        var current = LoadState();
        if (!string.IsNullOrWhiteSpace(id) &&
            !current.Sets.Any(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Conjunto '{id}' não encontrado.");
        }

        return Persist(current.Sets.ToList(), string.IsNullOrWhiteSpace(id) ? null : id.Trim());
    }

    public void ExportSet(string id, string path)
    {
        var set = LoadState().Sets.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Conjunto '{id}' não encontrado.");
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(set, JsonOptions));
    }

    public CustomToolSetState ImportSet(string path)
    {
        var imported = JsonSerializer.Deserialize<CustomToolSet>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Arquivo de conjunto inválido.");
        return SaveSet(imported);
    }

    private CustomToolSetState Persist(List<CustomToolSet> sets, string? activeSetId)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var state = new PersistedToolSets(sets, activeSetId);
        var stage = _filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(stage, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(stage, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
        return new(sets, activeSetId);
    }
}
