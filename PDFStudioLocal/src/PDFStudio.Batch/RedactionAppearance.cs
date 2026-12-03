using SkiaSharp;

namespace PDFStudio.Core.Redaction;

public sealed record RedactionAppearance(SKColor Fill, string Caption = "", bool Repeat = false)
{
    public static RedactionAppearance Default { get; } = new(SKColors.Black);

    public void Paint(SKCanvas canvas, SKRect bounds, float pixelsPerPoint)
    {
        using var paint = new SKPaint { Color = Fill.WithAlpha(255), BlendMode = SKBlendMode.Src };
        canvas.DrawRect(bounds, paint);
        if (string.IsNullOrWhiteSpace(Caption) || bounds.Width < 2 || bounds.Height < 2) return;
        using var type = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold);
        using var font = new SKFont(type, Math.Min(11 * pixelsPerPoint, bounds.Height * .86f));
        var label = Caption.Trim();
        float width = font.MeasureText(label);
        if (width <= 0) return;
        if (width > bounds.Width * .94f) font.Size *= bounds.Width * .94f / width;
        width = font.MeasureText(label);
        var metrics = font.Metrics;
        float offset = -(metrics.Descent + metrics.Ascent) / 2;
        paint.Color = Fill.Red * .299 + Fill.Green * .587 + Fill.Blue * .114 > 145 ? SKColors.Black : SKColors.White;
        paint.IsAntialias = true;
        paint.BlendMode = SKBlendMode.SrcOver;
        using var clip = new SKAutoCanvasRestore(canvas);
        canvas.ClipRect(bounds);
        int rows = Repeat ? Math.Clamp((int)(bounds.Height / Math.Max(1, font.Size * 2)), 1, 64) : 1;
        int cols = Repeat ? Math.Clamp((int)(bounds.Width / Math.Max(1, width + font.Size)), 1, 64) : 1;
        for (var row = 0; row < rows; row++)
        for (var col = 0; col < cols; col++)
            canvas.DrawText(label, bounds.Left + bounds.Width * (col + .5f) / cols,
                bounds.Top + bounds.Height * (row + .5f) / rows + offset, SKTextAlign.Center, font, paint);
    }
}
