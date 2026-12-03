using System.Text.Json;

namespace PDFStudio.App.Services;

internal enum WebsiteDecision { Ask, Allow, Block }

internal sealed class PdfWebsiteAccess
{
    public WebsiteDecision Mode { get; set; }
    public Dictionary<string, WebsiteDecision> Sites { get; set; } = [];

    internal static PdfWebsiteAccess Read(JsonElement? saved)
    {
        var settings = new PdfWebsiteAccess();
        if (saved is not { ValueKind: JsonValueKind.Object } json) return settings;
        if (json.TryGetProperty(nameof(Mode), out var mode) &&
            mode.ValueKind == JsonValueKind.Number && mode.TryGetInt32(out var number) && Enum.IsDefined((WebsiteDecision)number))
            settings.Mode = (WebsiteDecision)number;
        if (json.TryGetProperty(nameof(Sites), out var sites) && sites.ValueKind == JsonValueKind.Object)
        {
            foreach (var rule in sites.EnumerateObject())
                if (rule.Value.ValueKind == JsonValueKind.Number && rule.Value.TryGetInt32(out var value) &&
                    (WebsiteDecision)value is WebsiteDecision.Allow or WebsiteDecision.Block)
                    settings.Sites[rule.Name] = (WebsiteDecision)value;
        }
        return settings;
    }

    internal static string? Origin(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https") || address.Host.Length == 0)
            return null;
        try
        {
            return new UriBuilder(address.Scheme, address.IdnHost, address.IsDefaultPort ? -1 : address.Port)
                .Uri.GetLeftPart(UriPartial.Authority);
        }
        catch (UriFormatException) { return null; }
    }

    internal WebsiteDecision Decide(Uri address)
    {
        if (address.IsAbsoluteUri && address.Scheme == "mailto") return WebsiteDecision.Ask;
        if (Origin(address) is not { } origin) return WebsiteDecision.Block;
        var decision = Mode == WebsiteDecision.Ask ? Sites.GetValueOrDefault(origin) : Mode;
        if (decision == WebsiteDecision.Block) return decision;
        return decision == WebsiteDecision.Allow && address.UserInfo.Length == 0 ? decision : WebsiteDecision.Ask;
    }
}
