using PDFStudio.Security;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using System.Xml.Linq;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Tokens;
using static PDFStudio.Core.Pdf.PdfTokenNavigator;

namespace PDFStudio.Analysis;

public sealed partial record AccessibleReadingPage(int Number, int Count, string Order, string Text)
{
    private static readonly UnsupervisedReadingOrderDetector ColumnOrder =
        new(5, UnsupervisedReadingOrderDetector.SpatialReasoningRules.ColumnWise, false);

    public static AccessibleReadingPage Read(string path, int pageNumber, CancellationToken token,bool contentOrder = false)
    {
        using var input = File.OpenRead(path);
        using var pdf = PdfDocument.Open(input, PdfReadOptions.Create());
        return Read(pdf,pageNumber,token,contentOrder:contentOrder);
    }

    public static void ExportText(string path, string destination, CancellationToken token,bool contentOrder = false)
    {
        if (!string.Equals(Path.GetExtension(destination), ".txt", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um arquivo de texto com a extensão .txt.");
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $".texto-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var input = File.OpenRead(path))
            using (var pdf = PdfDocument.Open(input, PdfReadOptions.Create()))
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
            {
                for (int page = 1; page <= pdf.NumberOfPages; page++)
                {
                    token.ThrowIfCancellationRequested();
                    if (page > 1) writer.Write("\n\f\n");
                    writer.Write(Read(pdf,page,token,contentOrder:contentOrder).Text);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
        }
        finally { File.Delete(temporary); }
    }

    private static AccessibleReadingPage Read(PdfDocument pdf,int pageNumber,CancellationToken token,XElement? structure = null,bool contentOrder = false)
    {
        token.ThrowIfCancellationRequested();
        var page = pdf.GetPage(pageNumber);
        var catalog = pdf.Structure.Catalog.CatalogDictionary;
        var tree = GetDictionary(pdf, catalog, "StructTreeRoot");
        var roleMap = GetDictionary(pdf, tree, "RoleMap");
        var resolvedRoles = new Dictionary<string,string>(StringComparer.Ordinal);
        var elements = new Dictionary<int, List<MarkedContentElement>>();
        Dictionary<MarkedContentElement, string?>? owners = null;
        var ignored = new HashSet<Letter>(ReferenceEqualityComparer.Instance);
        var covered = new HashSet<Letter>(ReferenceEqualityComparer.Instance);
        var replacements = new Dictionary<Letter, MarkedContentElement>(ReferenceEqualityComparer.Instance);
        var paragraphs = new List<string>();
        var markedContents = page.GetMarkedContents();
        foreach (var marked in markedContents) Index(marked, false);
        var pageId = tree is null ? null : FindPage(Get(catalog, "Pages"), pageNumber, 0);
        var seen = new HashSet<string>();
        var visited = new HashSet<(string? Owner, int Id)>();
        if (pageId is not null) Visit(Get(tree, "K"), null, 0, structure);
        bool tagged = paragraphs.Count > 0;
        var rest = page.Letters.Where(l => !ignored.Contains(l) && !covered.Contains(l)).ToArray();
        var remainder = Layout(rest,contentOrder);
        paragraphs.AddRange(remainder);
        if (structure is not null)
            foreach (string block in remainder) structure.Add(new XElement("P", CleanXml(block)));
        string order = tagged ? (remainder.Length == 0 ? "Ordem das tags" : "Tags e blocos sem marcação") :
            contentOrder ? "Ordem das linhas no conteúdo do PDF" : "Ordem estimada pela disposição do texto";
        return new(pageNumber, pdf.NumberOfPages, order, string.Join(Environment.NewLine + Environment.NewLine, paragraphs));

        void Index(MarkedContentElement element, bool artifact)
        {
            token.ThrowIfCancellationRequested();
            artifact |= element.IsArtifact;
            if (artifact) ignored.UnionWith(element.Letters);
            else if (element.MarkedContentIdentifier >= 0)
            {
                if (!elements.TryGetValue(element.MarkedContentIdentifier, out var list))
                    elements[element.MarkedContentIdentifier] = list = [];
                list.Add(element);
            }
            foreach (var child in element.Children) Index(child, artifact);
            if (!artifact && element.ActualText is not null)
                foreach (var letter in AllLetters(element)) replacements[letter] = element;
        }

        static IEnumerable<Letter> AllLetters(MarkedContentElement element) =>
            element.Letters.Concat(element.Children.SelectMany(AllLetters));

        string? FindPage(IToken? reference, int number, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 128) return null;
            var dict = ResolveDictionary(pdf, reference);
            if (GetName(dict, "Type") == "Page") return number == 1 ? ReferenceOf(reference) : null;
            foreach (var kid in GetArray(pdf, dict, "Kids"))
            {
                var child = ResolveDictionary(pdf, kid);
                int count = GetName(child, "Type") == "Page" ? 1 : (int)GetNumber(child, "Count");
                if (count <= 0) continue;
                if (number <= count) return FindPage(kid, number, depth + 1);
                number -= count;
            }
            return null;
        }

        void Visit(IToken? entry, string? inheritedPage, int depth, XElement? parent)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 128 || (ReferenceOf(entry) is { } reference && !seen.Add(reference))) return;
            switch (Resolve(pdf, entry))
            {
                case ArrayToken array:
                    foreach (var item in array.Data) Visit(item, inheritedPage, depth + 1, parent);
                    break;
                case NumericToken number when inheritedPage == pageId:
                    Mark(number.Int, null, parent);
                    break;
                case DictionaryToken node:
                    string? pg = ReferenceOf(Get(node, "Pg")) ?? inheritedPage;
                    if (GetName(node, "Type") == "MCR")
                    {
                        if (pg == pageId) Mark((int)GetNumber(node, "MCID", -1), ReferenceOf(Get(node, "Stm")), parent);
                        break;
                    }
                    var start = paragraphs.Count;
                    var role = GetName(node, "S");
                    var element = parent is null || string.IsNullOrEmpty(role) ? null : new XElement(System.Xml.XmlConvert.EncodeLocalName(role));
                    if (element is not null)
                    {
                        if (StringValue(Get(node, "Lang")) is { } lang) element.SetAttributeValue(XNamespace.Xml + "lang", CleanXml(lang));
                        if (StringValue(Get(node, "Alt")) is { } alt) element.SetAttributeValue("alt", CleanXml(alt));
                        if (StringValue(Get(node, "T")) is { } title) element.SetAttributeValue("title", CleanXml(title));
                    }
                    Visit(Get(node, "K"), pg, depth + 1, element ?? parent);
                    if (role is not null && roleMap is not null && !Has(node,"NS")) role = ResolveRole(role);
                    string? alternative = StringValue(Get(node, "ActualText")) ??
                        (role is "Figure" or "Formula" or "Form" || role == "Link" && paragraphs.Count == start
                            ? StringValue(Get(node, "Alt")) : null);
                    if (alternative is not null && pg == pageId)
                    {
                        element?.ReplaceNodes(CleanXml(alternative));
                        paragraphs.RemoveRange(start, paragraphs.Count - start);
                        if (!string.IsNullOrWhiteSpace(alternative)) paragraphs.Add(alternative);
                    }
                    else if (role is "P" or "Span" or "H" or "H1" or "H2" or "H3" or "H4" or "H5" or "H6" && paragraphs.Count > start + 1)
                    {
                        var joined = string.Join(" ", paragraphs.Skip(start));
                        paragraphs.RemoveRange(start, paragraphs.Count - start);
                        paragraphs.Add(joined);
                    }
                    if (element is { FirstNode: not null }) parent!.Add(element);
                    break;
            }
        }

        string ResolveRole(string role)
        {
            if (resolvedRoles.TryGetValue(role,out var known)) return known;
            string target = role;
            var chain = new HashSet<string>(StringComparer.Ordinal);
            while (!PDFStudio.Core.Compliance.StructureRoleMap.StandardRoles.Contains(target) &&
                Resolve(pdf,Get(roleMap,target)) is NameToken mapped)
            {
                if (!chain.Add(target)) return role;
                target = mapped.Data;
            }
            foreach (var alias in chain) resolvedRoles[alias] = target;
            return resolvedRoles[role] = target;
        }

        void Mark(int id, string? owner, XElement? parent)
        {
            if (!elements.TryGetValue(id, out var matches) || !visited.Add((owner, id))) return;
            if (matches.Count > 1 || owner is not null)
            {
                owners ??= ReadContentOwners(pdf, page, markedContents, token);
                matches = matches.Where(m => owners.TryGetValue(m, out var stream) && stream == owner).ToList();
                if (matches.Count == 0) return;
            }
            var marked = matches[0];
            var letters = marked.Letters.Where(l => !ignored.Contains(l) && covered.Add(l)).ToArray();
            foreach (var repeated in matches.Skip(1)) covered.UnionWith(repeated.Letters);
            string text = marked.ActualText ?? marked.AlternateDescription ?? string.Join(" ", Layout(letters));
            if (!string.IsNullOrWhiteSpace(text))
            {
                paragraphs.Add(text);
                parent?.Add(new XElement("text", CleanXml(text)));
            }
        }

        string? StringValue(IToken? raw) => Resolve(pdf, raw) switch
        {
            StringToken s => s.Data, HexToken h => h.Data, _ => null
        };

        string[] Layout(IReadOnlyList<Letter> letters,bool byContent = false)
        {
            token.ThrowIfCancellationRequested();
            if (letters.Count == 0) return [];
            var words = NearestNeighbourWordExtractor.Instance.GetWords(letters);
            var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
            var emitted = new HashSet<MarkedContentElement>(ReferenceEqualityComparer.Instance);
            if (byContent)
            {
                // Letters arrive in paint order. Keep reconstructed words and their spacing
                // together even when the producer paints a line using several text operators.
                var position = new Dictionary<Letter,int>(ReferenceEqualityComparer.Instance);
                for (int i=0;i<letters.Count;i++) position.TryAdd(letters[i],i);
                var lines = blocks.SelectMany(b => b.TextLines)
                    .OrderBy(line => line.Words.SelectMany(w => w.Letters).Min(l => position[l]));
                return lines.Select(line => string.Join(" ",line.Words.Select(WordText).Where(s => s.Length > 0)))
                    .Where(s => s.Length > 0).ToArray();
            }
            var ordered = ColumnOrder.Get(blocks);
            if (replacements.Count == 0)
                return ordered.Select(b => string.Join(" ", b.TextLines.Select(line => line.Text.Trim())))
                    .Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
            return ordered.Select(b => string.Join(" ",b.TextLines.SelectMany(line => line.Words).Select(WordText)
                .Where(word => word.Length != 0))).Where(block => block.Length != 0).ToArray();

            string WordText(Word word)
            {
                if (replacements.Count == 0) return word.Text.Trim();
                var text = new System.Text.StringBuilder();
                foreach (var glyph in word.Letters)
                {
                    if (!replacements.TryGetValue(glyph, out var span)) text.Append(glyph.Value);
                    else if (emitted.Add(span)) text.Append(span.ActualText);
                }
                return text.ToString().Trim();
            }
        }
    }
}
