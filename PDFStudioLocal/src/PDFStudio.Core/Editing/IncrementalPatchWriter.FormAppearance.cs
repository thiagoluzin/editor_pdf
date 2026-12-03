using System.Text;
using PDFStudio.Core.Forms;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

public sealed partial class IncrementalPatchWriter
{
    private static int AddWidgetAppearance(PdfFormField field, bool? state, PatchSource source,
        IReadOnlyDictionary<int, (long offset, int gen)> map, ObjectNumberAllocator allocator,
        List<AppendedObject> appended, FontPlanSet changes, bool defaultDecoration = true, double opacity = 1)
    {
        var text = field.IsToggle || field.IsPassword || field.Barcode.HasValue ? "" :
            field.Kind == PdfFormFieldKind.PushButton ? field.ButtonCaption ?? "" :
            field.IsChoice && !field.IsDropDown ? string.Concat(field.Choices.Select(c => c.Label.ReplaceLineEndings(" "))) :
            field.IsChoice && field.ChoiceIndices.Count > 0 ? field.Choices[field.ChoiceIndices[0]].Label : field.Value;
        text = text.ReplaceLineEndings(field.IsMultiline ? "" : " ").Replace('\t', ' ');
        FontResource? font = null;
        var rich = field.IsRichText && field.RichValue is not null && text.Length > 0
            ? new RichFormAppearance(field, ResolveRichFont) : null;
        var original = rich is null ? FormSourceFont.ForText(field.SourceFont, text) : null;
        if (original is not null && field.SourceFont is { RecoveredCidText: not null } recovered)
            AddRecoveredCharacterMap(recovered, source, map, changes, allocator, appended);
        if (rich is null && original is null && text.Any(ch => !WinAnsiEncoding.TryToByte(ch, out _)))
        {
            font = Embed(new FontInfo { ResourceName = "Helv", BaseFont = field.TextFont }, text);
            original = FormSourceFont.ForEmbedded(font.Program, font.FontObjectNumber, text);
        }
        var (dict, content) = AcroFormEngine.BuildWidgetAppearanceStream(field, state, font?.FontObjectNumber, font?.Family, original, defaultDecoration, opacity, rich);
        var number = allocator.Next();
        appended.Add(new(number, BuildStreamObject(number, dict, content)));
        return number;

        FormSourceFont ResolveRichFont(RichFormFace face, string letters)
        {
            if (field.SourceFont is { } supplied && supplied.IsBold == face.Bold && supplied.IsItalic == face.Italic &&
                face.Family == field.TextFont && FormSourceFont.ForText(supplied, letters) is { } existing)
            {
                if (supplied.RecoveredCidText != null) AddRecoveredCharacterMap(supplied, source, map, changes, allocator, appended);
                return existing;
            }
            var resource = Embed(new FontInfo { ResourceName = "Rich", BaseFont = face.Family,
                Weight = face.Bold ? 700 : 400, IsItalic = face.Italic }, letters);
            return FormSourceFont.ForEmbedded(resource.Program, resource.FontObjectNumber, letters);
        }

        FontResource Embed(FontInfo info, string letters)
        {
            var candidate = new FontResolver().Resolve(info, letters);
            if (candidate?.FontFilePath is not { } path)
                throw new NotSupportedException($"Nenhuma fonte local cobre todos os caracteres do campo '{field.Name}'.");
            if (!changes.ByKey.TryGetValue(path, out var resource))
            {
                var bytes = LoadFontFile(path, candidate.UsedFamily);
                resource = new FontResource { Font = SimpleFontEmbedder.Build(candidate.UsedFamily, bytes) ??
                    throw new InvalidDataException($"Fonte inválida para o campo '{field.Name}'."),
                    Family = candidate.UsedFamily, FontObjectNumber = allocator.Next(),
                    FontFileObjectNumber = allocator.Next(), DescriptorObjectNumber = allocator.Next() };
                PrepareUnicodeFont(resource, [letters], allocator);
                changes.ByKey[path] = resource;
            }
            else resource.AddUnicodeText(letters);
            return resource;
        }
    }

    private static byte[] FlattenWidgetAppearances(PatchSource source, IReadOnlyDictionary<int, (long offset, int gen)> map,
        FontPlanSet changes, IReadOnlyList<PdfFormField> fields, ObjectNumberAllocator allocator,
        List<AppendedObject> appended, ref string resources)
    {
        var faces = new List<(int Object, ModelBounds Box, ModelBounds Rect)>();
        foreach (var field in fields)
        {
            if (field.Bounds.IsEmpty) continue;
            var widget = field.IsNew ? null : PendingDictionary(source, map, changes, field.WidgetObjectNumber);
            if (widget is not null && ((PdfPageTree.ReadInt(widget, "/F") ?? 0) & (1 | 2 | 32)) != 0) continue;
            // A toggle can reuse either original state even if its value changed.
            var original = widget is not null && !field.IsPassword && (field.IsToggle ||
                field.Value == field.OriginalValue && field.RichValue == field.OriginalRichValue &&
                field.ChoiceIndices.SequenceEqual(field.OriginalChoiceIndices))
                ? NormalAppearance(widget, field) : 0;
            if (original > 0)
            {
                var stream = PendingDictionary(source, map, changes, original) ??
                    throw new InvalidDataException($"Aparência ausente no campo '{field.Name}'.");
                var box = ReadBoxEntry(source, map, stream, "BBox") ??
                    throw new InvalidDataException($"Aparência sem BBox no campo '{field.Name}'.");
                var matrix = ReadNumericArray(source, map, stream, "Matrix") switch
                {
                    null => ModelMatrix.Identity,
                    [var a, var b, var c, var d, var e, var f] => new ModelMatrix(a, b, c, d, e, f),
                    _ => throw new InvalidDataException($"Matriz inválida no campo '{field.Name}'.")
                };
                var transformed = matrix.TransformBounds(box);
                if (!transformed.IsEmpty) faces.Add((original, transformed, field.Bounds));
            }
            else
            {
                var number = AddWidgetAppearance(field, null, source, map, allocator, appended, changes);
                faces.Add((number, new(0, 0, Math.Max(8, field.Bounds.Width), Math.Max(8, field.Bounds.Height)), field.Bounds));
            }
        }

        var operators = new StringBuilder();
        if (faces.Count > 0)
            resources = InsertNamedResourceEntries(source, map, changes, resources, "XObject", "PSWidget",
                faces.Select(face => face.Object).ToArray(), (i, name) =>
                {
                    var (_, box, rect) = faces[i];
                    var sx = rect.Width / box.Width;
                    var sy = rect.Height / box.Height;
                    operators.Append($"q {Num(sx)} 0 0 {Num(sy)} {Num(rect.Left - sx * box.Left)} {Num(rect.Bottom - sy * box.Bottom)} cm /{name} Do Q\n");
                });
        return Encoding.ASCII.GetBytes(operators.ToString());

        int NormalAppearance(string widget, PdfFormField field)
        {
            var ap = AppearanceEntry(widget, "AP", source, map, changes);
            if (ap is null) return 0;
            var normal = AppearanceEntry(ap, "N", source, map, changes);
            if (normal is null) return 0;
            if (PdfDictionaryText.FindTopLevelKey(normal, "BBox") >= 0) return ReferenceAtKey(ap, "N");
            var state = field.IsToggle ? (field.IsChecked ? field.OnState : "Off") : field.Value;
            return ReferenceAtKey(normal, state);
        }
    }

    private static int ReferenceAtKey(string dictionary, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dictionary, key);
        return at < 0 ? 0 : PdfDictionaryText.ReadReference(dictionary, PdfDictionaryText.SkipWhitespace(dictionary, at)).objNum;
    }

    private static string? AppearanceEntry(string parent, string key, PatchSource source,
        IReadOnlyDictionary<int, (long offset, int gen)> map, FontPlanSet changes)
    {
        var at = PdfDictionaryText.FindTopLevelKey(parent, key);
        if (at < 0) return null;
        var pos = PdfDictionaryText.SkipWhitespace(parent, at);
        if (PdfDictionaryText.IsDirectDictionary(parent, pos)) return PdfDictionaryText.ReadBalancedDictionary(parent, pos);
        var (number, _) = PdfDictionaryText.ReadReference(parent, pos);
        return number > 0 && map.ContainsKey(number) ? PendingDictionary(source, map, changes, number) : null;
    }
}
