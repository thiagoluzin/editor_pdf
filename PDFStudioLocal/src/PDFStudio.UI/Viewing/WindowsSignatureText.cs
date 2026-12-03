using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using SkiaSharp;

namespace PDFStudio.UI.Viewing;

public static class WindowsSignatureText
{
    public static void Draw(SKCanvas canvas, SKRect area, string text, SKColor color)
    {
        var typeface = new Typeface("Arial");
        bool rtl = WindowsTextShaper.IsRightToLeft(text);
        var formatted = new FormattedText(text.ReplaceLineEndings("\n"), CultureInfo.CurrentCulture,
            rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, typeface, 11, Brushes.Black, 1)
        {
            MaxTextWidth = area.Width,
            TextAlignment = System.Windows.TextAlignment.Left
        };
        double size = 11;
        for (int i = 0; i < 8 && formatted.Height > area.Height; i++)
        {
            size *= Math.Sqrt(area.Height / formatted.Height) * .98;
            formatted.SetFontSize(size);
        }
        var drawing = new DrawingGroup();
        using (var context = drawing.Open()) context.DrawText(formatted, new Point());
        using var paint = new SKPaint { IsAntialias = true, Color = color };
        float correction = (float)Math.Min(1, area.Height / formatted.Height);
        canvas.Save();
        try
        {
            canvas.ClipRect(area);
            canvas.Translate(area.Left, area.MidY - (float)formatted.Height * correction / 2);
            canvas.Scale(correction);
            foreach (var run in WindowsTextShaper.GlyphRuns(drawing))
                DrawRun(canvas, run, paint);
        }
        finally { canvas.Restore(); }
    }

    private static void DrawRun(SKCanvas canvas, GlyphRun run, SKPaint paint)
    {
        string text = string.Concat(run.Characters);
        var glyphs = WindowsTextShaper.PositionGlyphs(run, text).ToArray();
        if (glyphs.Length == 0) return;
        var type = run.GlyphTypeface;
        var family = type.Win32FamilyNames.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out var english)
            ? english : type.Win32FamilyNames.Values.First();
        using var face = SKTypeface.FromFamilyName(family, (SKFontStyleWeight)type.Weight.ToOpenTypeWeight(),
            (SKFontStyleWidth)type.Stretch.ToOpenTypeStretch(), type.Style == FontStyles.Normal ? SKFontStyleSlant.Upright : SKFontStyleSlant.Italic);
        using var font = new SKFont(face, (float)run.FontRenderingEmSize);
        using var builder = new SKTextBlobBuilder();
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var buffer = builder.AllocatePositionedTextRun(font, glyphs.Length, utf8.Length);
        var ids = new ushort[glyphs.Length];
        var offsets = new uint[glyphs.Length];
        var points = new SKPoint[glyphs.Length];
        uint cluster = 0, next = 0;
        bool rtl = (run.BidiLevel & 1) != 0;
        for (int i = 0; i < glyphs.Length; i++)
        {
            var glyph = glyphs[i];
            if (glyph.ClusterText.Length != 0)
            {
                cluster = next;
                next += (uint)Encoding.UTF8.GetByteCount(glyph.ClusterText);
            }
            int slot = rtl ? glyphs.Length - 1 - i : i;
            ids[slot] = glyph.GlyphId;
            offsets[slot] = cluster;
            points[slot] = new((float)glyph.X, (float)(run.BaselineOrigin.Y - glyph.Y));
        }
        buffer.SetGlyphs(ids);
        buffer.SetPositions(points);
        buffer.SetText(utf8);
        buffer.SetClusters(offsets);
        using var blob = builder.Build();
        canvas.DrawText(blob, 0, 0, paint);
    }
}
