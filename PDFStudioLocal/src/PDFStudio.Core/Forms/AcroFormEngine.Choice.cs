using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using System.Text;

namespace PDFStudio.Core.Forms;

public static partial class AcroFormEngine
{
    internal static string WriteChoiceValue(string dictionary, PdfFormField field)
    {
        dictionary = PdfDictionaryText.RemoveEntry(PdfDictionaryText.RemoveEntry(dictionary, "V"), "I");
        if (field.ChoiceIndices.Count == 0 && (!field.IsEditableChoice || field.Value.Length == 0)) return dictionary;
        var values = field.ChoiceIndices.Select(index => PdfDictionaryText.TextString(field.Choices[index].ExportValue));
        var value = field.AllowsMultiple ? "[" + string.Join(' ', values) + "]" : PdfDictionaryText.TextString(field.Value);
        var entries = $" /V {value}";
        if (field.ChoiceIndices.Count > 0) entries += " /I [" + string.Join(' ', field.ChoiceIndices) + "]";
        return dictionary.Insert(PdfDictionaryText.EndOfDictionary(dictionary, 0) - 2, entries + " ");
    }

    private static void DrawChoiceList(StringBuilder content, PdfFormField field, double width, double height, bool unicode, FormSourceFont? original)
    {
        var rows = Math.Max(1, (int)((height - 2) / 14));
        var top = Math.Clamp(field.TopChoiceIndex, 0, Math.Max(0, field.Choices.Count - rows));
        var highlighted = field.ChoiceIndices.ToHashSet();
        if (highlighted.Count > 0 && !highlighted.Any(i => i >= top && i < top + rows))
            top = Math.Clamp(highlighted.Min(), 0, Math.Max(0, field.Choices.Count - rows));
        for (var row = 0; row < rows && top + row < field.Choices.Count; row++)
        {
            var index = top + row;
            var y = Math.Max(1, height - 2 - (row + 1) * 14);
            if (highlighted.Contains(index))
                content.Append($"0.13 0.31 0.63 rg 1 {N(y)} {N(Math.Max(1, width - 2))} 14 re f 1 g\n");
            else content.Append("0.1 g\n");
            content.Append($"BT /Helv 10 Tf 3 {N(y + 3)} Td {AppearanceToken(field.Choices[index].Label, unicode, original)} Tj ET\n");
        }
    }

    private static string AppearanceToken(string text, bool unicode, FormSourceFont? original)
    {
        text = text.Replace('\t', ' ').ReplaceLineEndings(" ");
        if (original != null) return original.Token(text);
        if (unicode) return "<" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";
        var bytes = text.Select(ch => WinAnsiEncoding.TryToByte(ch, out var code) ? (char)code :
            throw new NotSupportedException($"O campo precisa de uma fonte com o caractere U+{(int)ch:X4}.")).ToArray();
        return "(" + Annotations.PdfAnnotationEngine.EscapePdfString(new string(bytes)) + ")";
    }

    private static string? RawEntry(string dict, string key)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        at = PdfDictionaryText.SkipWhitespace(dict, at);
        return dict[at..PdfDictionaryText.SkipValue(dict, at)];
    }

    private static string? ResolveToken(string? token, PdfTextObjectReader reader)
    {
        for (var depth = 0; token is not null && depth < 16; depth++)
        {
            token = token.Trim();
            if (!token.EndsWith('R') || token.Length == 0 || !char.IsAsciiDigit(token[0])) return token;
            var (number, _) = PdfDictionaryText.ReadReference(token, 0);
            if (number <= 0) return null;
            token = reader.ObjectBodyOf(number);
        }
        return null;
    }

    private static IReadOnlyList<string> ReadDefaultValues(string? token, PdfTextObjectReader reader)
    {
        var raw = ResolveToken(token, reader);
        if (string.IsNullOrEmpty(raw)) return [];
        if (raw[0] == '[') return ArrayItems(raw).Select(t => TextValue(t, reader)).ToArray();
        if (raw[0] == '/') return [raw[1..]];
        return PdfOutlineReader.ReadTextStringAt(raw, 0) is { } value ? [value] : [];
    }

    private static IReadOnlyList<string> ReadVisibilityTargets(string? token, PdfTextObjectReader reader)
    {
        if (ResolveToken(token, reader) is not { Length: > 0 } value) return [];
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in value[0] == '[' ? ArrayItems(value) : new[] { token! })
        {
            var body = ResolveToken(item, reader);
            if (body is null) continue;
            if (body.StartsWith("<<", StringComparison.Ordinal))
            {
                var subtype = ReadName(body, "Subtype");
                if (subtype is not (null or "Widget") || (subtype is null && RawEntry(body, "FT") is null && RawEntry(body, "Kids") is null)) continue;
            }
            if (ResetFieldName(item, reader) is { Length: > 0 } name) names.Add(name);
        }
        return names.ToArray();
    }

    private static string? ResetFieldName(string token, PdfTextObjectReader reader)
    {
        var body = ResolveToken(token, reader);
        if (body is null) return null;
        if (!body.StartsWith("<<", StringComparison.Ordinal)) return PdfOutlineReader.ReadTextStringAt(body, 0);
        var names = new Stack<string>();
        var visited = new HashSet<int>();
        while (body is not null)
        {
            if (ReadPdfString(body, "T") is { } part) names.Push(part);
            var parent = ReadReference(body, "Parent");
            if (parent <= 0 || !visited.Add(parent) || visited.Count > 128) break;
            body = reader.DictionaryOf(parent);
        }
        return names.Count == 0 ? null : string.Join(".", names);
    }

    private static IEnumerable<string> ArrayItems(string? token)
    {
        if (token is null || !token.StartsWith('[')) yield break;
        for (var at = PdfDictionaryText.SkipWhitespace(token, 1); at < token.Length && token[at] != ']';)
        {
            var end = PdfDictionaryText.SkipValue(token, at);
            if (end <= at) yield break;
            yield return token[at..end];
            at = PdfDictionaryText.SkipWhitespace(token, end);
        }
    }

    private static string TextValue(string token, PdfTextObjectReader reader) =>
        PdfOutlineReader.ReadTextStringAt(ResolveToken(token, reader) ?? "", 0) ?? "";

    private static List<PdfChoiceOption> ReadChoices(string? token, PdfTextObjectReader reader)
    {
        var choices = new List<PdfChoiceOption>();
        foreach (var entry in ArrayItems(ResolveToken(token, reader)))
        {
            var option = ResolveToken(entry, reader);
            if (option?.StartsWith('[') == true)
            {
                var pair = ArrayItems(option).Take(2).Select(item => TextValue(item, reader)).ToArray();
                if (pair.Length == 2) choices.Add(new(pair[0], pair[1]));
            }
            else if (option is not null)
            {
                var label = TextValue(option, reader);
                choices.Add(new(label, label));
            }
        }
        return choices;
    }
}
