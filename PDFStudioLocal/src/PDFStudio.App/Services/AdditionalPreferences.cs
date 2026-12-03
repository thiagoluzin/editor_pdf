using System.Text.Json;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Signatures;

namespace PDFStudio.App.Services;

public sealed record GeneralPreferences(
    bool HistoryEnabled = true,
    bool RestoreAtStartup = false,
    bool DefaultHandTool = false,
    bool DetectTextAddresses = true);

public sealed record UserIdentityPreferences(
    string Name = "",
    string Title = "",
    string Organization = "",
    string OrganizationUnit = "",
    string Email = "")
{
    internal static UserIdentityPreferences Read(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return new();
        try
        {
            var parsed = obj.Deserialize<UserIdentityPreferences>();
            return parsed is null
                ? new()
                : new(
                    parsed.Name?.Trim() ?? "",
                    parsed.Title?.Trim() ?? "",
                    parsed.Organization?.Trim() ?? "",
                    parsed.OrganizationUnit?.Trim() ?? "",
                    parsed.Email?.Trim() ?? "");
        }
        catch (JsonException) { return new(); }
    }
}

public sealed record SignaturePreferences(
    bool VerifyOnOpen = true,
    string Digest = "SHA-256",
    bool UseCompatibilityFormat = false,
    string DefaultReason = "Aprovado e assinado digitalmente",
    string DefaultLocation = "",
    string TimestampServerUrl = "",
    SignatureVerificationTimeMode VerificationTimeMode = SignatureVerificationTimeMode.CurrentTime,
    IReadOnlyList<TimestampServerProfile>? TimestampServers = null,
    bool IncludeTimestampOnSign = false)
{
    public static IReadOnlyList<string> ValidDigests { get; } = ["SHA-256", "SHA-384", "SHA-512"];

    public IReadOnlyList<TimestampServerProfile> NormalizedServers
    {
        get
        {
            var list = new List<TimestampServerProfile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (TimestampServers is { Count: > 0 })
            {
                bool hasDefault = false;
                foreach (var item in TimestampServers)
                {
                    if (item is null || !TimestampServerProfile.IsValidUrl(item.Url)) continue;
                    var cleanUrl = item.Url.Trim();
                    if (!seen.Add(cleanUrl)) continue;
                    var cleanName = string.IsNullOrWhiteSpace(item.Name) ? cleanUrl : item.Name.Trim();
                    bool isDefault = item.IsDefault && !hasDefault;
                    if (isDefault) hasDefault = true;
                    list.Add(new TimestampServerProfile(cleanName, cleanUrl, isDefault));
                }
                if (list.Count > 0 && !hasDefault)
                    list[0] = list[0] with { IsDefault = true };
            }
            if (list.Count == 0 && !string.IsNullOrWhiteSpace(TimestampServerUrl) && TimestampServerProfile.IsValidUrl(TimestampServerUrl))
            {
                var url = TimestampServerUrl.Trim();
                list.Add(new TimestampServerProfile("Servidor padrão", url, IsDefault: true));
            }
            return list;
        }
    }

    public string EffectiveTimestampUrl
    {
        get
        {
            var servers = NormalizedServers;
            if (servers.FirstOrDefault(s => s.IsDefault) is { } preferred) return preferred.Url;
            return !string.IsNullOrWhiteSpace(TimestampServerUrl) && TimestampServerProfile.IsValidUrl(TimestampServerUrl)
                ? TimestampServerUrl.Trim()
                : "";
        }
    }

    public bool Equals(SignaturePreferences? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return VerifyOnOpen == other.VerifyOnOpen &&
               Digest == other.Digest &&
               UseCompatibilityFormat == other.UseCompatibilityFormat &&
               DefaultReason == other.DefaultReason &&
               DefaultLocation == other.DefaultLocation &&
               TimestampServerUrl == other.TimestampServerUrl &&
               VerificationTimeMode == other.VerificationTimeMode &&
               IncludeTimestampOnSign == other.IncludeTimestampOnSign &&
               NormalizedServers.SequenceEqual(other.NormalizedServers);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(VerifyOnOpen);
        hash.Add(Digest);
        hash.Add(UseCompatibilityFormat);
        hash.Add(DefaultReason);
        hash.Add(DefaultLocation);
        hash.Add(TimestampServerUrl);
        hash.Add(VerificationTimeMode);
        hash.Add(IncludeTimestampOnSign);
        foreach (var server in NormalizedServers) hash.Add(server);
        return hash.ToHashCode();
    }

    public static bool IsValidTimestampUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        return TimestampServerProfile.IsValidUrl(url);
    }

    internal static SignaturePreferences Read(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return new();
        try
        {
            var parsed = obj.Deserialize<SignaturePreferences>();
            if (parsed is null) return new();
            var digest = ValidDigests.Contains(parsed.Digest) ? parsed.Digest : "SHA-256";
            var timestamp = IsValidTimestampUrl(parsed.TimestampServerUrl) ? parsed.TimestampServerUrl?.Trim() ?? "" : "";
            var timeMode = Enum.IsDefined(parsed.VerificationTimeMode)
                ? parsed.VerificationTimeMode
                : SignatureVerificationTimeMode.CurrentTime;
            var servers = parsed.NormalizedServers;
            if (string.IsNullOrEmpty(timestamp) && servers.FirstOrDefault(s => s.IsDefault) is { } def)
                timestamp = def.Url;
            return new(
                parsed.VerifyOnOpen,
                digest,
                parsed.UseCompatibilityFormat,
                parsed.DefaultReason?.Trim() ?? "",
                parsed.DefaultLocation?.Trim() ?? "",
                timestamp,
                timeMode,
                servers,
                parsed.IncludeTimestampOnSign);
        }
        catch (JsonException) { return new(); }
    }
}

public static class ProtectedViewPreferences
{
    public static ProtectedViewSettings Read(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return new ProtectedViewSettings().Normalize();
        try
        {
            var parsed = obj.Deserialize<ProtectedViewSettings>();
            return (parsed ?? new ProtectedViewSettings()).Normalize();
        }
        catch (JsonException) { return new ProtectedViewSettings().Normalize(); }
    }

    public static bool AreEqual(ProtectedViewSettings left, ProtectedViewSettings right)
    {
        var a = left.Normalize();
        var b = right.Normalize();
        return a.Mode == b.Mode &&
               (a.TrustedFolders ?? []).SequenceEqual(b.TrustedFolders ?? [], StringComparer.OrdinalIgnoreCase) &&
               (a.TrustedFiles ?? []).SequenceEqual(b.TrustedFiles ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public static ProtectedViewSettings WithTrustedFolder(ProtectedViewSettings settings, string folder)
    {
        var normalized = settings.Normalize();
        var folders = (normalized.TrustedFolders ?? []).Concat([folder]).ToArray();
        return new ProtectedViewSettings(normalized.Mode, folders, normalized.TrustedFiles).Normalize();
    }
}

public sealed record ColorManagementPreferences(
    string WorkingRgbProfile = "sRGB IEC61966-2.1",
    string WorkingCmykProfile = "U.S. Web Coated (SWOP) v2",
    string WorkingGrayProfile = "Gray Gamma 2.2",
    ColorRenderingIntent RenderingIntent = ColorRenderingIntent.RelativeColorimetric,
    bool BlackPointCompensation = true)
{
    public static IReadOnlyList<string> WorkingRgbProfiles { get; } = ["sRGB IEC61966-2.1", "Adobe RGB (1998)", "ProPhoto RGB"];
    public static IReadOnlyList<string> WorkingCmykProfiles { get; } = ["U.S. Web Coated (SWOP) v2", "Coated FOGRA39", "GRACoL 2006"];
    public static IReadOnlyList<string> WorkingGrayProfiles { get; } = ["Gray Gamma 2.2", "Dot Gain 20%"];

    internal static ColorManagementPreferences Read(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return new();
        try
        {
            var parsed = obj.Deserialize<ColorManagementPreferences>();
            if (parsed is null) return new();
            return new(
                WorkingRgbProfiles.Contains(parsed.WorkingRgbProfile) ? parsed.WorkingRgbProfile : "sRGB IEC61966-2.1",
                WorkingCmykProfiles.Contains(parsed.WorkingCmykProfile) ? parsed.WorkingCmykProfile : "U.S. Web Coated (SWOP) v2",
                WorkingGrayProfiles.Contains(parsed.WorkingGrayProfile) ? parsed.WorkingGrayProfile : "Gray Gamma 2.2",
                Enum.IsDefined(parsed.RenderingIntent) ? parsed.RenderingIntent : ColorRenderingIntent.RelativeColorimetric,
                parsed.BlackPointCompensation);
        }
        catch (JsonException) { return new(); }
    }
}

public sealed record LanguagePreferences(
    string UiLanguage = "pt-BR",
    string DefaultDocumentLanguage = "pt-BR",
    string DefaultOcrLanguage = "por",
    string UiDirection = "Auto")
{
    public static IReadOnlyList<string> UiLanguages { get; } = ["pt-BR", "en-US", "es-ES", "ar", "he"];
    public static IReadOnlyList<string> DocumentLanguages { get; } = ["pt-BR", "en-US", "es-ES", "fr-FR", "de-DE", "ar", "he"];
    public static IReadOnlyList<string> OcrLanguages { get; } = ["por", "eng", "spa", "por+eng"];
    public static IReadOnlyList<string> UiDirections { get; } = ["Auto", "LTR", "RTL"];

    public bool IsRightToLeft =>
        string.Equals(UiDirection, "RTL", StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(UiDirection, "Auto", StringComparison.OrdinalIgnoreCase) &&
         PDFStudio.Core.Localization.LocalizationCatalog.IsRightToLeftLocale(UiLanguage));

    internal static LanguagePreferences Read(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return new();
        try
        {
            var parsed = obj.Deserialize<LanguagePreferences>();
            if (parsed is null) return new();
            return new(
                UiLanguages.Contains(parsed.UiLanguage) ? parsed.UiLanguage : "pt-BR",
                DocumentLanguages.Contains(parsed.DefaultDocumentLanguage) ? parsed.DefaultDocumentLanguage : "pt-BR",
                OcrLanguages.Contains(parsed.DefaultOcrLanguage) ? parsed.DefaultOcrLanguage : "por",
                UiDirections.Contains(parsed.UiDirection) ? parsed.UiDirection : "Auto");
        }
        catch (JsonException) { return new(); }
    }
}

public sealed record ConvertPreferences(
    string DefaultImageFormat = "PNG",
    int DefaultImageDpi = 300,
    int JpegQuality = 85,
    string DefaultOfficeMode = "Fidelity",
    bool PreserveBookmarks = true)
{
    public const int MinDpi = 72;
    public const int MaxDpi = 1200;
    public const int MinQuality = 10;
    public const int MaxQuality = 100;
    public static IReadOnlyList<string> ImageFormats { get; } = ["PNG", "JPEG", "TIFF"];
    public static IReadOnlyList<string> OfficeModes { get; } = ["Fidelity", "Editable"];

    internal static ConvertPreferences Read(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return new();
        try
        {
            var parsed = obj.Deserialize<ConvertPreferences>();
            if (parsed is null) return new();
            return new(
                ImageFormats.Contains(parsed.DefaultImageFormat) ? parsed.DefaultImageFormat : "PNG",
                Math.Clamp(parsed.DefaultImageDpi, MinDpi, MaxDpi),
                Math.Clamp(parsed.JpegQuality, MinQuality, MaxQuality),
                OfficeModes.Contains(parsed.DefaultOfficeMode) ? parsed.DefaultOfficeMode : "Fidelity",
                parsed.PreserveBookmarks);
        }
        catch (JsonException) { return new(); }
    }
}

public sealed record CatalogPreferences(
    bool AutoUpdateIndex = true,
    bool IncludeNumbers = true,
    int MaxWordsPerPage = 10000,
    bool IgnoreShortWords = false)
{
    public const int MinWordsPerPage = 500;
    public const int MaxWordsLimit = 100000;

    internal static CatalogPreferences Read(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return new();
        try
        {
            var parsed = obj.Deserialize<CatalogPreferences>();
            if (parsed is null) return new();
            return parsed with
            {
                MaxWordsPerPage = Math.Clamp(parsed.MaxWordsPerPage, MinWordsPerPage, MaxWordsLimit)
            };
        }
        catch (JsonException) { return new(); }
    }
}

public sealed record FullScreenPreferences(
    int AdvanceSeconds = 0,
    bool Loop = false,
    bool ClickToAdvance = true,
    bool EscapeExits = true)
{
    public const int MaxAdvanceSeconds = 3600;

    internal static FullScreenPreferences Read(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return new();
        try
        {
            var parsed = obj.Deserialize<FullScreenPreferences>();
            return parsed is null
                ? new()
                : parsed with { AdvanceSeconds = Math.Clamp(parsed.AdvanceSeconds, 0, MaxAdvanceSeconds) };
        }
        catch (JsonException) { return new(); }
    }
}
