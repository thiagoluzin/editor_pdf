namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    public int RemoveBatesNumbering(string sourcePath, string outputPath, bool allowSignatureLoss)
    {
        using var source = new PatchSource(sourcePath);
        var xref = FindLastTrailerOffset(source);
        RejectUnsupportedFeatures(source, allowSignatureLoss);
        var map = BuildObjectMap(source, xref);
        var tree = GetSourcePageTree(source, map);
        var changes = new FontPlanSet();
        var identified = new Dictionary<(int objNum, int gen), bool>();
        foreach (int page in tree.PageOrder)
        {
            var contents = GetPageContentReferences(source, map, tree.Leaves[page].Dictionary);
            if (contents.RemoveAll(IsBates) == 0) continue;
            SetContentReferences(source, map, changes, page, contents);
        }
        if (changes.DictionaryPatches.Count > 0)
        {
            var objects = changes.DictionaryPatches.Select(kv => new AppendedObject(kv.Key, BuildDictionaryObject(kv.Key, kv.Value))).ToList();
            PublishOutput(outputPath, source, map, objects, xref);
        }
        return changes.DictionaryPatches.Count;

        bool IsBates((int objNum, int gen) reference)
        {
            if (identified.TryGetValue(reference, out var known)) return known;
            if (!map.TryGetValue(reference.objNum, out var entry) || entry.gen != reference.gen)
                throw new InvalidDataException("Referência inválida no conteúdo da página.");
            var dict = source.ReadDictionary(entry.offset);
            var at = dict is null ? -1 : PdfDictionaryText.FindTopLevelKey(dict, "PDFStudioMark");
            if (dict is null || at < 0) return identified[reference] = false;
            int start = PdfDictionaryText.SkipWhitespace(dict, at);
            return identified[reference] = dict[start..PdfDictionaryText.SkipValue(dict, start)] == "/Bates";
        }
    }
}
