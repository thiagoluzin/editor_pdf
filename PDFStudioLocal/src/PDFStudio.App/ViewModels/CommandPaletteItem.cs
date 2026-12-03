using System.Windows.Input;
using PDFStudio.Core.Shell;

namespace PDFStudio.App.ViewModels;

public sealed record CommandPaletteItem(
    string Id,
    string Title,
    string Category,
    string Shortcut,
    ICommand Command)
{
    internal ICommand? MenuCommand { get; init; }
}

public static class CommandPaletteFilter
{
    public static IReadOnlyList<CommandPaletteItem> Filter(
        IEnumerable<CommandPaletteItem> items,
        string? query)
    {
        ArgumentNullException.ThrowIfNull(items);

        var tokens = CommandPaletteMatcher.Tokenize(query);
        if (tokens.Length == 0)
        {
            return items.Where(i => i.Command.CanExecute(null)).ToArray();
        }

        return items
            .Where(item => CommandPaletteMatcher.MatchesAllTokens(item.Title, item.Category, item.Shortcut, tokens))
            .OrderByDescending(item => item.Command.CanExecute(null))
            .ToArray();
    }
}
