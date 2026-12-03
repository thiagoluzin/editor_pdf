using System.Text;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    private static (int OwnerObjectNumber, int ContentObjectNumber, int PageObjectNumber) ResolveTextTarget(
        PatchSource bytes, IReadOnlyDictionary<int, (long offset, int gen)> map, int pageIndex, TextEditState state)
    {
        if (state.PrivateFormObject > 0)
            return (state.PrivateFormObject, state.PrivateFormObject, ResolvePageObjectNumber(bytes, map, pageIndex));
        return ResolveTarget(bytes, map, pageIndex, state.SourceStreamId);
    }

    private static HashSet<(int Page, int Index)> FindSharedPageStreams(PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> map, IReadOnlyList<TextEditPlan> plans)
    {
        var targets = plans.Where(p => p.Insertion is null && p.State.OperatorRange.IsValid)
            .Select(p => (Page: ResolvePageObjectNumber(bytes, map, ParsePageIndex(p.State.SourceStreamId)),
                Index: ParseContentIndex(p.State.SourceStreamId))).ToHashSet();
        var shared = new HashSet<(int Page, int Index)>();
        if (targets.Count == 0) return shared;
        var first = new Dictionary<int, (int Page, int Index)>();
        foreach (var page in GetSourcePageTree(bytes, map).PageOrder)
        {
            var refs = ContentObjectNumbers(bytes, map, page);
            for (int i = 0; i < refs.Count; i++)
            {
                if (first.TryAdd(refs[i], (page, i))) continue;
                var earlier = first[refs[i]];
                if (targets.Contains(earlier)) shared.Add(earlier);
                if (targets.Contains((page, i))) shared.Add((page, i));
            }
        }
        return shared;
    }

    // Give every edited invocation a private stream. Delay changing the Do operands until text and
    // image replacements run, so every recorded range still refers to the original decoded bytes.
    private static IReadOnlyList<TextEditPlan> IsolatePageContent(PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> map, long previousXref, IReadOnlyList<TextEditPlan> plans,
        HashSet<(int Page, int Index)> sharedStreams,
        Dictionary<int, ContentEdit> calls, Stream destination)
    {
        var allocate = new ObjectNumberAllocator(bytes.HighestObject);
        var reader = new SourceObjectReader(bytes, map, null);
        var dictionaries = new Dictionary<int, string>();
        var streamData = new Dictionary<int, byte[]>();
        var roots = new Dictionary<(int Page, int Index), int>();
        var children = new Dictionary<(int ParentStream, long At), int>();
        var mapped = new List<TextEditPlan>(plans.Count);

        foreach (var plan in plans)
        {
            var state = plan.State;
            var page = ResolvePageObjectNumber(bytes, map, ParsePageIndex(state.SourceStreamId));
            var index = ParseContentIndex(state.SourceStreamId);
            if (state.FormPath.Count == 0 && !sharedStreams.Contains((page, index))) { mapped.Add(plan); continue; }
            if (!roots.TryGetValue((page, index), out var parentStream))
            {
                var refs = GetPageContentReferences(bytes, map, DictionaryOf(page));
                if (index < 0 || index >= refs.Count) throw new InvalidDataException("Stream da página ausente.");
                parentStream = CloneStream(refs[index].objNum);
                refs[index] = (parentStream, 0);
                var value = "[" + string.Join(" ", refs.Select(r => FormattableString.Invariant($"{r.objNum} {r.gen} R"))) + "]";
                dictionaries[page] = SetDictEntryValue(DictionaryOf(page), "Contents", value);
                roots.Add((page, index), parentStream);
            }
            if (state.FormPath.Count == 0) { mapped.Add(plan); continue; }

            var rootStream = parentStream;
            var privateForms = new List<int>();
            var owner = page;
            foreach (var call in state.FormPath)
            {
                if (!children.TryGetValue((parentStream, call.Range.Start), out var child))
                {
                    var resources = FindResources(bytes, map, DictionaryOf(owner))?.Dict ??
                        throw new InvalidDataException("O conteúdo gráfico não tem recursos.");
                    var xobjects = SubDictionary(resources, "XObject", DictionaryOf);
                    var name = PdfDictionaryText.PickFreeName(xobjects, "PSForm");
                    var originalDict = DictionaryOf(call.ObjectNumber);
                    bool tagged = PdfDictionaryText.FindTopLevelKey(originalDict, "StructParents") >= 0 ||
                                  PdfDictionaryText.FindTopLevelKey(originalDict, "StructParent") >= 0;
                    if (tagged && (!call.IsOnlyInvocation || map[call.ObjectNumber].gen != 0))
                        throw new NotSupportedException("Este bloco com tags é compartilhado. A edição exige separar suas referências de acessibilidade.");
                    // The parent tree and marked-content references identify a tagged Form by
                    // its stream object. Retain that identity when it has one invocation.
                    child = CloneStream(call.ObjectNumber, tagged ? call.ObjectNumber : null);
                    if (PdfDictionaryText.FindTopLevelKey(dictionaries[child], "Resources") < 0)
                        dictionaries[child] = SetDictEntryValue(dictionaries[child], "Resources", resources);
                    xobjects = SetDictEntryValue(xobjects, name, PdfDictionaryText.Reference(child));
                    dictionaries[owner] = SetDictEntryValue(DictionaryOf(owner), "Resources",
                        SetDictEntryValue(resources, "XObject", xobjects));
                    if (!calls.TryGetValue(parentStream, out var content))
                        calls[parentStream] = content = new ContentEdit { ContentObjectNumber = parentStream, OwnerObjectNumber = owner };
                    content.OperatorReplacements.Add(new OperatorReplacement(call.Range.Start, call.Range.End,
                        Encoding.ASCII.GetBytes("/" + name + " Do\n")));
                    children.Add((parentStream, call.Range.Start), child);
                }
                privateForms.Add(child);
                owner = parentStream = child;
            }
            var updated = plan with { State = state with { PrivateFormObject = owner } };
            var leaf = state.FormPath[^1];
            if (plan.Move is { } move && state.FormPath.All(f => f.CanSeparatePaint) &&
                !state.FormPath.SkipLast(1).Any(f => f.HasStructureParent) &&
                (!leaf.HasStructureParent || leaf.TextShows == 1 && !leaf.HasOtherPaint && leaf.ChildCalls.Count == 0) &&
                leaf.SilentOperators.TryGetValue(state.OperatorRange, out var silentText) &&
                state.FormPath[0].ParentTransform.TryInvert(out var inverse))
            {
                int drawing;
                if (leaf.TextShows == 1 && !leaf.HasOtherPaint && leaf.ChildCalls.Count == 0)
                {
                    int parentOfLeaf = privateForms.Count == 1 ? rootStream : privateForms[^2];
                    RewriteCall(parentOfLeaf, leaf.Range.Start, _ => []);
                    drawing = owner;
                }
                else
                {
                    // Keep every sibling mark in the source, including text that inherits
                    // this glyph run's advance. In the moving copy paint only the selection.
                    var originalContent = EditsFor(owner);
                    originalContent.OperatorReplacements.Add(new OperatorReplacement(state.OperatorRange.Start,
                        state.OperatorRange.End, Encoding.ASCII.GetBytes(silentText)));
                    drawing = CloneStream(leaf.ObjectNumber);
                    dictionaries[drawing] = dictionaries[owner];
                    SilenceSiblings(drawing, leaf, state.OperatorRange, null);
                    updated = updated with { State = updated.State with { PrivateFormObject = drawing } };
                }
                for (int i = privateForms.Count - 2; i >= 0; i--)
                {
                    var original = state.FormPath[i];
                    var overlay = CloneStream(original.ObjectNumber);
                    dictionaries[overlay] = dictionaries[privateForms[i]];
                    var childName = Link(overlay, drawing);
                    SilenceSiblings(overlay, original, state.FormPath[i + 1].Range, childName);
                    drawing = overlay;
                }
                var rootName = Link(page, drawing);
                var delta = move.PageTranslation;
                var x = inverse.A * delta.X + inverse.C * delta.Y;
                var y = inverse.B * delta.X + inverse.D * delta.Y;
                var overlayCall = Encoding.ASCII.GetBytes($"\nq 1 0 0 1 {Num(x)} {Num(y)} cm /{rootName} Do Q\n");
                RewriteCall(rootStream, state.FormPath[0].Range.Start, previous => [.. previous, .. overlayCall]);
                if (move.UseOriginalOperator) continue;
                updated = updated with { Move = null };
            }
            mapped.Add(updated);
        }

        var appended = dictionaries.Select(pair => new AppendedObject(pair.Key,
            streamData.TryGetValue(pair.Key, out var data)
                ? BuildStreamObject(pair.Key, EnsureLengthPlaceholder(pair.Value), data)
                : BuildDictionaryObject(pair.Key, pair.Value))).ToList();
        WriteOutput(destination, bytes, map, appended, previousXref);
        return mapped;

        ContentEdit EditsFor(int stream)
        {
            if (!calls.TryGetValue(stream, out var edit))
                calls[stream] = edit = new ContentEdit { ContentObjectNumber = stream, OwnerObjectNumber = stream };
            return edit;
        }

        void SilenceSiblings(int stream, FormInvocation form, OperatorRange selected, string? selectedChild)
        {
            var operators = EditsFor(stream).OperatorReplacements;
            foreach (var (range, silent) in form.SilentOperators)
                if (range != selected)
                    operators.Add(new OperatorReplacement(range.Start, range.End, Encoding.ASCII.GetBytes(silent)));
            foreach (var range in form.ChildCalls)
                operators.Add(new OperatorReplacement(range.Start, range.End, range == selected && selectedChild is not null
                    ? Encoding.ASCII.GetBytes("/" + selectedChild + " Do\n") : []));
        }

        void RewriteCall(int stream, long at, Func<byte[], byte[]> rewrite)
        {
            var operators = calls[stream].OperatorReplacements;
            int i = operators.FindIndex(op => op.Start == at);
            if (i < 0) throw new InvalidDataException("Chamada gráfica ausente.");
            operators[i] = operators[i] with { NewOperator = rewrite(operators[i].NewOperator) };
        }

        string Link(int owner, int child)
        {
            var dict = DictionaryOf(owner);
            var resources = FindResources(bytes, map, dict)?.Dict ?? throw new InvalidDataException("Recursos gráficos ausentes.");
            var xobjects = SubDictionary(resources, "XObject", DictionaryOf);
            var name = PdfDictionaryText.PickFreeName(xobjects, "PSMov");
            xobjects = SetDictEntryValue(xobjects, name, PdfDictionaryText.Reference(child));
            dictionaries[owner] = SetDictEntryValue(dict, "Resources", SetDictEntryValue(resources, "XObject", xobjects));
            return name;
        }

        string DictionaryOf(int number) => dictionaries.TryGetValue(number, out var current) ? current :
            reader.DictionaryOf(number) ?? throw new InvalidDataException("Dicionário PDF ausente.");

        int CloneStream(int source, int? retainId = null)
        {
            var original = reader.RawStreamOf(source) ?? throw new InvalidDataException("Stream gráfico ausente.");
            var id = retainId ?? allocate.Next();
            dictionaries[id] = original.Dictionary;
            streamData[id] = original.Data;
            return id;
        }

    }

    private static string SubDictionary(string parent, string key, Func<int, string> dictionaryOf)
    {
        var at = PdfDictionaryText.FindTopLevelKey(parent, key);
        if (at < 0) throw new InvalidDataException("Recurso gráfico ausente.");
        var start = PdfDictionaryText.SkipWhitespace(parent, at);
        return PdfDictionaryText.IsDirectDictionary(parent, start)
            ? PdfDictionaryText.ReadBalancedDictionary(parent, start) ?? throw new InvalidDataException("Recurso gráfico incompleto.")
            : dictionaryOf(PdfDictionaryText.ReadReference(parent, start).objNum);
    }

    private static List<(int objNum, int gen)> GetPageContentReferences(PatchSource bytes,
        IReadOnlyDictionary<int, (long offset, int gen)> map, string pageDict)
    {
        var at = PdfDictionaryText.FindTopLevelKey(pageDict, "Contents");
        if (at < 0) return [];
        var start = PdfDictionaryText.SkipWhitespace(pageDict, at);
        var value = pageDict[start..PdfDictionaryText.SkipValue(pageDict, start)];
        if (!value.StartsWith('['))
        {
            var reference = PdfDictionaryText.ReadReference(value, 0);
            if (!map.TryGetValue(reference.objNum, out var entry)) throw new InvalidDataException("Conteúdo da página ausente.");
            // A reference can point either to one stream or to an array of stream references.
            var objectStart = bytes.Find("obj", entry.offset, bytes.Length);
            if (objectStart < 0) throw new InvalidDataException("Objeto de conteúdo incompleto.");
            var arrayStart = bytes.SkipTrivia(objectStart + 3);
            if (arrayStart >= bytes.Length || bytes.ByteAt(arrayStart) != '[') return [reference];
            bool comment = false;
            int ch;
            while ((ch = bytes.Stream.ReadByte()) >= 0)
            {
                if (comment) { if (ch is 10 or 13) comment = false; }
                else if (ch == '%') comment = true;
                else if (ch == ']') break;
            }
            if (ch < 0) throw new InvalidDataException("Lista de conteúdos incompleta.");
            value = Encoding.Latin1.GetString(bytes.Read(arrayStart, bytes.Stream.Position - arrayStart));
        }
        var refs = new List<(int, int)>();
        for (int i = PdfDictionaryText.SkipWhitespace(value, 1); i < value.Length && value[i] != ']';)
        {
            int end = PdfDictionaryText.SkipValue(value, i);
            if (end <= i || value[end - 1] != 'R' || !char.IsAsciiDigit(value[i]))
                throw new InvalidDataException("Referência inválida na lista de conteúdos da página.");
            refs.Add(PdfDictionaryText.ReadReference(value, i));
            i = PdfDictionaryText.SkipWhitespace(value, end);
        }
        return refs;
    }
}
