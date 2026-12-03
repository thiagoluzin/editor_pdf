namespace PDFStudio.Core.Pdf;

public enum ProtectedViewMode
{
    Off,
    UntrustedOnly,
    AllFiles
}

public sealed record ProtectedViewDecision(bool IsProtected, string Reason);

public sealed record ProtectedViewSettings(
    ProtectedViewMode Mode = ProtectedViewMode.UntrustedOnly,
    IReadOnlyList<string>? TrustedFolders = null,
    IReadOnlyList<string>? TrustedFiles = null)
{
    public ProtectedViewSettings Normalize() => new(
        Enum.IsDefined(Mode) ? Mode : ProtectedViewMode.UntrustedOnly,
        NormalizePaths(TrustedFolders),
        NormalizePaths(TrustedFiles));

    private static IReadOnlyList<string> NormalizePaths(IReadOnlyList<string>? items)
    {
        if (items is null || items.Count == 0) return [];
        var list = new List<string>(items.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in items)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw.Trim()));
                if (seen.Add(full)) list.Add(full);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }
        return list;
    }
}

/// <summary>
/// Política local do Modo de Exibição Protegida para documentos PDF de origem potencialmente não confiável
/// (incluindo Mark-of-the-Web <c>:Zone.Identifier</c> do Windows e pastas confiáveis).
/// </summary>
public static class ProtectedViewPolicy
{
    public const string UntrustedOriginReason =
        "Este PDF veio da internet (origem não confiável) e foi aberto no modo de exibição protegida. " +
        "Edição, links externos e anexos estão bloqueados.";

    public const string PolicyRestrictedReason =
        "Modo de exibição protegida ativo para arquivos fora das pastas confiáveis. " +
        "Edição, links externos e anexos estão bloqueados.";

    public static bool HasInternetMarkOfTheWeb(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var full = Path.GetFullPath(path);
            var adsPath = full + ":Zone.Identifier";
            if (!File.Exists(adsPath)) return false;
            foreach (var rawLine in File.ReadLines(adsPath))
            {
                var line = rawLine.Trim();
                if (!line.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase)) continue;
                if (int.TryParse(line.AsSpan("ZoneId=".Length).Trim(), out int zoneId) && zoneId >= 3)
                    return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    public static bool IsTrustedLocation(string path, ProtectedViewSettings? settings)
    {
        if (string.IsNullOrWhiteSpace(path) || settings is null) return false;
        string normalizedFile;
        try { normalizedFile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }

        if (settings.TrustedFiles is { Count: > 0 })
        {
            foreach (var file in settings.TrustedFiles)
            {
                if (string.IsNullOrWhiteSpace(file)) continue;
                try
                {
                    var normalizedTrustedFile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(file.Trim()));
                    if (string.Equals(normalizedFile, normalizedTrustedFile, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                }
            }
        }

        if (settings.TrustedFolders is { Count: > 0 })
        {
            foreach (var folder in settings.TrustedFolders)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                try
                {
                    var normalizedFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim()));
                    if (string.Equals(normalizedFile, normalizedFolder, StringComparison.OrdinalIgnoreCase))
                        return true;
                    var prefix = normalizedFolder.EndsWith(Path.DirectorySeparatorChar)
                        ? normalizedFolder
                        : normalizedFolder + Path.DirectorySeparatorChar;
                    if (normalizedFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                }
            }
        }

        return false;
    }

    public static ProtectedViewDecision Evaluate(string path, ProtectedViewSettings? settings)
    {
        var effective = (settings ?? new ProtectedViewSettings()).Normalize();
        if (effective.Mode == ProtectedViewMode.Off)
            return new ProtectedViewDecision(false, string.Empty);

        if (IsTrustedLocation(path, effective))
            return new ProtectedViewDecision(false, string.Empty);

        if (effective.Mode == ProtectedViewMode.AllFiles)
            return new ProtectedViewDecision(true, PolicyRestrictedReason);

        return HasInternetMarkOfTheWeb(path)
            ? new ProtectedViewDecision(true, UntrustedOriginReason)
            : new ProtectedViewDecision(false, string.Empty);
    }
}
