using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

internal sealed record RichFormFace(string Family, bool Bold, bool Italic);

internal sealed class RichFormAppearance
{
    private sealed record Style(RichFormFace Face, double Size, ModelColor Color, bool Underline, int Alignment);
    private sealed record Piece(string Text, Style Style, double Width);
    private readonly PdfFormField _field;
    private readonly List<(string Text, Style Style)> _runs = [];
    private readonly Dictionary<RichFormFace, (string Alias, FormSourceFont Font)> _fonts = [];
    public string FontResources => string.Join(' ', _fonts.Values.Select(pair => $"/{pair.Alias} {pair.Font.Reference}"));

    public RichFormAppearance(PdfFormField field, Func<RichFormFace, string, FormSourceFont> resolve)
    {
        _field = field;
        foreach (var run in RichFieldText.Read(field.RichValue, field.Value, field.DefaultRichStyle))
        {
            var style = RichFieldText.ResolveStyle(run.Style, field);
            _runs.Add((run.Text.Replace('\t', ' '), new(new(style.Family, style.Bold, style.Italic), style.Size,
                style.Color, style.Underline, style.Alignment)));
        }
        foreach (var group in _runs.GroupBy(run => run.Style.Face))
        {
            string text = string.Concat(group.Select(r => r.Text)).Replace("\n", field.IsMultiline ? "" : " ");
            if (text.Length > 0)
                _fonts[group.Key] = ("R" + _fonts.Count, resolve(group.Key, string.IsNullOrWhiteSpace(text) ? text + "x" : text));
        }
    }

    public void Draw(StringBuilder pdf, double width, double height)
    {
        const double pad = 2;
        double space = Math.Max(1, width - 2 * pad);
        double top = height - pad;
        double used = 0;
        var line = new List<Piece>();
        static string N(double x) => x.ToString("0.####", CultureInfo.InvariantCulture);
        pdf.AppendLine($"{N(pad)} {N(pad)} {N(space)} {N(Math.Max(1,height - 2*pad))} re W n");
        void DrawLine(Style fallback)
        {
            var style = line.Count > 0 ? line[0].Style : fallback;
            double em = line.Count == 0 ? style.Size : line.Max(p => p.Style.Size);
            double y = _field.IsMultiline ? top - em * .86 : (height - em) / 2 + em * .19;
            double x = pad + Math.Max(0, space - used) * (style.Alignment == 2 ? 1 : style.Alignment == 1 ? .5 : 0);
            foreach (var piece in line)
            {
                var (alias, font) = _fonts[piece.Style.Face];
                var c = piece.Style.Color;
                var rgb = $"{N(c.R / 255d)} {N(c.G / 255d)} {N(c.B / 255d)}";
                pdf.AppendLine($"BT /{alias} {N(piece.Style.Size)} Tf {rgb} rg 1 0 0 1 {N(x)} {N(y)} Tm {font.Token(piece.Text)} Tj ET");
                if (piece.Style.Underline)
                    pdf.AppendLine($"{rgb} RG {N(piece.Style.Size / 16)} w {N(x)} {N(y-piece.Style.Size/9)} m {N(x+piece.Width)} {N(y-piece.Style.Size/9)} l S");
                x += piece.Width;
            }
            top -= em * 1.18;
            line.Clear();
            used = 0;
        }
        foreach (var (text, style) in _runs)
        {
            foreach (Match match in Regex.Matches(text, @"\n|[^\S\n]+|[^\s]+", RegexOptions.CultureInvariant))
            {
                if (top <= 0) return;
                string token = match.Value;
                if (token == "\n" && _field.IsMultiline) { DrawLine(style); continue; }
                if (!_fonts.TryGetValue(style.Face, out var face)) continue;
                if (token == "\n") token = " ";
                double advance = face.Font.Measure(token, style.Size);
                if (_field.IsMultiline && used > 0 && used + advance > space)
                {
                    DrawLine(style);
                    if (string.IsNullOrWhiteSpace(token)) continue;
                }
                if (_field.IsMultiline && advance > space && !string.IsNullOrWhiteSpace(token))
                {
                    var letters = StringInfo.GetTextElementEnumerator(token);
                    while (letters.MoveNext())
                    {
                        var character = letters.GetTextElement();
                        var w = face.Font.Measure(character, style.Size);
                        if (used > 0 && used + w > space) DrawLine(style);
                        if (top <= 0) return;
                        line.Add(new(character, style, w));
                        used += w;
                    }
                }
                else { line.Add(new(token, style, advance)); used += advance; }
            }
        }
        if (line.Count > 0) DrawLine(line[0].Style);
    }
}
