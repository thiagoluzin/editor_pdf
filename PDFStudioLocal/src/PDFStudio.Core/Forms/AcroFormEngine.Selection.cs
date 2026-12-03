using System.Text.Json;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

public static partial class AcroFormEngine
{
    // Only interpret this field-to-field assignment. Preserve other authors' actions as supplied.
    [GeneratedRegex("""\A\s*if\s*\(\s*!\s*event\s*\.\s*willCommit\s*\)\s*(?<braced>\{)?\s*(?:this\s*\.\s*)?getField\s*\(\s*(?<target>"(?:[^"\\\r\n]|\\.)*"|'(?:[^'\\\r\n]|\\.)*')\s*\)\s*\.\s*value\s*=\s*event\s*\.\s*(?<mode>changeEx|change)\s*;?\s*(?(braced)\})\s*\z""", RegexOptions.CultureInvariant, 100)]
    private static partial Regex CopyChoiceScript();

    internal static string SelectionAction(ChoiceCopyRule rule)
    {
        string js = ChoiceScript(rule);
        return $"<< /S /JavaScript /JS {PdfDictionaryText.TextString(js)} >>";
    }

    private static string ChoiceScript(ChoiceCopyRule rule) =>
        $"if (!event.willCommit) {{ this.getField({JsonSerializer.Serialize(rule.TargetName)}).value = event.{(rule.UseExportValue ? "changeEx" : "change")}; }}";

    private static string? DecodeFieldName(string literal)
    {
        // Both quote styles occur in Acrobat scripts. Retain JSON escape sequences, including Unicode.
        var json = new System.Text.StringBuilder().Append('"');
        for (int i = 1; i < literal.Length - 1; i++)
        {
            char c = literal[i];
            if (c == '\\')
            {
                char next = literal[++i];
                if (next != '\'') json.Append('\\');
                json.Append(next);
            }
            else
            {
                if (c == '"') json.Append('\\');
                json.Append(c);
            }
        }
        return JsonSerializer.Deserialize<string>(json.Append('"').ToString());
    }

    private static (ChoiceCopyRule? Rule, bool Other) ReadSelectionAction(List<(int Number,string Dict)> chain, int owner, PdfTextObjectReader reader)
    {
        ChoiceCopyRule? rule = null;
        foreach (var item in chain)
        {
            if (RawEntry(item.Dict, "AA") is null) continue;
            var actions = reader.DictionaryEntry(item.Dict, "AA");
            if (actions is null) return (null,true);
            if (RawEntry(actions, "K") is null) continue;
            if (item.Number != owner || reader.DictionaryEntry(actions, "K") is not { } action ||
                ReadName(action,"S") != "JavaScript" || RawEntry(action,"Next") is not null || RawEntry(action,"JS") is not { } js)
                return (null,true);
            var (number, generation) = PdfDictionaryText.ReadReference(js,0);
            string script = number > 0 ? reader.ReadShortTextStream(number,generation,8192) ?? TextValue(js,reader) : TextValue(js,reader);
            if (script.Length > 8192) return (null,true);
            try
            {
                var match = CopyChoiceScript().Match(script);
                if (!match.Success) return (null,true);
                var name = DecodeFieldName(match.Groups["target"].Value);
                if (string.IsNullOrEmpty(name)) return (null,true);
                rule = new(name,match.Groups["mode"].Value == "changeEx");
            }
            catch (JsonException) { return (null,true); }
            catch (RegexMatchTimeoutException) { return (null,true); }
        }
        return (rule,false);
    }

    public static IEnumerable<IGrouping<string,PdfFormField>> ChoiceCopyTargets(IEnumerable<PdfFormField> fields) =>
        fields.GroupBy(f => f.Name,StringComparer.Ordinal).Where(group =>
            group.All(f => f.Kind == PdfFormFieldKind.TextField && !f.IsPassword && f.CanFill && f.CanChangeWidget && !f.HasGeneratedName) &&
            (group.Count() == 1 || group.First().ParentFieldObjectNumber > 0 &&
             group.All(f => f.ParentFieldObjectNumber == group.First().ParentFieldObjectNumber)) &&
            ChoiceScript(new ChoiceCopyRule(group.Key,true)).Length <= 8192);
}
