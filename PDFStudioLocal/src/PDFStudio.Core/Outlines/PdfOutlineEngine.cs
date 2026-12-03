using System.Globalization;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Outlines;

/// <summary>Um objeto novo para gravar a árvore de marcadores (<c>/Outlines</c>).</summary>
public sealed record OutlineNewObject(int ObjectNumber, string Dictionary);

/// <summary>
/// Leitura e construção incremental da árvore de marcadores (<c>/Outlines</c>, ISO 32000-1 §12.3.3).
/// </summary>
public static class PdfOutlineEngine
{
    public static bool InitiallyExpanded(PdfBookmarkNode node) => node.SourceDictionary is not { } dict || IsExpanded(dict);

    private static bool IsExpanded(string dictionary)
    {
        int key = PdfDictionaryText.FindTopLevelKey(dictionary, "Count");
        int value = key < 0 ? -1 : PdfDictionaryText.SkipWhitespace(dictionary, key);
        return value < 0 || value >= dictionary.Length || dictionary[value] != '-';
    }
    /// <summary>Lê marcadores existentes do arquivo preservando níveis e destinos de página.</summary>
    public static IReadOnlyList<PdfBookmarkNode> ReadBookmarks(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        using var reader = PdfTextObjectReader.OpenForNavigation(pdfPath);
        return ReadBookmarks(reader);
    }

    public static IReadOnlyList<PdfBookmarkNode> ReadBookmarks(PdfTextObjectReader reader)
    {
        var outline = PdfOutlineReader.Read(reader);
        var result = new List<PdfBookmarkNode>(outline.Items.Count);
        foreach (var item in outline.Items)
        {
            string displayTitle = string.IsNullOrWhiteSpace(item.Title) ? "(Sem título)" : item.Title;
            result.Add(new PdfBookmarkNode
            {
                Title = displayTitle, SourceTitle = displayTitle,
                SourceObjectNumber = item.ObjectNumber, SourceDictionary = item.Dictionary,
                DestinationView = item.DestinationView, UriAction = item.UriAction,
                ActionName = item.ActionName, FileDestination = item.FileDestination,
                HasUnresolvedTarget = item.PageIndex is null && item.UriAction is null && item.Dictionary is { } source &&
                    (PdfDictionaryText.FindTopLevelKey(source, "A") >= 0 || PdfDictionaryText.FindTopLevelKey(source, "Dest") >= 0),
                PageIndex = item.PageIndex ?? -1, SourcePageIndex = item.PageIndex ?? -1,
                Level = Math.Max(1, item.Level),
            });
        }
        return result;
    }

    /// <summary>Cria um objeto independente. Referências de outro PDF nunca entram no arquivo de destino.</summary>
    public static PdfBookmarkNode CopyBookmark(PdfBookmarkNode source, int level, int pageCount, bool sameRevision)
    {
        int page = source.PageIndex < pageCount ? source.PageIndex : -1;
        bool keepDictionary = sameRevision && source.SourceDictionary is not null;
        string dict = keepDictionary ? source.SourceDictionary! : "<< >>";
        if (!keepDictionary && source.SourceDictionary is { } original)
        {
            foreach (string key in new[] { "F", "C" })
            {
                int index = PdfDictionaryText.FindTopLevelKey(original, key);
                if (index < 0) continue;
                int start = PdfDictionaryText.SkipWhitespace(original, index);
                string value = original[start..PdfDictionaryText.SkipValue(original, start)];
                bool valid = key == "F" ? int.TryParse(value, out int flags) && flags is >= 0 and <= 3
                    : value.StartsWith('[') && value.EndsWith(']') && ColorComponents(value[1..^1]);
                if (valid) dict = PdfDictionaryText.InsertEntry(dict, dict.Length, key, value);
            }
            if (!InitiallyExpanded(source)) dict = PdfDictionaryText.InsertEntry(dict, dict.Length, "Count", "-1");
        }
        if (!keepDictionary && page < 0 && source.UriAction is { } uri)
            dict = PdfDictionaryText.InsertEntry(dict, dict.Length, "A", $"<< /S /URI /URI {PdfDictionaryText.TextString(uri)} >>");
        return new()
        {
            Title = source.Title, PageIndex = page, Level = level, TopY = page >= 0 ? source.TopY : null,
            SourceDictionary = dict, SourceTitle = keepDictionary ? source.SourceTitle : null,
            SourcePageIndex = keepDictionary ? source.SourcePageIndex : page < 0 ? -1 : null,
            UriAction = source.UriAction, DestinationView = page >= 0 ? source.DestinationView : null,
            HasUnresolvedTarget = keepDictionary && source.HasUnresolvedTarget,
            ActionName = keepDictionary ? source.ActionName : null, FileDestination = keepDictionary ? source.FileDestination : null,
            DestinationEdited = keepDictionary && source.DestinationEdited,
        };
    }

    private static bool ColorComponents(string values)
    {
        var parts = values.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3 && parts.All(value => PdfNumber(value, out var n) && n is >= 0 and <= 1);
    }

    private static bool PdfNumber(string value, out double number) => double.TryParse(value,
        NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    private static string PortableView(string? view)
    {
        return PdfDestinationView.Parse(view)?.PdfSyntax ?? "/Fit";
    }

    /// <summary>
    /// Gera o objeto raiz <c>/Type /Outlines</c> e todos os nós de marcador encadeados via <c>/Prev</c>/<c>/Next</c>/<c>/First</c>/<c>/Last</c>.
    /// </summary>
    public static (int OutlinesRootObjectNumber, IReadOnlyList<OutlineNewObject> Objects) BuildOutlines(
        IReadOnlyList<PdfBookmarkNode> nodes,
        IReadOnlyList<int> pageObjectNumbers,
        Func<int> allocate, Func<int, int?>? generationOf = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(pageObjectNumbers);
        ArgumentNullException.ThrowIfNull(allocate);

        string Reference(int number) => PdfDictionaryText.ReferenceWithGeneration(number, generationOf?.Invoke(number) ?? 0);
        var root = new Item(allocate(), null);
        var built = new List<Item> { root };
        var ancestors = new List<Item> { root };
        var pending = new Stack<(PdfBookmarkNode Node, int Level)>(nodes.Reverse().Select(node => (node, node.Level)));
        var seen = new HashSet<PdfBookmarkNode>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var entry))
        {
            if (!seen.Add(entry.Node)) continue;
            int level = Math.Clamp(entry.Level, 1, ancestors.Count);
            if (ancestors.Count > level) ancestors.RemoveRange(level, ancestors.Count - level);
            var parent = ancestors[^1];
            var node = entry.Node;
            int number = node.SourceObjectNumber > 0 && generationOf?.Invoke(node.SourceObjectNumber) is not null
                ? node.SourceObjectNumber : allocate();
            var item = new Item(number, node) { Parent = parent, Position = parent.Children.Count };
            parent.Children.Add(item);
            built.Add(item);
            ancestors.Add(item);
            for (int i = node.Children.Count - 1; i >= 0; i--) pending.Push((node.Children[i], level + 1));
        }

        var objects = new List<OutlineNewObject>(built.Count);
        for (int i = built.Count - 1; i >= 0; i--)
        {
            var item = built[i];
            var node = item.Node;
            string dict = node?.SourceDictionary ?? (node is null ? "<< /Type /Outlines >>" : "<< >>");
            bool expanded = IsExpanded(dict);
            foreach (var key in new[] { "Parent", "Prev", "Next", "First", "Last", "Count" })
                dict = PdfDictionaryText.RemoveEntry(dict, key);
            void Set(string key, string value)
            {
                dict = PdfDictionaryText.RemoveEntry(dict, key);
                dict = PdfDictionaryText.InsertEntry(dict, dict.Length, key, value);
            }
            if (item.Children.Count > 0)
            {
                Set("First", Reference(item.Children[0].Number));
                Set("Last", Reference(item.Children[^1].Number));
            }
            if (item.Children.Count > 0 || node is null)
                Set("Count", (expanded ? item.VisibleChildren : -item.VisibleChildren).ToString(CultureInfo.InvariantCulture));

            if (node is not null && item.Parent is { } parent)
            {
                parent.VisibleChildren += 1 + (expanded ? item.VisibleChildren : 0);
                Set("Parent", Reference(parent.Number));
                if (item.Position > 0) Set("Prev", Reference(parent.Children[item.Position - 1].Number));
                if (item.Position + 1 < parent.Children.Count) Set("Next", Reference(parent.Children[item.Position + 1].Number));
                if (node.SourceDictionary is null || node.Title != node.SourceTitle)
                    Set("Title", PdfDictionaryText.TextString(node.Title));
                if (node.SourceDictionary is null || node.PageIndex != node.SourcePageIndex || node.TopY.HasValue || node.DestinationEdited)
                {
                    dict = PdfDictionaryText.RemoveEntry(PdfDictionaryText.RemoveEntry(dict, "A"), "Dest");
                    if (node.PageIndex >= 0 && pageObjectNumbers.Count > 0)
                    {
                        string page = Reference(pageObjectNumbers[Math.Min(node.PageIndex, pageObjectNumbers.Count - 1)]);
                        string view = node.TopY is { } y ? $"/XYZ null {y.ToString("0.##", CultureInfo.InvariantCulture)} null" : PortableView(node.DestinationView);
                        Set("Dest", $"[{page} {view}]");
                    }
                    else if (node.PageIndex < 0 && node.UriAction is { } uri)
                        Set("A", $"<< /S /URI /URI {PdfDictionaryText.TextString(uri)} >>");
                }
            }
            objects.Add(new(item.Number, dict));
        }
        return (root.Number, objects);
    }

    private sealed class Item(int number, PdfBookmarkNode? node)
    {
        public int Number { get; } = number;
        public PdfBookmarkNode? Node { get; } = node;
        public Item? Parent { get; init; }
        public int Position { get; init; }
        public List<Item> Children { get; } = [];
        public int VisibleChildren { get; set; }
    }
}
