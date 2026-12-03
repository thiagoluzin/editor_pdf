using PDFStudio.DocumentModel;

namespace PDFStudio.Rendering;

public static class WhiteMarginCrop
{
    public static ModelBounds? Measure(IPdfDocument document, int pageIndex, bool includeInvisibleAnnotations = true)
    {
        var size = document.GetPageSize(pageIndex);
        var scale = Math.Min(2, 3072 / Math.Max(size.Width, size.Height));
        using var bitmap = document.RenderPage(pageIndex, scale);
        int left = bitmap.Width, right = -1, top = bitmap.Height, bottom = -1;
        var pixels = bitmap.GetPixelSpan();
        for (int y = 0; y < bitmap.Height; y++)
        {
            int row = y * bitmap.RowBytes;
            for (int x = 0; x < bitmap.Width; x++)
            {
                int i = row + x * 4;
                if (pixels[i] == 255 && pixels[i + 1] == 255 && pixels[i + 2] == 255) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = y;
            }
        }
        var transform = document.DisplayToPage(pageIndex);
        var visible = transform.TransformBounds(new(0, 0, size.Width, size.Height));
        ModelBounds ink = ModelBounds.Empty;
        if (right >= left)
        {
            double sx = size.Width / bitmap.Width, sy = size.Height / bitmap.Height;
            ink = transform.TransformBounds(ModelBounds.FromEdges(left * sx, size.Height - (bottom + 1) * sy,
                (right + 1) * sx, size.Height - top * sy));
        }
        // An empty field or borderless link still needs its clickable footprint.
        if (includeInvisibleAnnotations)
            foreach (var box in document.GetAnnotationBounds(pageIndex))
                if (visible.IntersectsWith(box)) ink = ink.Union(box);
        if (ink.IsEmpty) return null;
        var crop = ModelBounds.FromEdges(Math.Max(visible.Left, ink.Left - 1), Math.Max(visible.Bottom, ink.Bottom - 1),
            Math.Min(visible.Right, ink.Right + 1), Math.Min(visible.Top, ink.Top + 1));
        return crop.Width >= visible.Width - 0.01 && crop.Height >= visible.Height - 0.01 ? null : crop;
    }
}
