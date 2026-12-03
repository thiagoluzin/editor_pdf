using System.Text.Json;
using PDFStudio.Rendering;

namespace PDFStudio.App.Services;

internal sealed record ReadingPreferences(PageReadingColors Colors = PageReadingColors.Original, int TextSize = 22,
    string Voice = "", int Rate = 0, int Tone = 0, int Volume = 85, bool ContentOrder = false)
{
    internal static ReadingPreferences Read(JsonElement? saved)
    {
        if (saved is not { ValueKind: JsonValueKind.Object } root) return new();
        string String(string key) => root.TryGetProperty(key,out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
        int Number(string key,int min,int max,int fallback) => root.TryGetProperty(key,out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int i) && i >= min && i <= max ? i : fallback;
        return new(Enum.TryParse<PageReadingColors>(String(nameof(Colors)),out var colors) && Enum.IsDefined(colors)
                ? colors : PageReadingColors.Original, Number(nameof(TextSize),14,56,22),String(nameof(Voice)),
            Number(nameof(Rate),-10,10,0),Number(nameof(Tone),-10,10,0),Number(nameof(Volume),0,100,85),
            root.TryGetProperty(nameof(ContentOrder),out var order) && order.ValueKind == JsonValueKind.True);
    }

    internal void SaveChanges(DocumentHistory.State state, ReadingPreferences initial)
    {
        var latest = Read(state.ReadingOptions);
        state.ReadingOptions = JsonSerializer.SerializeToElement(new {
            Colors = (Colors == initial.Colors ? latest.Colors : Colors).ToString(),
            TextSize = TextSize == initial.TextSize ? latest.TextSize : TextSize,
            Voice = Voice == initial.Voice ? latest.Voice : Voice,
            Rate = Rate == initial.Rate ? latest.Rate : Rate,
            Tone = Tone == initial.Tone ? latest.Tone : Tone,
            Volume = Volume == initial.Volume ? latest.Volume : Volume,
            ContentOrder = ContentOrder == initial.ContentOrder ? latest.ContentOrder : ContentOrder
        });
    }
}
