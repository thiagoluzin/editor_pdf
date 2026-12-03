using System.Text.Json;

namespace PDFStudio.App.Services;

internal sealed record SearchPreferences(bool MatchCase = false, bool WholeWords = false, bool Comments = true,
    bool Bookmarks = true, bool Subfolders = true, int Limit = 5000)
{
    internal const int MaxLimit = 50000;

    internal static SearchPreferences Read(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } obj) return new();
        bool Flag(string key, bool fallback) => obj.TryGetProperty(key, out var item) ? item.ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false, _ => fallback
        } : fallback;
        int limit = obj.TryGetProperty(nameof(Limit), out var number) && number.ValueKind == JsonValueKind.Number &&
            number.TryGetInt32(out var n) && n is >= 1 and <= MaxLimit ? n : 5000;
        return new(Flag(nameof(MatchCase), false), Flag(nameof(WholeWords), false), Flag(nameof(Comments), true),
            Flag(nameof(Bookmarks), true), Flag(nameof(Subfolders), true), limit);
    }

    internal void SaveChanges(DocumentHistory.State state, SearchPreferences initial)
    {
        var latest = Read(state.SearchOptions);
        state.SearchOptions = JsonSerializer.SerializeToElement(new SearchPreferences(
            MatchCase == initial.MatchCase ? latest.MatchCase : MatchCase,
            WholeWords == initial.WholeWords ? latest.WholeWords : WholeWords,
            Comments == initial.Comments ? latest.Comments : Comments,
            Bookmarks == initial.Bookmarks ? latest.Bookmarks : Bookmarks,
            Subfolders == initial.Subfolders ? latest.Subfolders : Subfolders,
            Limit == initial.Limit ? latest.Limit : Limit));
    }
}
