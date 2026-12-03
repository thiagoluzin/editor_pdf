using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.MarkedContent;
using UglyToad.PdfPig.Parser;
using UglyToad.PdfPig.Tokens;
using PDFStudio.Core.Pdf;
using static PDFStudio.Core.Pdf.PdfTokenNavigator;

namespace PDFStudio.Analysis;

public sealed partial record AccessibleReadingPage
{
    // MCID numbers are local to the page or Form stream. PdfPig returns the painted
    // elements in invocation order, without the stream reference used by the tag tree.
    internal static Dictionary<MarkedContentElement, string?> ReadContentOwners(PdfDocument pdf, Page page,
        IEnumerable<MarkedContentElement> marked, CancellationToken token)
    {
        var occurrences = new Dictionary<(int, string), List<string?>>();
        var parsed = new Dictionary<string, IReadOnlyList<IGraphicsStateOperation>>();
        var active = new HashSet<string>();
        var parser = new PageContentParser(ReflectionGraphicsStateOperationFactory.Instance, new StackDepthGuard(256), true);
        var options = new ParsingOptions();
        var owners = new Dictionary<MarkedContentElement, string?>(ReferenceEqualityComparer.Instance);
        var node = page.Dictionary;
        var ancestors = new HashSet<string>();
        while (Get(node, "Resources") is null && ReferenceOf(Get(node, "Parent")) is { } parent && ancestors.Add(parent) &&
            GetDictionary(pdf, node, "Parent") is { } inherited) node = inherited;
        if (!Walk(page.Operations, GetDictionary(pdf, node, "Resources"), null)) return owners;
        foreach (var group in Flatten(marked).Where(m => m.MarkedContentIdentifier >= 0).GroupBy(m => (m.MarkedContentIdentifier, m.Tag)))
        {
            if (!occurrences.TryGetValue(group.Key, out var streams) || streams.Count != group.Count()) continue;
            int i = 0;
            foreach (var element in group) owners.Add(element, streams[i++]);
        }
        return owners;

        static IEnumerable<MarkedContentElement> Flatten(IEnumerable<MarkedContentElement> elements)
        {
            foreach (var element in elements)
            {
                yield return element;
                foreach (var child in Flatten(element.Children)) yield return child;
            }
        }

        bool Walk(IReadOnlyList<IGraphicsStateOperation> operations, DictionaryToken? resources, string? owner)
        {
            foreach (var op in operations)
            {
                token.ThrowIfCancellationRequested();
                if (op is BeginMarkedContentWithProperties begin)
                {
                    var properties = begin.Properties;
                    if (begin.PropertyDictionaryName is { } name)
                        properties = GetDictionary(pdf, GetDictionary(pdf, resources, "Properties"), name.Data);
                    if (Resolve(pdf, Get(properties, "MCID")) is not NumericToken mcid) continue;
                    var key = (mcid.Int, begin.Name.Data);
                    if (!occurrences.TryGetValue(key, out var list)) occurrences[key] = list = [];
                    list.Add(owner);
                }
                else if (op is InvokeNamedXObject draw)
                {
                    var target = Get(GetDictionary(pdf, resources, "XObject"), draw.Name.Data);
                    if (ResolveStream(pdf, target) is not { } stream || GetName(stream.StreamDictionary, "Subtype") != "Form") continue;
                    if (ReferenceOf(target) is not { } child || active.Count >= 128 || !active.Add(child)) return false;
                    if (!parsed.TryGetValue(child, out var sequence))
                    {
                        if (!PdfStreamDecoder.TryDecode(pdf, stream, out var bytes, out _)) return false;
                        using var input = new MemoryInputBytes(bytes);
                        parsed[child] = sequence = parser.Parse(page.Number, input, options.Logger);
                    }
                    if (!Walk(sequence, GetDictionary(pdf, stream.StreamDictionary, "Resources") ?? resources, child)) return false;
                    active.Remove(child);
                }
            }
            return true;
        }
    }
}
