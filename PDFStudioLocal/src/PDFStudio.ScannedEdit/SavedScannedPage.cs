using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.ScannedEdit;

public static class SavedScannedPage
{
    public static bool HasOwnedLayer(PageModel page) => page.ScannedTextStreams.Count > 0 &&
        page.TextObjects.Count > 0 && page.TextObjects.All(t => t.IsInvisible && page.ScannedTextStreams.ContainsKey(t.SourceStreamId));

    /// <summary>Restore the saved wording from the actual PDF text operators. Older layers need OCR only for appearance.</summary>
    public static PageOcrOutcome? Restore(PageModel page, PageClassification classification, OcrPage? detected = null)
    {
        if (!HasOwnedLayer(page)) return null;
        var raster = OcrRasterPlan.Escolher(page, page.ImageObjects);
        if (!raster.BateComAGrade) return null;
        int width = raster.LarguraEsperada, height = raster.AlturaEsperada;
        // Older releases appended a full page on every OCR pass. The last active stream
        // contains the most recent corrections. Saving replaces all the preceding layers.
        var stream = page.ContentStreamIds.LastOrDefault(page.ScannedTextStreams.ContainsKey);
        if (stream == null) return null;
        var stored = page.ScannedTextStreams[stream];
        var texts = page.TextObjects.Where(t => t.SourceStreamId == stream).OrderBy(t => t.OperatorRange.Start).ToArray();
        if (texts.Length == 0) return null;
        var savedGeometry = stored.Count == texts.Length;
        if (!savedGeometry && detected == null) return null;
        var candidates = detected?.Objects.Select(o => ScannedLineAppearance.From(o, width, height)).ToList();
        var lines = new List<OCRObject>(texts.Length);
        for (int i = 0; i < texts.Length; i++)
        {
            var text = texts[i];
            var box = text.BoundingBox;
            double cx = box.CenterX * width / page.WidthPt, cy = (page.HeightPt - box.CenterY) * height / page.HeightPt;
            bool Matches(ScannedLineAppearance a) => a.Fits(width, height) &&
                Math.Abs(cx - a.X - a.Width / 2) <= a.Width / 2 + 2 &&
                Math.Abs(cy - a.Y - a.Height / 2) <= a.Height * .8 + 2;
            var appearance = savedGeometry ? stored[i] : null;
            if (appearance == null || !Matches(appearance))
            {
                if (candidates == null) return null;
                var matching = candidates.Where(Matches).Take(2).ToList();
                if (matching.Count != 1) return null;
                appearance = matching[0];
                candidates.Remove(appearance);
            }
            if (string.IsNullOrWhiteSpace(text.OriginalText)) return null;
            lines.Add(appearance.Restore(page.PageIndex, i, text.OriginalText));
        }
        var ocr = new OcrPage { PageIndex = page.PageIndex, BitmapWidth = width, BitmapHeight = height,
            Objects = lines, MeanConfidence = lines.Average(o => o.Confidence) };
        var plan = ScannedEditPlanner.Plan(classification, ocr, page.ImageObjects, page.Rotation);
        return new(true, "Texto recuperado da camada pesquisável do PDF.", ocr, plan,
            SearchableTextLayerBuilder.FromOcr(ocr, page.WidthPt, page.HeightPt));
    }
}
