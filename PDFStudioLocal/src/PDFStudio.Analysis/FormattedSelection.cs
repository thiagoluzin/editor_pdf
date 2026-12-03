using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Analysis;

public sealed record FormattedSelection(string Text, string Html)
{
    public static FormattedSelection Read(string path, IReadOnlyDictionary<int, HashSet<PdfRect>>? selection, CancellationToken token,
        IReadOnlyDictionary<(int Page,PdfRect Bounds),WordSlice>? slices = null, string? cursorText = null)
    {
        using var source = new PdfPigTextExtractor(path, null, readStyles: true);
        var plain = new StringBuilder();
        var html = new StringBuilder();
        var pages = selection?.Keys.Order().ToArray() ?? Enumerable.Range(0, source.PageCount).ToArray();
        foreach (int page in pages)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)page >= source.PageCount) continue;
            var words = source.Extract(page, out _).Words;
            if (selection is not null) words = words.Where(w => selection[page].Contains(w.Bounds)).ToArray();
            if (slices is not null)
            {
                if (words.GroupBy(w => w.Bounds).Any(g => slices.ContainsKey((page,g.Key)) && g.Count() > 1))
                    throw new InvalidOperationException("Há palavras sobrepostas nessa posição. Selecione uma palavra inteira para copiar com formatação.");
                words = words.Select(w => slices.TryGetValue((page,w.Bounds),out var part) ? w.Slice(part) : w).ToArray();
            }
            words = SelectionReplacement.Apply(words);
            if (words.Count == 0) continue;
            if (plain.Length > 0) { plain.AppendLine().AppendLine(); html.Append("<br style=\"page-break-before:always\">"); }
            double left = words.Min(w => w.Bounds.Left);
            double? previousBaseline = null;
            for (int start = 0; start < words.Count;)
            {
                int end = start + 1;
                while (end < words.Count && !SelectionResolver.IsNewLine(words[end - 1].Bounds, words[end].Bounds)) end++;
                var first = words[start].Bounds;
                var topGap = previousBaseline is { } prior ? Math.Max(0, prior - first.Top - first.Height) : 0;
                html.Append("<table cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse;margin-top:").Append(Pt(topGap))
                    .Append(";margin-left:").Append(Pt(first.Left - left)).Append("\"><tr>");
                if (previousBaseline.HasValue) plain.AppendLine();
                for (int word = start; word < end;)
                {
                    int next = word + 1;
                    while (next < end && words[next].Bounds.Left - words[next - 1].Bounds.Right <= Math.Max(9, words[next].Bounds.Height * 1.35)) next++;
                    html.Append("<td style=\"vertical-align:baseline;white-space:nowrap");
                    if (next < end) html.Append(";width:").Append(Pt(words[next].Bounds.Left - words[word].Bounds.Left));
                    html.Append("\">");
                    if (word != start) plain.Append('\t');
                    for (int i = word; i < next; i++)
                    {
                        if (i != word) { html.Append(' '); plain.Append(' '); }
                        plain.Append(words[i].Text);
                        foreach (var run in words[i].Runs ?? [])
                        {
                            var style = run.Style;
                            var face = style.Face.Length > 7 && style.Face[6] == '+' ? style.Face[7..] : style.Face;
                            face = string.Concat(face.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.'));
                            var color = style.Color;
                            html.Append("<span style=\"font-family:'").Append(face).Append("';font-size:").Append(Pt(style.Size))
                                .Append($";color:#{color.R:X2}{color.G:X2}{color.B:X2}");
                            if (style.Bold) html.Append(";font-weight:bold");
                            if (style.Italic) html.Append(";font-style:italic");
                            html.Append("\">").Append(HtmlEncoder.Default.Encode(run.Text)).Append("</span>");
                        }
                    }
                    html.Append("</td>");
                    word = next;
                }
                html.Append("</tr></table>");
                previousBaseline = first.Top;
                start = end;
            }
        }
        if (cursorText is not null)
        {
            static string Spaces(string value) => value.Length == 0 ? "" :
                "<span style=\"white-space:pre-wrap\">" + HtmlEncoder.Default.Encode(value) + "</span>";
            int start = cursorText.Length - cursorText.TrimStart().Length;
            int end = Math.Max(start,cursorText.TrimEnd().Length);
            html.Insert(0,Spaces(cursorText[..start])).Append(Spaces(cursorText[end..]));
            plain.Insert(0,cursorText[..start]).Append(cursorText[end..]);
        }
        return new(plain.ToString(), html.ToString());
    }

    private static string Pt(double value) => Math.Max(0, value).ToString("0.###", CultureInfo.InvariantCulture) + "pt";

    public string WindowsHtml()
    {
        const string prefix = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        static string Header(int start, int end, int fragment, int finish) => FormattableString.Invariant(
            $"Version:1.0\r\nStartHTML:{start:D10}\r\nEndHTML:{end:D10}\r\nStartFragment:{fragment:D10}\r\nEndFragment:{finish:D10}\r\n");
        int start = Header(0, 0, 0, 0).Length;
        int fragment = start + prefix.Length;
        int finish = checked(fragment + Encoding.UTF8.GetByteCount(Html));
        return Header(start, checked(finish + suffix.Length), fragment, finish) + prefix + Html + suffix;
    }
}
