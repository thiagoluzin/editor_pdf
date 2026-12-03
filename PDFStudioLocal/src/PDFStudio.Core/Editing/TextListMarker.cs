using System.Globalization;
using System.Text.RegularExpressions;

namespace PDFStudio.Core.Editing;

public static partial class TextListMarker
{
    [GeneratedRegex(@"^([ \t]*)(?:([•◦▪])|([0-9]{1,8})[.)])[ \t]+", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static (int Start, int Length, string Next) Read(string text)
    {
        var prefix = Pattern().Match(text);
        if (!prefix.Success) return (text.Length - text.TrimStart(' ', '\t').Length, 0, "");
        var indent = prefix.Groups[1].Length;
        string next = prefix.Groups[2].Success ? prefix.Groups[2].Value + " " :
            (int.Parse(prefix.Groups[3].Value, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture) + ". ";
        return (indent, prefix.Length - indent, next);
    }
}
