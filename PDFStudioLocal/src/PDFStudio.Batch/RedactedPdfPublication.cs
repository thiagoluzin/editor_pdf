using PDFStudio.Security;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Core.Redaction;

public static class RedactedPdfPublication
{
    public static void RequireSearchablePages(IReadOnlyList<PageModel> pages)
    {
        if (!pages.Any(p => p.HasText || p.InsertedTextObjects.Count != 0) ||
            pages.Any(p => p.AnalysisFailed || p.HasImages || (!p.HasText && p.VectorPaths.Count > 0) ||
            p.InsertedImageObjects.Count != 0 || p.HasAcroForm || p.FormFields.Count != 0 ||
            p.TextObjects.Any(t => t.IsInvisible || !t.IsReliable)))
            throw new NotSupportedException("A tarja automática exige texto nativo legível. Imagens, OCR e formulários precisam de revisão própria.");
    }

    // Start with an empty PDF: no source objects, attachments, metadata or earlier
    // revisions can be copied into the export, even if an input uses object streams.
    public static void Rewrite(string stagedPath, IReadOnlyList<string> removedTerms)
        => Rewrite(stagedPath, removedTerms, false);

    internal static void Rewrite(string stagedPath, IReadOnlyList<string> removedTerms, bool automatic)
    {
        var areas = new HashSet<Area>();
        var patterns = automatic ? PdfRedactionEngine.ResolvePatterns(RedactionPreset.AllSensitiveBrazil, null, false) : [];
        if (automatic)
        {
            foreach (var region in PdfTextRegionSearch.FindPattern(stagedPath, RedactionPreset.AllSensitiveBrazil, "", 0, false, default))
                areas.UnionWith(Area.FromMatch(region));
        }
        var expected = new List<(int Page, string Text, int Count)>();
        using (var pdfStream = File.OpenRead(stagedPath))
        using (var parsed = PdfDocument.Open(pdfStream, PdfReadOptions.Create()))
        {
            foreach (var page in parsed.GetPages())
            {
                var text = page.Text;
                if (removedTerms.Any(term => text.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"A página {page.Number} ainda contém texto marcado. A publicação foi interrompida.");
                if (!automatic) continue;
                var spaced = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page);
                foreach (var group in patterns.SelectMany(p => p.Matches(spaced).AsEnumerable())
                             .DistinctBy(m => (m.Index, m.Length)).GroupBy(m => m.Value))
                    expected.Add((page.Number - 1, group.Key, group.Count()));
            }
        }
        // Independent extraction can join adjacent text-show operators differently.
        // Account for every occurrence it identifies before publishing any pixels.
        if (expected.Count > 0)
            foreach (var region in PdfTextRegionSearch.LocateExpected(stagedPath, expected, default))
                areas.UnionWith(Area.FromMatch(region));

        var clean = stagedPath + "." + Guid.NewGuid().ToString("N") + ".pdf";
        try
        {
            RenderCopy(stagedPath, clean, areas.ToArray(), default);
            File.Move(clean, stagedPath, true);
        }
        finally
        {
            File.Delete(clean);
        }
    }
    public sealed record Area(int PageIndex, double Left, double Top, double Right, double Bottom)
    {
        public string? CodeCaption { get; init; }
        public RedactionAppearance WithCodes(RedactionAppearance appearance) =>
            CodeCaption is null ? appearance : appearance with { Caption = CodeCaption };
        public bool CoversPage => Left == 0 && Top == 0 && Right == 1 && Bottom == 1;
        public static IEnumerable<Area> FromMatch(LocatedText match) => match.Rectangles.Select(r =>
            new Area(match.PageIndex, r.X, r.Y, Math.Min(1, r.X + r.Width), Math.Min(1, r.Y + r.Height)));
    }

    public static void PublishAreas(string source, string output, IReadOnlyList<Area> areas, CancellationToken token)
        => PublishAreas(source, output, areas, token, null);

    public static void PublishAreas(string source, string output, IReadOnlyList<Area> areas, CancellationToken token,
        Func<SKBitmap, int, CancellationToken, OcrPage>? recognizeVisible, RedactionAppearance? appearance = null)
    {
        var destination = Path.GetFullPath(output);
        if (string.Equals(Path.GetFullPath(source), destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha outro nome para a cópia com tarjas.");
        if (areas.Count == 0) throw new ArgumentException("Marque uma área na página.");
        if (areas.Any(a => !(a.Left >= 0 && a.Left < a.Right && a.Right <= 1 &&
                             a.Top >= 0 && a.Top < a.Bottom && a.Bottom <= 1)))
            throw new ArgumentException("Área de tarja fora da página.");
        var stage = Path.Combine(Path.GetDirectoryName(destination)!, ".pdfstudio-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            var pages = RenderCopy(source, stage, areas, token, recognizeVisible, appearance);
            if (pages.Any(p => p.Lines.Count > 0))
            {
                var layer = stage + ".layer.pdf";
                var clean = stage + ".flat.pdf";
                try
                {
                    new IncrementalPatchWriter().ApplySearchableLayer(stage, layer, pages);
                    var rewrite = new QpdfTool().DisableObjectStreams(layer, clean, token);
                    if (!rewrite.Success) throw new IOException(rewrite.StandardError.Trim());
                    File.Move(clean, stage, true);
                }
                finally { File.Delete(layer); File.Delete(clean); }
            }
            token.ThrowIfCancellationRequested();
            File.Move(stage, destination, true);
        }
        finally { File.Delete(stage); }
    }

    private static IReadOnlyList<SearchablePageText> RenderCopy(string source, string destination, IReadOnlyList<Area> areas,
        CancellationToken token, Func<SKBitmap, int, CancellationToken, OcrPage>? recognize = null, RedactionAppearance? appearance = null)
    {
        appearance ??= RedactionAppearance.Default;
        var layers = new List<SearchablePageText>();
        using (var input = new PdfiumDocumentService().Open(source))
        using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var output = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata
        {
            PdfA = true, EncodingQuality = 101, RasterDpi = 300,
            Creation = DateTime.UtcNow, Modified = DateTime.UtcNow
        }) ?? throw new IOException("Falha ao criar o PDF com tarjas."))
        {
            if (areas.Any(a => a.PageIndex < 0 || a.PageIndex >= input.PageCount)) throw new ArgumentOutOfRangeException(nameof(areas));
            var byPage = areas.ToLookup(a => a.PageIndex);
            for (var i = 0; i < input.PageCount; i++)
            {
                token.ThrowIfCancellationRequested();
                var size = input.GetPageSize(i);
                if (byPage[i].LastOrDefault(area => area.CoversPage) is { } full)
                {
                    var blank = output.BeginPage((float)size.Width, (float)size.Height);
                    full.WithCodes(appearance).Paint(blank, SKRect.Create((float)size.Width, (float)size.Height), 1);
                    foreach (var mark in byPage[i].SkipWhile(area => !ReferenceEquals(area, full)).Skip(1))
                        mark.WithCodes(appearance).Paint(blank, new((float)(mark.Left * size.Width), (float)(mark.Top * size.Height),
                            (float)(mark.Right * size.Width), (float)(mark.Bottom * size.Height)), 1);
                    output.EndPage();
                    continue;
                }
                using var bitmap = input.RenderPage(i, 300.0 / 72, token);
                // Burn the mark into the pixels before the bitmap enters the output PDF.
                using (var raster = new SKCanvas(bitmap))
                {
                    foreach (var area in byPage[i])
                        area.WithCodes(appearance).Paint(raster, new SKRect((float)Math.Floor(area.Left * bitmap.Width), (float)Math.Floor(area.Top * bitmap.Height),
                            (float)Math.Ceiling(area.Right * bitmap.Width), (float)Math.Ceiling(area.Bottom * bitmap.Height)), (float)(bitmap.Width / size.Width));
                    raster.Flush();
                }
                if (recognize is not null)
                {
                    var ocr = recognize(bitmap, i, token);
                    if (ocr.BitmapWidth != bitmap.Width || ocr.BitmapHeight != bitmap.Height || ocr.PageIndex != i)
                        throw new InvalidDataException("A geometria do OCR diverge da página publicada.");
                    var visible = ocr.Objects.Where(line => line.Width > 0 && line.Height > 0 && !byPage[i].Any(a =>
                        line.X < Math.Ceiling(a.Right * bitmap.Width) + 1 && line.X + line.Width > Math.Floor(a.Left * bitmap.Width) - 1 &&
                        line.Y < Math.Ceiling(a.Bottom * bitmap.Height) + 1 && line.Y + line.Height > Math.Floor(a.Top * bitmap.Height) - 1)).ToArray();
                    var filtered = new OcrPage { PageIndex = i, BitmapWidth = bitmap.Width, BitmapHeight = bitmap.Height, Objects = visible };
                    layers.Add(SearchableTextLayerBuilder.FromOcr(filtered, size.Width, size.Height));
                }
                using var canvas = output.BeginPage((float)size.Width, (float)size.Height);
                canvas.DrawBitmap(bitmap, new SKRect(0, 0, (float)size.Width, (float)size.Height),
                    new SKSamplingOptions(SKFilterMode.Linear));
                output.EndPage();
            }
            output.Close();
        }
        return layers;
    }
}
