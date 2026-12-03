using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Forms;

public static partial class AcroFormEngine
{
    [GeneratedRegex("""^\s*AFDate_(?:Format|Keystroke)(?:Ex\s*\(\s*(?<quote>["'])(?<pattern>[dmyhHMst:/., -]{1,64})\k<quote>|\s*\(\s*(?<index>[0-9]{1,2}))\s*\)\s*;?\s*$""", RegexOptions.CultureInvariant)]
    private static partial Regex DateFormatCall();

    private static readonly string[] DateFormats = ["m/d", "m/d/yy", "mm/dd/yy", "mm/yy", "d-mmm",
        "d-mmm-yy", "dd-mmm-yy", "yy-mm-dd", "mmm-yy", "mmmm-yy", "mmm d, yyyy", "mmmm d, yyyy",
        "m/d/yy h:MM tt", "m/d/yy HH:MM"];

    private static string? ReadDatePattern(List<(int Number, string Dict)> chain, PdfTextObjectReader reader)
    {
        foreach (var (_, dict) in chain)
        {
            if (reader.DictionaryEntry(dict, "AA") is not { } actions) continue;
            foreach (string key in new[] { "F", "K" })
            {
                if (reader.DictionaryEntry(actions, key) is not { } action || ReadName(action, "S") != "JavaScript" ||
                    RawEntry(action, "JS") is not { } js) continue;
                var (number, generation) = PdfDictionaryText.ReadReference(js, 0);
                string script = number > 0 ? reader.ReadShortTextStream(number, generation, 1024) ?? TextValue(js, reader) : TextValue(js, reader);
                if (script.Length is 0 or > 256) continue;
                var match = DateFormatCall().Match(script);
                if (!match.Success) continue;
                var pattern = match.Groups["pattern"].Value;
                if (pattern.Length == 0 && int.TryParse(match.Groups["index"].Value, out int index) && index < DateFormats.Length)
                    pattern = DateFormats[index];
                if (!pattern.Contains('m') && !pattern.Contains('d') && !pattern.Contains('y')) continue;
                // Acrobat uses m for month and M for minute. Escape separators to keep the author's literals.
                var translated = string.Concat(pattern.Select(c => c switch { 'm' => "M", 'M' => "m", '/' => "\\/", ':' => "\\:", _ => c.ToString() }));
                return translated.Length == 1 ? "%" + translated : translated;
            }
        }
        return null;
    }
}
