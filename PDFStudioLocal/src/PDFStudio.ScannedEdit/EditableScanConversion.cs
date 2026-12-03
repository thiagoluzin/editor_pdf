using OpenCvSharp;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using SkiaSharp;

namespace PDFStudio.ScannedEdit;

/// <summary>Builds visible PDF text and removes the corresponding ink from the source image.</summary>
public sealed record EditableScanConversion(ScannedEditPatch Background, IReadOnlyList<TextEditPlan> Text,
    IReadOnlyList<TextEditPlan> Figures)
{
    public static bool UsesPagePixelGrid(PageModel page, ImageObject image)
    {
        if (!(image.DisplayToPage ?? ModelMatrix.Identity).TryInvert(out var toDisplay)) return false;
        var m = image.Ctm.Multiply(toDisplay);
        double dx = .5 * page.WidthPt / image.WidthInSamples, dy = .5 * page.HeightPt / image.HeightInSamples;
        return Math.Abs(m.A - page.WidthPt) <= dx && Math.Abs(m.C) <= dx && Math.Abs(m.E) <= dx &&
            Math.Abs(m.B) <= dy && Math.Abs(m.D - page.HeightPt) <= dy && Math.Abs(m.F) <= dy;
    }

    public static OcrPage KeepSearchableWording(OcrPage detected, ImageObject image, PageModel page, SKBitmap pixels)
    {
        IReadOnlyList<TextObject> hidden = page.TextObjects;
        IReadOnlyList<ScannedLineAppearance?> styles = [];
        if (SavedScannedPage.HasOwnedLayer(page))
        {
            string stream = page.ContentStreamIds.Last(page.ScannedTextStreams.ContainsKey);
            hidden = hidden.Where(t => t.SourceStreamId == stream).OrderBy(t => t.OperatorRange.Start).ToArray();
            styles = page.ScannedTextStreams[stream];
        }
        if (hidden.Count == 0) return detected;
        if (!image.Ctm.TryInvert(out var toImage)) throw new InvalidOperationException("Transformação da imagem inválida.");
        var displayToImage = (image.DisplayToPage ?? ModelMatrix.Identity).Multiply(toImage);
        var spans = new Dictionary<OCRObject, List<(double Start, double End, string Text)>>();
        var appearanceByLine = new Dictionary<OCRObject, ScannedLineAppearance>();
        for (int i = 0; i < hidden.Count; i++)
        {
            var run = hidden[i];
            if (string.IsNullOrWhiteSpace(run.OriginalText)) continue;
            if (run.TextRenderMode != TextRenderMode.Invisible)
                throw new InvalidOperationException("O texto desta página também recorta a imagem.");
            var quad = run.Quad;
            var points = new[] { quad.P0, quad.P1, quad.P2, quad.P3 }.Select(p =>
            {
                var (x, y) = displayToImage.Transform(p.X, p.Y);
                return new OcrPoint(x * detected.BitmapWidth, (1 - y) * detected.BitmapHeight);
            }).ToArray();
            double cx = points.Average(p => p.X), cy = points.Average(p => p.Y);
            var matches = detected.Objects.Where(o => cx >= o.X - 2 && cx <= o.X + o.Width + 2 &&
                Math.Abs(cy - o.Y - o.Height / 2) <= .8 * o.Height + 2).Take(2).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("Não foi possível associar todo o texto pesquisável à imagem. A página foi preservada.");
            var line = matches[0];
            if (styles.Count == hidden.Count && styles[i] is { } style) appearanceByLine.TryAdd(line, style);
            double angle = Math.Atan2(line.Quad.TopRight.Y - line.Quad.TopLeft.Y, line.Quad.TopRight.X - line.Quad.TopLeft.X);
            double Along(OcrPoint p) => p.X * Math.Cos(angle) + p.Y * Math.Sin(angle);
            if (!spans.TryGetValue(line, out var parts)) spans.Add(line, parts = []);
            parts.Add((points.Min(Along), points.Max(Along), run.OriginalText));
        }
        var restored = detected.Objects.Select((line, index) =>
        {
            if (!spans.TryGetValue(line, out var parts)) return line;
            var ordered = parts.OrderBy(p => p.Start).ToArray();
            double angle = Math.Atan2(line.Quad.TopRight.Y - line.Quad.TopLeft.Y, line.Quad.TopRight.X - line.Quad.TopLeft.X);
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            double Along(OcrPoint p) => p.X * cos + p.Y * sin;
            double margin = Math.Max(3, line.FontSizeEstimate * .65);
            bool incomplete = ordered[0].Start - Along(line.Quad.TopLeft) > margin ||
                Along(line.Quad.TopRight) - ordered[^1].End > margin ||
                ordered.Zip(ordered.Skip(1)).Any(pair => pair.Second.Start - pair.First.End > margin);
            string wording = incomplete ? RestorePartialLine(line, ordered, pixels, cos, sin) : JoinRuns(ordered, line.FontSizeEstimate);
            var appearance = ScannedLineAppearance.From(line, detected.BitmapWidth, detected.BitmapHeight);
            if (appearanceByLine.TryGetValue(line, out var saved)) appearance = appearance with { Family = saved.Family, Ink = saved.Ink };
            return appearance.Restore(detected.PageIndex, index, wording);
        }).ToArray();
        return new OcrPage { PageIndex = detected.PageIndex, BitmapWidth = detected.BitmapWidth,
            BitmapHeight = detected.BitmapHeight, Objects = restored, MeanConfidence = detected.MeanConfidence };
    }

    private static string JoinRuns((double Start, double End, string Text)[] ordered, double fontSize)
    {
        var text = new System.Text.StringBuilder();
        double end = 0;
        foreach (var part in ordered)
        {
            if (text.Length > 0 && !char.IsWhiteSpace(text[^1]) && !char.IsWhiteSpace(part.Text[0]) &&
                part.Start - end > fontSize * .14) text.Append(' ');
            text.Append(part.Text);
            end = part.End;
        }
        return text.ToString();
    }

    private static string RestorePartialLine(OCRObject line, (double Start, double End, string Text)[] runs,
        SKBitmap pixels, double cos, double sin)
    {
        // Some PDFs have searchable text for just one corrected word. Locate the remaining
        // words in the ink before replacing any text from the local recognizer.
        static InvalidOperationException Ambiguous() => new("Não foi possível localizar as palavras da camada parcial de OCR. A página foi preservada.");
        var words = line.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var ink = new SortedSet<int>();
        for (int y = Math.Max(0, (int)line.Y); y < Math.Min(pixels.Height, Math.Ceiling(line.Y + line.Height)); y++)
        for (int x = Math.Max(0, (int)line.X); x < Math.Min(pixels.Width, Math.Ceiling(line.X + line.Width)); x++)
        {
            var p = pixels.GetPixel(x, y);
            int Distance(ModelColor c) => (p.Red - c.R) * (p.Red - c.R) + (p.Green - c.G) * (p.Green - c.G) + (p.Blue - c.B) * (p.Blue - c.B);
            if (Distance(line.Color) < Distance(line.BackgroundColor)) ink.Add((int)Math.Round(x * cos + y * sin));
        }
        if (ink.Count == 0 || words.Length == 0) throw Ambiguous();
        var gaps = ink.Zip(ink.Skip(1)).Where(g => g.Second > g.First + 1)
            .OrderByDescending(g => g.Second - g.First).ToArray();
        if (gaps.Length < words.Length - 1 || words.Length > 1 && gaps.Length >= words.Length &&
            gaps[words.Length - 2].Second - gaps[words.Length - 2].First <= gaps[words.Length - 1].Second - gaps[words.Length - 1].First)
            throw Ambiguous();
        var breaks = gaps.Take(words.Length - 1).OrderBy(g => g.First).ToArray();
        var boxes = Enumerable.Range(0, words.Length).Select(i =>
            (Left: i == 0 ? ink.Min : breaks[i - 1].Second, Right: i == breaks.Length ? ink.Max : breaks[i].First)).ToArray();
        var centres = boxes.Select(b => (b.Left + b.Right) * .5).ToArray();
        double tolerance = Math.Max(2, line.FontSizeEstimate * .25);
        int next = 0;
        var result = new List<string>();
        foreach (var run in runs)
        {
            while (next < centres.Length && centres[next] < run.Start) result.Add(words[next++]);
            int first = next;
            while (next < centres.Length && centres[next] <= run.End) next++;
            if (first == next || run.Start > boxes[first].Left + tolerance || run.End < boxes[next - 1].Right - tolerance)
                throw Ambiguous();
            result.Add(run.Text.Trim());
        }
        result.AddRange(words.Skip(next));
        return string.Join(" ", result);
    }

    public static EditableScanConversion Create(SKBitmap pixels, ImageObject image, OcrPage ocr,
        ITextEngine engine, int sharedCount, CancellationToken cancel)
    {
        if (ocr.BitmapWidth != pixels.Width || ocr.BitmapHeight != pixels.Height || !ocr.HasText)
            throw new InvalidOperationException("O texto reconhecido precisa corresponder à imagem da página.");
        var ctm = image.Ctm;
        double width = Math.Sqrt(ctm.A * ctm.A + ctm.B * ctm.B);
        double height = Math.Sqrt(ctm.C * ctm.C + ctm.D * ctm.D);
        if (!ctm.TryInvert(out _) || width <= 0 || height <= 0)
            throw new InvalidOperationException("A imagem tem uma transformação inválida.");
        var imageToPage = ModelMatrix.Scaling(1 / width, 1 / height).Multiply(ctm);
        var sourceLines = ocr.Objects.Where(o => !string.IsNullOrWhiteSpace(o.Text)).ToArray();
        var positioned = SearchableTextLayerBuilder.FromOcr(ocr, width, height).Lines;
        var plans = new List<TextEditPlan>(sourceLines.Length);
        using var alpha = new Mat();
        if (image.HasTransparencyMask)
        {
            // ReadScanPixels supplies unpremultiplied BGRA at the native sampling resolution.
            using var rgba = Mat.FromPixelData(pixels.Height, pixels.Width, MatType.CV_8UC4, pixels.GetPixels(), pixels.RowBytes);
            Cv2.ExtractChannel(rgba, alpha, 3);
        }
        using var background = SkiaBitmapBridge.ToMat(pixels);
        for (int i = 0; i < sourceLines.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var source = sourceLines[i];
            var line = positioned[i];
            var style = ScannedTextStyle.FromOcr(source);
            string family = style.Family switch { "serif" => "Times New Roman", "monospace" => "Consolas", "sans-serif" => "Segoe UI", _ => style.Family };
            var face = WindowsFontCatalog.Find(family, style.Bold ? 700 : 400, false);
            var request = new TextInsertionRequest(ocr.PageIndex, 0, 0,
                Math.Max(line.Width * 2, line.FontSize * (line.Text.Length + 1) * 4),
                line.Text, family, line.FontSize, source.Color, FontFilePath: face?.GetEmbeddingPath());
            var plan = engine.PlanInsertion(request);
            if (!plan.CanApply || plan.Insertion is not { Lines.Count: 1 } block || block.Lines[0].WidthPt <= 0 || line.Width <= 0)
                throw new InvalidOperationException(plan.Warning ?? $"Não foi possível compor a linha «{line.Text}».");
            var transform = ModelMatrix.Scaling(line.Width / block.Lines[0].WidthPt, 1)
                .Multiply(ModelMatrix.Rotation(line.RotationRadians))
                .Multiply(ModelMatrix.Translation(line.X, line.BaselineY))
                .Multiply(imageToPage);
            plans.Add(plan with { Insertion = block with { LocalToPage = transform } });

            var polygon = ScannedEditPlanner.Polygon(source, pixels.Width, pixels.Height);
            var bounds = Cv2.BoundingRect(polygon);
            if (!alpha.Empty())
            {
                using var lineAlpha = new Mat(alpha, bounds.Intersect(new Rect(0, 0, pixels.Width, pixels.Height)));
                Cv2.MinMaxLoc(lineAlpha, out double minAlpha, out _);
                if (minAlpha < 255)
                    throw new InvalidOperationException("O texto está sobre uma área transparente. A página foi preservada.");
            }
            int pad = Math.Max(12, (int)Math.Ceiling(source.FontSizeEstimate));
            int left = Math.Max(0, bounds.Left - pad), top = Math.Max(0, bounds.Top - pad);
            int right = Math.Min(pixels.Width, bounds.Right + pad), bottom = Math.Min(pixels.Height, bounds.Bottom + pad);
            using var crop = new Mat(background, new Rect(left, top, right - left, bottom - top));
            var local = polygon.Select(p => new Point(p.X - left, p.Y - top)).ToArray();
            using var mask = TextMaskBuilder.Build(crop, [local], ct: cancel);
            var (filled, _) = BackgroundReconstructor.Reconstruct(crop, mask, ct: cancel);
            using (filled) filled.CopyTo(crop, mask);
        }
        if (plans.Count == 0) throw new InvalidOperationException("Nenhuma linha de texto foi reconhecida.");
        var figures = ExtractFigures(background, alpha, image, sourceLines, cancel);
        var patch = new ScannedEditPatch(ocr.PageIndex, [new(image, EncodePixels(background, alpha))], [],
            sharedCount, IsolateImage: sharedCount > 1);
        return new(patch, plans, figures);
    }

    private static ImageXObjectStream EncodePixels(Mat bgr, Mat alpha)
    {
        using var bitmap = SkiaBitmapBridge.ToBitmap(bgr);
        if (alpha.Empty()) return ScannedEditWriter.Stream(bitmap);
        using var bgra = Mat.FromPixelData(bitmap.Height, bitmap.Width, MatType.CV_8UC4, bitmap.GetPixels(), bitmap.RowBytes);
        Cv2.InsertChannel(alpha, bgra, 3);
        return ImageStreamBuilder.ConvertBgra(bitmap.GetPixelSpan().ToArray(), bitmap.Width, bitmap.Height, PdfDeviceColorSpace.DeviceRGB);
    }

    private static List<TextEditPlan> ExtractFigures(Mat page, Mat alpha, ImageObject image, OCRObject[] text, CancellationToken cancel)
    {
        var plans = new List<TextEditPlan>();
        int w = page.Width, h = page.Height;
        var corners = new[] { page.At<Vec3b>(0, 0), page.At<Vec3b>(0, w - 1),
            page.At<Vec3b>(h - 1, 0), page.At<Vec3b>(h - 1, w - 1) };
        var paper = corners.GroupBy(c => c).MaxBy(g => g.Count())!;
        if (paper.Count() < 3) return plans;
        var color = paper.Key;
        var fill = new Scalar(color.Item0, color.Item1, color.Item2);
        using var foreground = new Mat();
        var lower = new Scalar(color.Item0 - 12, color.Item1 - 12, color.Item2 - 12);
        var upper = new Scalar(color.Item0 + 12, color.Item1 + 12, color.Item2 + 12);
        Cv2.InRange(page, lower, upper, foreground);
        Cv2.BitwiseNot(foreground, foreground);
        using var grouped = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
        Cv2.MorphologyEx(foreground, grouped, MorphTypes.Close, kernel);
        Cv2.FindContours(grouped, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var regions = new List<Rect>();
        foreach (var contour in contours)
        {
            cancel.ThrowIfCancellationRequested();
            var b = Cv2.BoundingRect(contour);
            if (b.Width < 24 || b.Height < 24 || b.Left < 3 || b.Top < 3 || b.Right > w - 3 || b.Bottom > h - 3) continue;
            var r = new Rect(b.X - 3, b.Y - 3, b.Width + 6, b.Height + 6);
            if (text.Any(t => t.X < r.Right && t.X + t.Width > r.Left && t.Y < r.Bottom && t.Y + t.Height > r.Top)) continue;
            using var density = new Mat(foreground, b);
            if (Cv2.CountNonZero(density) < .25 * b.Width * b.Height) continue;
            using var neighborhood = new Mat(foreground, r);
            if (Cv2.CountNonZero(neighborhood) != Cv2.CountNonZero(density)) continue;
            regions.Add(r);
        }
        foreach (var r in regions)
        {
            cancel.ThrowIfCancellationRequested();
            if (regions.Any(other => other != r && other.IntersectsWith(r))) continue;
            using var crop = new Mat(page, r);
            using var cropAlpha = alpha.Empty() ? new Mat() : new Mat(alpha, r);
            if (!cropAlpha.Empty())
            {
                using var edge = new Mat(cropAlpha.Size(), MatType.CV_8UC1, Scalar.All(0));
                Cv2.Rectangle(edge, new Rect(0, 0, r.Width, r.Height), Scalar.All(255));
                Cv2.MinMaxLoc(cropAlpha, out double edgeAlpha, out _, out _, out _, edge);
                if (edgeAlpha < 255) continue;
            }
            var relative = ModelMatrix.FromBounds(new ModelBounds((double)r.X / w, 1d - (double)r.Bottom / h,
                (double)r.Width / w, (double)r.Height / h));
            plans.Add(EditPlanBuilder.PlaceImage(image.PageIndex, $"{image.Id}/figure{plans.Count}",
                EncodePixels(crop, cropAlpha), relative.Multiply(image.Ctm)));
            crop.SetTo(fill);
            if (!cropAlpha.Empty()) cropAlpha.SetTo(Scalar.All(255));
        }
        return plans;
    }
}
