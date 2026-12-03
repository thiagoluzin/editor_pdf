using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using PDFStudio.Core.Editing;
using Alignment = PDFStudio.DocumentModel.TextAlignment;

namespace PDFStudio.UI.Viewing;

internal sealed class WindowsTextShaper : IComplexTextLayout
{
    public IReadOnlyList<TextInsertionLine> Shape(TextInsertionRequest request, string fontPath)
    {
        if (!(request.BoxWidthPt > 0 && request.FontSizePt > 0))
            throw new InvalidDataException("A caixa e o tamanho da fonte precisam ser maiores que zero.");
        var uri = new Uri(Path.GetFullPath(fontPath));
        var font = new GlyphTypeface(uri);
        var directory = new Uri(uri, ".");
        string familyName = font.FamilyNames.Values.First();
        var family = new FontFamily(directory, "./" + Uri.EscapeDataString(Path.GetFileName(fontPath)) + "#" + familyName);
        var typeface = new Typeface(family, font.Style, font.Weight, font.Stretch);
        var lines = new List<TextInsertionLine>();
        foreach (string paragraph in request.Text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (paragraph.Length == 0)
            {
                lines.Add(new("", [], 0, 0, 0) { Glyphs = [] });
                continue;
            }
            bool rtl = IsRightToLeft(paragraph);
            var format = new FormattedText(paragraph, CultureInfo.CurrentCulture,
                rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, typeface, request.FontSizePt,
                Brushes.Black, 1)
            {
                MaxTextWidth = request.BoxWidthPt,
                TextAlignment = request.Alignment switch
                {
                    Alignment.Center => TextAlignment.Center,
                    Alignment.Justified => TextAlignment.Justify,
                    Alignment.Right => rtl ? TextAlignment.Left : TextAlignment.Right,
                    _ => rtl ? TextAlignment.Right : TextAlignment.Left
                }
            };
            var drawing = new DrawingGroup();
            using (var context = drawing.Open()) context.DrawText(format, new Point());
            var recovered = new StringBuilder();
            foreach (var row in GlyphRuns(drawing).GroupBy(r => r.BaselineOrigin.Y))
            {
                var glyphs = new List<PositionedGlyph>();
                var text = new StringBuilder();
                double left = double.PositiveInfinity, right = double.NegativeInfinity;
                foreach (var run in row)
                {
                    if (!string.Equals(run.GlyphTypeface.FontUri.LocalPath, uri.LocalPath,
                            StringComparison.OrdinalIgnoreCase) || run.GlyphIndices.Contains((ushort)0))
                        throw new InvalidDataException("A fonte escolhida não contém todos os glifos usados nesta linha.");
                    string chars = string.Concat(run.Characters);
                    text.Append(chars);
                    double origin = run.BaselineOrigin.X;
                    bool backwards = (run.BidiLevel & 1) != 0;
                    glyphs.AddRange(PositionGlyphs(run, chars));
                    double advance = run.AdvanceWidths.Sum();
                    double end = backwards ? origin - advance : origin + advance;
                    left = Math.Min(left, Math.Min(origin, end));
                    right = Math.Max(right, Math.Max(origin, end));
                }
                string logical = text.ToString();
                recovered.Append(logical);
                lines.Add(new(logical, [], right - left, left, 0) { Glyphs = glyphs });
            }
            if (recovered.ToString() != paragraph)
                throw new InvalidDataException("O compositor não devolveu todos os caracteres digitados.");
        }
        return lines;
    }

    internal static IEnumerable<PositionedGlyph> PositionGlyphs(GlyphRun run, string chars)
    {
        double origin = run.BaselineOrigin.X;
        bool backwards = (run.BidiLevel & 1) != 0;
        double advance = 0;
        int character = 0;
        for (int i = 0; i < run.GlyphIndices.Count; i++)
        {
            ushort id = run.GlyphIndices[i];
            var offset = run.GlyphOffsets is { Count: > 0 } offsets ? offsets[i] : new Point();
            double x = backwards
                ? origin - advance - run.GlyphTypeface.AdvanceWidths[id] * run.FontRenderingEmSize - offset.X
                : origin + advance + offset.X;
            int start = character;
            while (character < chars.Length && (run.ClusterMap is { Count: > 0 } map
                       ? map[character] : character) == i) character++;
            yield return new(id, chars[start..character], x, offset.Y);
            advance += run.AdvanceWidths[i];
        }
    }

    internal static IEnumerable<GlyphRun> GlyphRuns(Drawing drawing)
    {
        if (drawing is GlyphRunDrawing item) yield return item.GlyphRun;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
                foreach (var run in GlyphRuns(child)) yield return run;
    }

    internal static bool IsRightToLeft(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value is 0x200f or 0x061c) return true;
            if (rune.Value == 0x200e) return false;
            if (Rune.IsLetter(rune))
                return rune.Value is >= 0x0590 and <= 0x08ff or >= 0xfb1d and <= 0xfdff
                    or >= 0xfe70 and <= 0xfefc or >= 0x1e900 and <= 0x1e95f;
        }
        return false;
    }
}
