namespace PDFStudio.Core.Editing;

public static partial class PageTreePlanner
{
    private static string CopyPageAnnotations(PageNodeInfo sourcePage, int pageNumber, BuildContext context)
    {
        var copies = new Dictionary<int, int>();
        var pending = new List<(int Original, int Number, string Dictionary)>();
        var listed = new List<int>();
        int CopyReference(int original)
        {
            if (copies.TryGetValue(original, out int existing)) return existing;
            var dictionary = context.Reader.DictionaryOf(original) ?? throw new InvalidDataException("Anotação ausente no PDF.");
            int number = context.Allocate();
            copies.Add(original, number);
            pending.Add((original, number, dictionary));
            return number;
        }

        foreach (var token in ArrayValues(EntryValue(sourcePage.Dictionary, "Annots")!, context))
        {
            if (token.StartsWith("<<", StringComparison.Ordinal))
            {
                int number = context.Allocate();
                pending.Add((0, number, token));
                listed.Add(number);
            }
            else if (token.EndsWith('R')) listed.Add(CopyReference(PdfDictionaryText.ReadReference(token, 0).objNum));
            else if (token != "null") throw new InvalidDataException("Referência de anotação inválida.");
        }

        for (int i = 0; i < pending.Count; i++)
        {
            var (originalNumber, number, dictionary) = pending[i];
            bool widget = EntryValue(dictionary, "Subtype") == "/Widget";
            if (widget) dictionary = CopyWidget(sourcePage, originalNumber, number, dictionary, context);
            if (EntryValue(dictionary, "StructParent") is { } keyValue)
            {
                var tags = context.Tags ??= new(context);
                var tagKey = tags.CopyAnnotation(keyValue, pageNumber, number, originalNumber);
                dictionary = SetEntry(dictionary, "/StructParent", tagKey);
            }
            dictionary = SetEntry(dictionary, "/P", Reference(pageNumber));
            if (EntryValue(dictionary, "NM") is not null)
                dictionary = SetEntry(dictionary, "/NM", $"(PDFStudio-{Guid.NewGuid():N})");
            foreach (var key in new[] { "Popup", "Parent", "IRT" })
            {
                if (widget && key == "Parent") continue;
                if (EntryValue(dictionary, key) is not { } related || !related.EndsWith('R')) continue;
                var original = PdfDictionaryText.ReadReference(related, 0).objNum;
                // A reply may intentionally reference a comment on another page.
                if (key == "IRT" && !copies.ContainsKey(original)) continue;
                dictionary = SetEntry(dictionary, "/" + key, Reference(CopyReference(original)));
            }
            context.NewObjects.Add(new PageTreeNewObject(number, dictionary, null));
        }
        return KidsValue(listed);
    }

    private static IEnumerable<string> ArrayValues(string array, BuildContext context)
    {
        if (!array.StartsWith('['))
            array = context.Reader.ObjectBodyOf(PdfDictionaryText.ReadReference(array, 0).objNum) ?? "";
        if (!array.StartsWith('[') || !array.EndsWith(']'))
            throw new InvalidDataException("A lista de referências do PDF está incompleta.");
        for (int i = PdfDictionaryText.SkipWhitespace(array, 1); i < array.Length - 1;)
        {
            var end = PdfDictionaryText.SkipValue(array, i);
            if (end <= i) throw new InvalidDataException("Entrada inválida na lista de referências do PDF.");
            yield return array[i..end];
            i = PdfDictionaryText.SkipWhitespace(array, end);
        }
    }

    private static string CopyWidget(PageNodeInfo page, int original, int copy, string widget, BuildContext context)
    {
        var parent = EntryValue(widget, "Parent");
        var combined = parent is null || EntryValue(widget, "T") is not null || EntryValue(widget, "FT") is not null;
        int field = combined ? original : PdfDictionaryText.ReadReference(parent!, 0).objNum;
        if (field <= 0) throw new InvalidDataException("Não foi possível identificar o campo deste formulário.");

        // A repeated form field has one value and a distinct widget on each page.
        // Keep the field's object number so /Fields, /CO, scripts and its parent still address it.
        if (combined)
        {
            string fieldDictionary = "<< >>";
            foreach (var key in new[] { "Parent", "FT", "T", "TU", "TM", "Ff", "V", "DV", "Opt",
                "I", "TI", "MaxLen", "Q", "DA", "DS", "RV", "Lock", "SV" })
            {
                if (EntryValue(widget, key) is not { } value) continue;
                fieldDictionary = SetEntry(fieldDictionary, "/" + key, value);
                widget = RemoveEntry(widget, key);
            }
            if (EntryValue(widget, "AA") is { } actions)
            {
                if (!actions.StartsWith("<<", StringComparison.Ordinal))
                    actions = context.Reader.DictionaryOf(PdfDictionaryText.ReadReference(actions, 0).objNum)
                        ?? throw new InvalidDataException("Ações do formulário ausentes.");
                string fieldActions = "<< >>";
                foreach (var key in new[] { "K", "F", "V", "C" })
                {
                    if (EntryValue(actions, key) is not { } action) continue;
                    fieldActions = SetEntry(fieldActions, "/" + key, action);
                    actions = RemoveEntry(actions, key);
                }
                fieldDictionary = SetEntry(fieldDictionary, "/AA", fieldActions);
                widget = SetEntry(widget, "/AA", actions);
            }
            widget = SetEntry(widget, "/Parent", Reference(field));
            if (!context.OriginalWidgets.ContainsKey(original))
            {
                var originalWidget = context.Allocate();
                context.OriginalWidgets.Add(original, originalWidget);
                context.NewObjects.Add(new(originalWidget, SetEntry(widget, "/P", Reference(page.ObjectNumber)), null));
                context.Patches[field] = SetEntry(fieldDictionary, "/Kids", KidsValue([originalWidget]));
                var source = context.Patches.GetValueOrDefault(page.ObjectNumber, page.Dictionary);
                var entries = ArrayValues(EntryValue(source, "Annots")!, context).Select(value =>
                    value.EndsWith('R') && PdfDictionaryText.ReadReference(value, 0).objNum == original
                        ? Reference(originalWidget) : value);
                context.Patches[page.ObjectNumber] = SetEntry(source, "/Annots", "[ " + string.Join(' ', entries) + " ]");
            }
        }

        var owner = context.Patches.GetValueOrDefault(field) ?? context.Reader.DictionaryOf(field)
            ?? throw new InvalidDataException("Campo pai ausente no PDF.");
        var children = ArrayValues(EntryValue(owner, "Kids") ?? "[]", context).Append(Reference(copy));
        context.Patches[field] = SetEntry(owner, "/Kids", "[ " + string.Join(' ', children) + " ]");
        return widget;
    }

    private static string? EntryValue(string dictionary, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dictionary, key);
        if (at < 0) return null;
        var start = PdfDictionaryText.SkipWhitespace(dictionary, at);
        return dictionary[start..PdfDictionaryText.SkipValue(dictionary, start)];
    }
}
