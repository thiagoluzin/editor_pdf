namespace PDFStudio.DocumentModel;

/// <summary>Geometry and ink in source-image pixels. The PDF text operator holds the line's text.</summary>
public sealed record ScannedLineAppearance(
    int PixelWidth, int PixelHeight, double X, double Y, double Width, double Height,
    OcrQuad Quad, double Baseline, double Angle, double FontSize, string? Family,
    ModelColor Ink, ModelColor Background, double Confidence, int Paragraph, int Line)
{
    public static ScannedLineAppearance From(OCRObject o, int width, int height) => new(
        width, height, o.X, o.Y, o.Width, o.Height, o.Quad, o.Baseline, o.Angle,
        o.FontSizeEstimate, o.FontEstimate, o.Color, o.BackgroundColor, o.Confidence, o.Paragraph, o.Line);

    public bool Fits(int width, int height)
    {
        var b = Quad.Bounds;
        return width == PixelWidth && height == PixelHeight && width > 0 && height > 0 &&
            Width > 0 && Height > 0 && X >= -1 && Y >= -1 && X + Width <= width + 1 && Y + Height <= height + 1 &&
            (Quad == OcrQuad.Empty || b.X >= -1 && b.Y >= -1 && b.X + b.Width <= width + 1 && b.Y + b.Height <= height + 1) &&
            Baseline >= -1 && Baseline <= height + 1 && FontSize > 0 && FontSize <= Math.Max(width, height) &&
            double.IsFinite(Angle) && Confidence is >= 0 and <= 1;
    }

    public OCRObject Restore(int page, int index, string text) => new()
    {
        Id = $"p{page}/o{index}", PageIndex = page, Text = text, X = X, Y = Y, Width = Width, Height = Height,
        Quad = Quad, Baseline = Baseline, Angle = Angle, FontSizeEstimate = FontSize, FontEstimate = Family,
        Color = Ink, BackgroundColor = Background, Confidence = Confidence, Paragraph = Paragraph, Line = Line
    };
}
