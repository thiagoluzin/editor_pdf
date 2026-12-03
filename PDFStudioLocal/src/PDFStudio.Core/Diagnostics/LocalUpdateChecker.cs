using System.Text.Json;

namespace PDFStudio.Core.Diagnostics;

public sealed record UpdateCheckResult(
    string CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    string Summary,
    string? ReleaseNotes = null);

/// <summary>
/// Verificação offline de atualizações a partir de manifesto JSON local sem conexões de rede automáticas.
/// </summary>
public static class LocalUpdateChecker
{
    public static UpdateCheckResult Check(Version currentVersion, string? manifestJson)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        string currentText = currentVersion.ToString(3);

        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            return new UpdateCheckResult(
                currentText,
                currentText,
                UpdateAvailable: false,
                Summary: $"Versão {currentText} instalada (nenhum manifesto de atualização local encontrado; operação offline).");
        }

        try
        {
            using var doc = JsonDocument.Parse(manifestJson);
            var root = doc.RootElement;
            string? latestRaw = root.TryGetProperty("version", out var vProp) ? vProp.GetString() : null;
            string? notes = root.TryGetProperty("notes", out var nProp) ? nProp.GetString() : null;

            if (string.IsNullOrWhiteSpace(latestRaw) || !Version.TryParse(latestRaw.TrimStart('v', 'V'), out var latest))
            {
                return new UpdateCheckResult(
                    currentText,
                    null,
                    UpdateAvailable: false,
                    Summary: $"Versão {currentText} instalada (manifesto local sem número de versão válido).");
            }

            string latestText = latest.ToString(3);
            var normalizedCurrent = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
            var normalizedLatest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
            bool available = normalizedLatest > normalizedCurrent;

            string summary = available
                ? $"Nova versão {latestText} disponível (versão atual: {currentText})."
                : $"Você já está usando a versão mais recente ({currentText}).";

            return new UpdateCheckResult(currentText, latestText, available, summary, notes);
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(
                currentText,
                null,
                UpdateAvailable: false,
                Summary: $"Versão {currentText} instalada (manifesto de atualização local inválido).");
        }
    }

    public static UpdateCheckResult CheckFromFile(Version currentVersion, string? manifestPath = null)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        string path = string.IsNullOrWhiteSpace(manifestPath)
            ? Path.Combine(AppContext.BaseDirectory, "update-manifest.json")
            : manifestPath;

        if (!File.Exists(path))
            return Check(currentVersion, manifestJson: null);

        return Check(currentVersion, File.ReadAllText(path));
    }
}
