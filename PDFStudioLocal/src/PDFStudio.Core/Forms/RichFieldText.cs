using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

public sealed record RichFieldRun(string Text, string Style);

public sealed record RichFieldStyle(string Family, bool Bold, bool Italic, double Size, ModelColor Color, bool Underline, int Alignment);

public static class RichFieldText
{
    private static readonly XNamespace Html = "http://www.w3.org/1999/xhtml";

    public static IReadOnlyList<RichFieldRun> Read(string? xml, string plain = "", string defaultStyle = "")
    {
        if (string.IsNullOrWhiteSpace(xml)) return [new(plain.ReplaceLineEndings("\n"), defaultStyle)];
        try
        {
            using var input = XmlReader.Create(new StringReader(xml), new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000 });
            var root = XElement.Load(input, LoadOptions.PreserveWhitespace);
            var runs = new List<RichFieldRun>();
            bool paragraph = false;
            void Visit(XElement element, string inherited, int depth)
            {
                if (depth > 96) throw new XmlException("Texto formatado muito aninhado.");
                string tag = element.Name.LocalName.ToLowerInvariant();
                if (tag is "script" or "style" or "head" or "img" or "object") return;
                var properties = Properties(inherited);
                if (tag is "b" or "strong") properties["font-weight"] = "bold";
                if (tag is "i" or "em") properties["font-style"] = "italic";
                if (tag == "u") properties["text-decoration"] = "underline";
                foreach (var pair in Properties((string?)element.Attribute("style"))) properties[pair.Key] = pair.Value;
                var style = Format(properties);
                if (tag == "br") { runs.Add(new("\n", style)); return; }
                if (tag == "p")
                {
                    if (paragraph) runs.Add(new("\n", style));
                    paragraph = true;
                }
                foreach (var node in element.Nodes())
                {
                    if (node is XElement child) Visit(child, style, depth + 1);
                    else if (node is XText text && !(tag is "body" or "html" && string.IsNullOrWhiteSpace(text.Value)
                        && (node.PreviousNode is XElement { Name.LocalName: "p" } || node.NextNode is XElement { Name.LocalName: "p" })))
                        runs.Add(new(text.Value.ReplaceLineEndings("\n"), style));
                }
            }
            Visit(root, defaultStyle, 0);
            return runs;
        }
        catch (XmlException) { return [new(plain.ReplaceLineEndings("\n"), defaultStyle)]; }
    }

    public static Dictionary<string, string> Properties(string? css)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (css ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = part.IndexOf(':');
            if (at <= 0) continue;
            string key = part[..at].Trim().ToLowerInvariant(), value = part[(at + 1)..].Trim();
            result[key] = value;
            if (key == "font")
            {
                var m = Regex.Match(value, @"^(?<prefix>.*?)\b(?<size>\d+(?:\.\d+)?(?:pt|px))(?:/[^\s]+)?\s+(?<family>.+)$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!m.Success) continue;
                var modifiers = m.Groups["prefix"].Value.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                result["font-size"] = m.Groups["size"].Value;
                result["font-family"] = m.Groups["family"].Value;
                result["font-weight"] = modifiers.FirstOrDefault(w => w == "bold" || int.TryParse(w, out _)) ?? "normal";
                result["font-style"] = modifiers.Any(w => w is "italic" or "oblique") ? "italic" : "normal";
            }
        }
        return result;
    }

    public static string Format(IReadOnlyDictionary<string, string> properties) =>
        string.Join(";", properties.Select(pair => pair.Key + ":" + pair.Value));

    public static RichFieldStyle ResolveStyle(string css, PdfFormField field)
    {
        var properties = Properties(css);
        static string? LocalFamily(string? value) => value?.Split(',').Select(s => s.Trim(' ', '\'', '"'))
            .FirstOrDefault(s => s.Length is > 0 and <= 128 && s.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.'));
        var family = LocalFamily(properties.GetValueOrDefault("font-family")) ?? LocalFamily(field.TextFont) ?? "Arial";
        family = family.ToLowerInvariant() switch { "sans-serif" => "Arial", "serif" => "Times New Roman", "monospace" => "Courier New", _ => family };
        var weight = properties.GetValueOrDefault("font-weight")?.ToLowerInvariant();
        bool bold = weight == null ? field.SourceFont?.IsBold == true : weight == "bold" || int.TryParse(weight, out var n) && n >= 600;
        bool italic = properties.GetValueOrDefault("font-style")?.ToLowerInvariant() is { } slant
            ? slant is "italic" or "oblique" : field.SourceFont?.IsItalic == true;
        var color = field.TextColor;
        if (properties.GetValueOrDefault("color") is { } ink)
        {
            if (ink.Length == 4 && ink[0] == '#') ink = $"#{ink[1]}{ink[1]}{ink[2]}{ink[2]}{ink[3]}{ink[3]}";
            if (ink.Length == 7 && ink[0] == '#' && int.TryParse(ink.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
                color = ModelColor.FromRgb((rgb >> 16) / 255d, ((rgb >> 8) & 255) / 255d, (rgb & 255) / 255d);
            else if (System.Drawing.Color.FromName(ink) is { IsKnownColor: true } named)
                color = ModelColor.FromRgb(named.R / 255d, named.G / 255d, named.B / 255d);
        }
        var size = PointSize(properties.GetValueOrDefault("font-size"), field.TextSize > 0 ? field.TextSize : 11);
        int alignment = properties.GetValueOrDefault("text-align")?.ToLowerInvariant() switch { "center" => 1, "right" => 2, "left" => 0, _ => field.TextAlignment };
        return new(family, bold, italic, size, color, properties.GetValueOrDefault("text-decoration")?.Contains("underline", StringComparison.OrdinalIgnoreCase) == true, alignment);
    }

    public static string Write(IEnumerable<RichFieldRun> runs)
    {
        var body = new XElement(Html + "body");
        var p = new XElement(Html + "p");
        body.Add(p);
        foreach (var run in Merge(runs))
        {
            var lines = run.Text.ReplaceLineEndings("\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) { p = new XElement(Html + "p"); body.Add(p); }
                if (lines[i].Length > 0)
                {
                    if (!p.HasElements && Properties(run.Style).GetValueOrDefault("text-align") is { } alignment)
                        p.SetAttributeValue("style", "text-align:" + alignment);
                    p.Add(new XElement(Html + "span", new XAttribute("style", run.Style), lines[i]));
                }
            }
        }
        return body.ToString(SaveOptions.DisableFormatting);
    }

    private static IEnumerable<RichFieldRun> Merge(IEnumerable<RichFieldRun> runs)
    {
        var text = new StringBuilder();
        string style = "";
        foreach (var run in runs)
        {
            if (run.Text.Length == 0) continue;
            if (text.Length > 0 && style != run.Style)
            {
                yield return new(text.ToString(), style);
                text.Clear();
            }
            style = run.Style;
            text.Append(run.Text);
        }
        if (text.Length > 0) yield return new(text.ToString(), style);
    }

    public static string ReplaceText(string? xml, string oldValue, string newValue, string defaultStyle)
    {
        var runs = Read(xml, oldValue, defaultStyle);
        string old = string.Concat(runs.Select(run => run.Text));
        string next = newValue.ReplaceLineEndings("\n");
        if (next == old && xml is not null) return xml;
        int left = 0, right = 0;
        while (left < Math.Min(old.Length, next.Length) && old[left] == next[left]) left++;
        while (right < Math.Min(old.Length, next.Length) - left && old[^(right + 1)] == next[^(right + 1)]) right++;
        if (left > 0 && char.IsHighSurrogate(next[left - 1])) left--;
        if (right > 0 && char.IsLowSurrogate(next[^right])) right--;
        var result = new List<RichFieldRun>();
        int pos = 0;
        string style = runs.FirstOrDefault()?.Style ?? defaultStyle;
        foreach (var run in runs)
        {
            int count = Math.Clamp(left - pos, 0, run.Text.Length);
            if (count > 0) result.Add(run with { Text = run.Text[..count] });
            if (pos <= left && (left < pos + run.Text.Length || left == old.Length)) style = run.Style;
            pos += run.Text.Length;
        }
        result.Add(new(next[left..(next.Length - right)], style));
        pos = 0;
        foreach (var run in runs)
        {
            int start = Math.Clamp(old.Length - right - pos, 0, run.Text.Length);
            if (start < run.Text.Length) result.Add(run with { Text = run.Text[start..] });
            pos += run.Text.Length;
        }
        return Write(result);
    }

    public static double PointSize(string? value, double fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        bool px = value.EndsWith("px", StringComparison.OrdinalIgnoreCase);
        var number = px || value.EndsWith("pt", StringComparison.OrdinalIgnoreCase) ? value[..^2] : value;
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) && n > 0
            ? Math.Clamp(n * (px ? .75 : 1), .5, 1000) : fallback;
    }
}
