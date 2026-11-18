namespace PDFStudio.ScannedEdit;

/// <summary>
/// Mapeia pontos clicados na página exibida (coordenadas normalizadas <c>0..1</c>)
/// para a região editável correspondente do OCR (<see cref="ScannedEditRegion"/>).
/// </summary>
public static class ScannedRegionHitTester
{
    public static ScannedEditRegion? HitTestNormalized(
        ScannedPagePlan plan,
        int bitmapWidth,
        int bitmapHeight,
        double normalizedX,
        double normalizedY,
        int tolerancePx = 4)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!plan.SupportsRegionEditing || bitmapWidth <= 0 || bitmapHeight <= 0)
        {
            return null;
        }

        var px = Math.Clamp(normalizedX, 0.0, 1.0) * bitmapWidth;
        var py = Math.Clamp(normalizedY, 0.0, 1.0) * bitmapHeight;
        var pad = Math.Max(0, tolerancePx);

        ScannedEditRegion? best = null;
        var bestArea = double.MaxValue;

        foreach (var region in plan.Regions)
        {
            if (!region.IsEditable)
            {
                continue;
            }

            var b = region.Bounds;
            if (px >= b.X - pad && px <= b.X + b.Width + pad
                && py >= b.Y - pad && py <= b.Y + b.Height + pad)
            {
                var area = (double)b.Width * b.Height;
                if (area < bestArea)
                {
                    bestArea = area;
                    best = region;
                }
            }
        }

        return best;
    }
}
