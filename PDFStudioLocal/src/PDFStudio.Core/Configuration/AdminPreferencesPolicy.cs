using System.Text.Json;

namespace PDFStudio.Core.Configuration;

public enum PreferenceValueSource
{
    SchemaDefault,
    AdminDefault,
    User,
    AdminLocked
}

public sealed record AdminPolicyDocument(
    string PolicyName,
    string? UpdatedUtc,
    IReadOnlyDictionary<string, JsonElement> Defaults,
    IReadOnlyDictionary<string, JsonElement> Locked)
{
    public static AdminPolicyDocument Empty { get; } = new(
        "Sem política administrativa",
        null,
        new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase));

    public bool HasAnyRule => Defaults.Count > 0 || Locked.Count > 0;
}

public sealed record EffectivePreference(
    PreferenceFieldSchema Field,
    object? Value,
    PreferenceValueSource Source,
    bool IsLocked);

/// <summary>
/// Carrega e aplica padrões e bloqueios administrativos implantáveis via JSON
/// (%ProgramData%\PDFStudioLocal\admin-preferences.json ou variável PDFSTUDIO_ADMIN_PREFS).
/// </summary>
public static class AdminPreferencesPolicy
{
    public const string EnvironmentVariableName = "PDFSTUDIO_ADMIN_PREFS";

    public static string DefaultPolicyPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "PDFStudioLocal",
        "admin-preferences.json");

    public static AdminPolicyDocument Load(string? explicitPath = null)
    {
        var candidate = !string.IsNullOrWhiteSpace(explicitPath)
            ? explicitPath
            : Environment.GetEnvironmentVariable(EnvironmentVariableName);

        if (string.IsNullOrWhiteSpace(candidate))
            candidate = DefaultPolicyPath;

        if (!File.Exists(candidate))
            return AdminPolicyDocument.Empty;

        return ParseJson(File.ReadAllText(candidate));
    }

    public static AdminPolicyDocument ParseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return AdminPolicyDocument.Empty;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return AdminPolicyDocument.Empty;

        var policyName = root.TryGetProperty("policyName", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
            ? nameEl.GetString() ?? "Política administrativa"
            : "Política administrativa";
        var updatedUtc = root.TryGetProperty("updatedUtc", out var updEl) && updEl.ValueKind == JsonValueKind.String
            ? updEl.GetString()
            : null;

        var defaults = ReadDictionary(root, "defaults");
        var locked = ReadDictionary(root, "locked");
        return new AdminPolicyDocument(policyName, updatedUtc, defaults, locked);
    }

    public static IReadOnlyList<EffectivePreference> ResolveAll(
        PreferenceSchemaDocument schema,
        IReadOnlyDictionary<string, JsonElement>? userOverrides,
        AdminPolicyDocument? policy = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        policy ??= AdminPolicyDocument.Empty;

        var result = new List<EffectivePreference>(schema.Fields.Count);
        foreach (var field in schema.Fields)
        {
            if (policy.Locked.TryGetValue(field.Key, out var lockedEl))
            {
                var check = PreferenceSchemaDocument.Validate(field, lockedEl);
                var effective = check.IsValid ? check.NormalizedValue : field.DefaultValue;
                result.Add(new EffectivePreference(field, effective, PreferenceValueSource.AdminLocked, IsLocked: true));
                continue;
            }

            if (userOverrides is not null && userOverrides.TryGetValue(field.Key, out var userEl))
            {
                var check = PreferenceSchemaDocument.Validate(field, userEl);
                if (check.IsValid)
                {
                    result.Add(new EffectivePreference(field, check.NormalizedValue, PreferenceValueSource.User, IsLocked: false));
                    continue;
                }
            }

            if (policy.Defaults.TryGetValue(field.Key, out var defaultEl))
            {
                var check = PreferenceSchemaDocument.Validate(field, defaultEl);
                var effective = check.IsValid ? check.NormalizedValue : field.DefaultValue;
                result.Add(new EffectivePreference(field, effective, PreferenceValueSource.AdminDefault, IsLocked: false));
                continue;
            }

            result.Add(new EffectivePreference(field, field.DefaultValue, PreferenceValueSource.SchemaDefault, IsLocked: false));
        }

        return result;
    }

    public static (Dictionary<string, JsonElement> Updated, IReadOnlyList<string> Errors, IReadOnlyList<string> IgnoredLockedKeys) MergeUserEdits(
        PreferenceSchemaDocument schema,
        IReadOnlyDictionary<string, JsonElement>? existingUser,
        IReadOnlyDictionary<string, object?> edits,
        AdminPolicyDocument? policy = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(edits);
        policy ??= AdminPolicyDocument.Empty;

        var updated = existingUser is not null
            ? new Dictionary<string, JsonElement>(existingUser, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

        var errors = new List<string>();
        var ignoredLocked = new List<string>();

        foreach (var (key, rawValue) in edits)
        {
            var field = schema.FindField(key);
            if (field is null)
            {
                errors.Add($"Preferência desconhecida no esquema: {key}");
                continue;
            }

            if (policy.Locked.ContainsKey(field.Key))
            {
                ignoredLocked.Add(field.Key);
                updated.Remove(field.Key);
                continue;
            }

            var validation = PreferenceSchemaDocument.Validate(field, rawValue);
            if (!validation.IsValid)
            {
                errors.Add(validation.ErrorMessage ?? $"Valor inválido para {field.Key}");
                continue;
            }

            updated[field.Key] = JsonSerializer.SerializeToElement(validation.NormalizedValue);
        }

        return (updated, errors, ignoredLocked);
    }

    private static Dictionary<string, JsonElement> ReadDictionary(JsonElement root, string propertyName)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty(propertyName, out var section) || section.ValueKind != JsonValueKind.Object)
            return map;

        foreach (var prop in section.EnumerateObject())
            map[prop.Name] = prop.Value.Clone();

        return map;
    }
}
