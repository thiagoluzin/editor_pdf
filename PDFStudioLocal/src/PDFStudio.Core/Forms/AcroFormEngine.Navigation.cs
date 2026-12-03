using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using System.Text.Json.Nodes;

namespace PDFStudio.Core.Forms;

public static partial class AcroFormEngine
{
    public static async Task<IReadOnlyList<string>> PageTabOrdersAsync(string path, IReadOnlyList<int> pages,
        string? order = null, string? destination = null, CancellationToken token = default)
    {
        var args = new JsonObject { ["doc"] = 1 };
        if (order is not null)
        {
            args["order"] = order;
            args["pages"] = new JsonArray(pages.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray());
        }
        var result = await PdfCraftCommands.OnDocumentAsync(path, [new JsonObject { ["tool"] = "form_tab_order", ["args"] = args }],
            destination, token).ConfigureAwait(false);
        var all = result["page_tabs"]!.AsArray();
        return pages.Select(p => (string)all[p - 1]!).ToArray();
    }

    private static Dictionary<int, int> ReadWidgetStructureOrder(string catalog, PdfTextObjectReader reader)
    {
        var result = new Dictionary<int, int>();
        var visited = new HashSet<int>();
        if (reader.DictionaryEntry(catalog, "StructTreeRoot") is { } root) Visit(RawEntry(root, "K"), 0);
        return result;

        void Visit(string? data, int depth)
        {
            if (data is null || depth > 128) return;
            if (data.EndsWith('R'))
            {
                var (number, _) = PdfDictionaryText.ReadReference(data, 0);
                if (number <= 0 || !visited.Add(number)) return;
                data = reader.ObjectBodyOf(number)?.Trim();
            }
            if (string.IsNullOrEmpty(data)) return;
            if (data[0] == '[')
            {
                foreach (var child in ArrayItems(data)) Visit(child, depth + 1);
            }
            else if (data.StartsWith("<<", StringComparison.Ordinal))
            {
                if (ReadName(data, "Type") == "OBJR")
                {
                    if (ReadReference(data, "Obj") is > 0 and var obj) result.TryAdd(obj, result.Count);
                }
                else Visit(RawEntry(data, "K"), depth + 1);
            }
        }
    }

    public static IReadOnlyList<PdfFormField> NavigationOrder(PageModel page)
    {
        var fields = page.FormFields.Where(f => f.CanFill && f.IsVisibleOnPage).ToList();
        var mode = page.FormFields.FirstOrDefault(f => f.PageTabOrder is not null)?.PageTabOrder;
        if (mode == "S") return fields.OrderBy(f => f.StructureOrder ?? int.MaxValue).ToArray();
        if (mode is not ("R" or "C") || !page.DisplayToPage.TryInvert(out var display)) return fields;
        var rtl = fields.Any(f => f.RightToLeftOrder);
        var rows = mode == "R";
        var pending = fields.Select(f =>
        {
            var b = display.TransformBounds(f.Bounds);
            var left = rtl ? -b.Right : b.Left;
            return (Field: f, Start: rows ? -b.Top : left, Size: rows ? b.Height : b.Width,
                Across: rows ? left : -b.Top);
        }).OrderBy(b => b.Start).ToList();
        var sequence = new List<PdfFormField>(fields.Count);
        while (pending.Count > 0)
        {
            var anchor = pending[0];
            var center = anchor.Start + anchor.Size / 2;
            var band = pending.Where(b => b.Start <= center && b.Start + b.Size >= center).ToList();
            if (band.Count == 0) band.Add(anchor);
            sequence.AddRange(band.OrderBy(b => b.Across).Select(b => b.Field));
            var included = band.Select(b => b.Field).ToHashSet();
            pending.RemoveAll(b => included.Contains(b.Field));
        }
        return sequence;
    }
}
