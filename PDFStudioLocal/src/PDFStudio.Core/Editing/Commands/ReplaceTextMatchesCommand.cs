using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing.Commands;

public sealed record SearchableTextRow(PageModel Page, IReadOnlyList<TextObject> Runs, string[] Values)
{
    public string Text { get; } = string.Concat(Values);
}
public sealed record EditableTextMatch(SearchableTextRow Row, int Start, int Length)
{
    public string Location => $"Pág. {Row.Page.PageIndex + 1} · ";
    public string Before => Row.Text[Math.Max(0, Start - 28)..Start];
    public string Found => Row.Text.Substring(Start, Length);
    public string After => Row.Text[(Start + Length)..Math.Min(Row.Text.Length, Start + Length + 40)];
}

public sealed class ReplaceTextMatchesCommand : ICommand
{
    private readonly List<ParagraphTextChange> _changes = [];
    private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
    public int Count { get; }
    public string Description => $"Substituir {Count} ocorrência(s)";

    public static IReadOnlyList<EditableTextMatch> Find(IEnumerable<PageModel> pages, string query, bool matchCase,
        bool wholeWords, CancellationToken token)
    {
        if (query.Length == 0) return [];
        var pattern = Regex.Escape(query);
        if (wholeWords) pattern = @"(?<![\p{L}\p{M}\p{N}\p{Pc}])" + pattern + @"(?![\p{L}\p{M}\p{N}\p{Pc}])";
        var search = new Regex(pattern, RegexOptions.CultureInvariant | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase));
        var matches = new List<EditableTextMatch>();
        foreach (var page in pages)
        {
            var seen = new HashSet<TextObject>();
            foreach (var item in page.TextObjects)
            {
                token.ThrowIfCancellationRequested();
                if (seen.Contains(item) || item.IsDeleted || item.IsInvisible || !(item.IsNativelyEditable || item.IsInserted)) continue;
                var runs = ParagraphClusterer.FindMixedStyleLine(page, item, includeUniformStyle: true) ?? [item];
                seen.UnionWith(runs);
                var row = new SearchableTextRow(page, runs, runs.Select(run => run.CurrentText).ToArray());
                foreach (Match match in search.Matches(row.Text))
                    matches.Add(new(row, match.Index, match.Length));
            }
        }
        return matches;
    }

    public ReplaceTextMatchesCommand(IEnumerable<EditableTextMatch> matches, string replacement, ITextEngine engine, bool allowLayoutChange)
    {
        foreach (var group in matches.GroupBy(match => match.Row))
        {
            var row = group.Key;
            if (!row.Values.SequenceEqual(row.Runs.Select(run => run.CurrentText)))
                throw new InvalidOperationException("O texto mudou desde a pesquisa. Localize as ocorrências novamente.");
            var next = row.Values.ToArray();
            var text = row.Text;
            foreach (var match in group.OrderByDescending(m => m.Start))
            {
                if (text.AsSpan(match.Start, match.Length).SequenceEqual(replacement)) continue;
                ApplyToRuns(row.Values, next, match, replacement);
                Count++;
            }
            try
            {
                if (ParagraphTextChange.Plan(row.Page, row.Runs, "", engine, allowLayoutChange, next) is { } change)
                    _changes.Add(change);
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidOperationException($"Página {row.Page.PageIndex + 1}. {ex.Message}", ex);
            }
        }
    }

    private static void ApplyToRuns(string[] originals, string[] values, EditableTextMatch match, string replacement)
    {
        // Distribute complete text elements over the font runs covered by the match.
        // Suffixes outside the match retain both their text and their original font.
        var boundaries = StringInfo.ParseCombiningCharacters(replacement).Append(replacement.Length).ToArray();
        int cursor = 0, used = 0;
        for (int i = 0; i < values.Length; i++)
        {
            int start = Math.Max(0, match.Start - cursor);
            int end = Math.Min(originals[i].Length, match.Start + match.Length - cursor);
            if (end > start)
            {
                var fraction = (double)(cursor + end - match.Start) / match.Length;
                int stop = boundaries[(int)Math.Round(fraction * (boundaries.Length - 1), MidpointRounding.AwayFromZero)];
                values[i] = values[i][..start] + replacement[used..stop] + values[i][end..];
                used = stop;
            }
            cursor += originals[i].Length;
        }
    }

    public void Execute() { foreach (var change in _changes) change.Execute(); }
    public void Undo() { for (int i = _changes.Count - 1; i >= 0; i--) _changes[i].Undo(); }
    public CommandRecord Serialize() => new(CommandRecordConstants.CurrentVersion, _created.ToString("o"),
        typeof(ReplaceTextMatchesCommand).FullName!, "", JsonSerializer.Serialize(_changes.Select(change => change.Serialize())));
}
