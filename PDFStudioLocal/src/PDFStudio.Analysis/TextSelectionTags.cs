using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig.Content;

namespace PDFStudio.Analysis;

public static class TextSelectionTags
{
    public static void Apply(string source, string destination, string role, IReadOnlyDictionary<int,HashSet<PdfRect>>? bounds,
        string expectedText, CancellationToken token, IReadOnlyDictionary<(int Page,PdfRect Bounds),WordSlice>? slices = null)
    {
        using var extractor = new PdfPigTextExtractor(source);
        using var reader = new PdfFileReader(source);
        var numbers = (bounds?.Keys ?? Enumerable.Range(0,extractor.PageCount)).Select(p => p + 1).ToArray();
        var selection = new List<SelectedPageText>();
        var extracted = new StringBuilder();
        PdfDocumentModel? fullModel = null;
        foreach (var model in PdfAnalyzer.ReadSelectedPages(source,numbers,token))
        {
            var page = reader.Document.GetPage(model.PageIndex + 1);
            var order = Enumerable.Repeat(-1,page.Letters.Count).ToArray();
            var selected = new List<WordBox>();
            var wanted = bounds?[model.PageIndex];
            var matched = new HashSet<PdfRect>();
            extractor.Extract(model.PageIndex,out _,(word,glyphs) =>
            {
                if (wanted != null && !wanted.Contains(word.Bounds)) return;
                bool firstMatch = matched.Add(word.Bounds);
                if (slices != null && slices.TryGetValue((model.PageIndex,word.Bounds),out var part))
                {
                    if (!firstMatch) throw SelectionChanged();
                    var clipped = word.Slice(part);
                    if (string.Concat(glyphs.Select(i => page.Letters[i].Value)) != word.Text) throw SelectionChanged();
                    int offset = 0;
                    foreach (int glyph in glyphs)
                    {
                        int end = offset + page.Letters[glyph].Value.Length;
                        if ((offset < part.Start && part.Start < end) || (offset < part.End && part.End < end))
                            throw new InvalidOperationException("A fonte desenha essas letras juntas. Selecione o caractere composto inteiro para criar a tag.");
                        if (offset >= part.Start && end <= part.End) order[glyph] = selected.Count;
                        offset = end;
                    }
                    selected.Add(clipped);
                    return;
                }
                foreach (var glyph in glyphs) order[glyph] = selected.Count;
                selected.Add(word);
            });
            if (wanted != null && !wanted.SetEquals(matched)) throw SelectionChanged();
            if (selected.Count == 0) continue;
            if (extracted.Length > 0) extracted.AppendLine();
            SelectionResolver.AppendWords(extracted,selected);

            var marked = page.GetMarkedContents();
            var owners = marked.Count == 0 ? null : AccessibleReadingPage.ReadContentOwners(reader.Document,page,marked,token);
            var protectedLetters = new HashSet<Letter>(ReferenceEqualityComparer.Instance);
            int high = -1;
            foreach (var item in marked) Index(item,false);
            if (page.Letters.Where((_,i) => order[i] >= 0).Any(protectedLetters.Contains))
                throw new InvalidOperationException("A seleção inclui conteúdo que já tem marcação. Revise a tag existente em Acessibilidade e ordem de leitura.");
            var byId = model.TextObjects.ToDictionary(t => t.Id);
            var shows = new List<SelectedTextShow>();
            foreach (var run in page.Letters.Select((letter,i) => (letter,i)).GroupBy(e => e.letter.TextSequence))
            {
                var glyphs = run.ToArray();
                if (!glyphs.Any(g => order[g.i] >= 0)) continue;
                string prefix = $"p{model.PageIndex}/c";
                if (!byId.TryGetValue($"p{model.PageIndex}/t{run.Key}",out var text) || !text.OperatorRange.IsValid ||
                    !text.SourceStreamId.StartsWith(prefix,StringComparison.Ordinal) ||
                    !int.TryParse(text.SourceStreamId[prefix.Length..].Split('/',2)[0],out int stream))
                    throw new InvalidOperationException("Não foi possível localizar o trecho no fluxo de texto da página.");
                if (text.FormPath.Any(f => f.HasStructureParent))
                {
                    // Keeping a tagged form's object number preserves existing MCR references.
                    // Verify uniqueness across all pages before editing that stream in place.
                    fullModel ??= new PdfAnalyzer().Analyze(source,token);
                    text = fullModel.Pages[model.PageIndex].TextObjects.Single(t => t.Id == text.Id);
                }
                bool whole = order[glyphs[0].i] >= 0 && order[glyphs[^1].i] >= 0 &&
                    glyphs.All(g => order[g.i] >= 0 || string.IsNullOrWhiteSpace(g.letter.Value));
                if (whole)
                {
                    shows.Add(new(stream,text,true,[new(0,text.SourceOperandBytes.Length,glyphs.Where(g => order[g.i] >= 0).Min(g => order[g.i]))]));
                    continue;
                }
                int unit = text.Font?.Subtype switch { null => 0, "Type0" => text.Encoding is "Identity-H" or "Identity-V" ? 2 : 0, _ => 1 };
                if (unit == 0 || text.SourceOperandBytes.Length != (long)glyphs.Length * unit)
                    throw new InvalidOperationException("A fonte não identifica os limites de cada caractere. Selecione o trecho de texto inteiro.");
                var spans = new List<TaggedByteRange>();
                for (int i = 0; i < glyphs.Length;)
                {
                    if (order[glyphs[i].i] < 0) { i++; continue; }
                    int first = i, last = i, firstOrder = order[glyphs[i].i];
                    for (++i; i < glyphs.Length; i++)
                    {
                        if (order[glyphs[i].i] >= 0)
                        {
                            last = i;
                            firstOrder = Math.Min(firstOrder,order[glyphs[i].i]);
                        }
                        else if (!string.IsNullOrWhiteSpace(glyphs[i].letter.Value)) break;
                    }
                    spans.Add(new(first * unit,(last + 1) * unit,firstOrder));
                }
                shows.Add(new(stream,text,false,spans));
            }
            selection.Add(new(model.PageIndex,high,shows));

            void Index(MarkedContentElement item, bool covered)
            {
                if (item.MarkedContentIdentifier >= 0 && (owners == null || !owners.TryGetValue(item,out var owner) || owner is null))
                    high = Math.Max(high,item.MarkedContentIdentifier);
                covered |= item.MarkedContentIdentifier >= 0 || item.IsArtifact || item.ActualText is not null;
                if (covered) protectedLetters.UnionWith(item.Letters);
                foreach (var child in item.Children) Index(child,covered);
            }
        }
        if (extracted.Length == 0 || extracted.ToString() != (slices == null ? expectedText : expectedText.Trim())) throw SelectionChanged();
        PdfStructureEditor.TagText(source,destination,selection,role,token);
    }

    private static InvalidOperationException SelectionChanged() =>
        new("O texto ou a posição mudou. Selecione novamente as palavras na revisão atual.");
}
