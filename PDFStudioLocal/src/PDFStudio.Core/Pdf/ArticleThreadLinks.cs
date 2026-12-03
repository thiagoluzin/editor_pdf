using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using static PDFStudio.Core.Pdf.PdfTokenNavigator;

namespace PDFStudio.Core.Pdf;

public sealed record ArticleLocation(int ThreadIndex, int BeadIndex);
public sealed record ArticleRegion(int PageIndex, ModelBounds Bounds);
public sealed record LinkedArticleFile(string FileName, int? ThreadIndex, string? Title, int BeadIndex);

internal static class ArticleThreadLinks
{
    internal static IEnumerable<IndirectReferenceToken> Beads(PdfDocument pdf, DictionaryToken? thread)
    {
        var seen = new HashSet<IndirectReference>();
        for (var next = Get(thread, "F"); next is IndirectReferenceToken bead && seen.Add(bead.Data);
            next = Get(ResolveDictionary(pdf, bead), "N"))
            yield return bead;
    }

    internal static string? TextString(PdfDocument pdf, IToken? token)
    {
        var resolved = Resolve(pdf, token);
        if (resolved is not (StringToken or HexToken)) return null;
        return PdfOutlineReader.DecodeTextBytes(BytesOf(resolved));
    }

    internal static ModelBounds? Bounds(PdfDocument pdf, DictionaryToken? bead)
    {
        if (GetArray(pdf, bead, "R") is not { Count: 4 } values) return null;
        var n = values.Select(v => Resolve(pdf, v)).OfType<NumericToken>().ToArray();
        if (n.Length != 4 || !n.All(v => double.IsFinite(v.Double))) return null;
        var box = ModelBounds.FromEdges(n[0].Double, n[1].Double, n[2].Double, n[3].Double);
        return box.IsEmpty ? null : box;
    }

    internal static ArticleRegion? Read(PdfDocument pdf, DictionaryToken action)
    {
        var threads = GetArray(pdf, pdf.Structure.Catalog.CatalogDictionary, "Threads");
        var destination = Get(action, "D");
        var thread = Resolve(pdf, destination) switch
        {
            NumericToken number when Index(number) is int i && i < threads.Count => threads[i],
            DictionaryToken when destination is IndirectReferenceToken reference =>
                threads.OfType<IndirectReferenceToken>().FirstOrDefault(t => t.Data.Equals(reference.Data)),
            StringToken or HexToken => FindByTitle(pdf, threads, TextString(pdf, destination)),
            _ => null
        };
        if (thread is null) return null;
        var beads = Beads(pdf, ResolveDictionary(pdf, thread));
        var entry = Get(action, "B");
        var selected = Resolve(pdf, entry) switch
        {
            null when entry is null => beads.FirstOrDefault(),
            NumericToken number when Index(number) is int i => beads.ElementAtOrDefault(i),
            DictionaryToken when entry is IndirectReferenceToken reference => beads.FirstOrDefault(b => b.Data.Equals(reference.Data)),
            _ => null
        };
        var bead = ResolveDictionary(pdf, selected);
        if (Get(bead, "P") is not IndirectReferenceToken page || Bounds(pdf, bead) is not { } box) return null;
        int pageIndex = 0;
        foreach (var reference in PageReferences(pdf))
        {
            if (page.Data.Equals(reference)) return new(pageIndex, box);
            pageIndex++;
        }
        return null;
    }

    private static int? Index(NumericToken number) =>
        number.Double >= 0 && number.Double <= int.MaxValue && Math.Truncate(number.Double) == number.Double ? (int)number.Double : null;

    internal static LinkedArticleFile? ReadFile(PdfDocument pdf, DictionaryToken action)
    {
        var file = Resolve(pdf, Get(action, "F"));
        if (file is DictionaryToken spec)
        {
            if (GetName(spec, "FS") == "URL" || Has(spec, "EF")) return null;
            file = Get(spec, "UF") ?? Get(spec, "F");
        }
        var name = TextString(pdf, file);
        if (string.IsNullOrWhiteSpace(name) || !name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return null;
        var d = Resolve(pdf, Get(action, "D"));
        var title = TextString(pdf, d);
        int? thread = d is NumericToken num ? Index(num) : null;
        if (title is null && thread is null) return null;
        var b = Get(action, "B");
        int? index = b is null ? 0 : Resolve(pdf, b) is NumericToken bead ? Index(bead) : null;
        return index is int i ? new(name, thread, title, i) : null;
    }

    private static IToken? FindByTitle(PdfDocument pdf, IReadOnlyList<IToken> threads, string? title) =>
        title is null ? null : threads.FirstOrDefault(thread =>
            TextString(pdf, Get(GetDictionary(pdf, ResolveDictionary(pdf, thread), "I"), "Title")) == title);

    internal static IEnumerable<IndirectReference> PageReferences(PdfDocument pdf, CancellationToken token = default)
    {
        var pending = new Stack<IToken>();
        if (Get(pdf.Structure.Catalog.CatalogDictionary, "Pages") is { } root) pending.Push(root);
        var seen = new HashSet<IndirectReference>();
        while (pending.TryPop(out var node))
        {
            token.ThrowIfCancellationRequested();
            if (node is not IndirectReferenceToken reference || !seen.Add(reference.Data)) continue;
            var dictionary = ResolveDictionary(pdf, node);
            if (GetName(dictionary, "Type") == "Page") yield return reference.Data;
            else foreach (var kid in GetArray(pdf, dictionary, "Kids").Reverse()) pending.Push(kid);
        }
    }
}
