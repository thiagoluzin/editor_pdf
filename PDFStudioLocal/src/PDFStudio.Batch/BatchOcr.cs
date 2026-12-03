using PDFStudio.Security;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;
using PDFStudio.Imaging;
using PDFStudio.OCR;
using PDFStudio.Rendering;
using SkiaSharp;
using UglyToad.PdfPig;

namespace PDFStudio.Batch;

public delegate IReadOnlyDictionary<string, string>? ReviewOcrPage(OcrPage page, SKBitmap raster);

public static class BatchOcr
{
    // Each engine holds its own ONNX sessions and page bitmap.
    private static readonly SemaphoreSlim EngineSlot = new(1, 1);

    public static Func<BatchItem, string, CancellationToken, Task> Create(OcrRecognitionProfile profile)
    {
        var models = Models(profile);
        return async (item, temporary, token) =>
        {
            var result = await RunAsync(item.SourcePath, temporary, models, null, null, token, TextPages.WithoutOcrLayer).ConfigureAwait(false);
            if (result.Added > 0) return;
            if (!result.Searchable) throw new InvalidDataException("Nenhum texto foi reconhecido neste documento.");
            File.Copy(item.SourcePath, temporary);
        };
    }

    private static Lazy<OcrModelSet> Models(OcrRecognitionProfile profile) => new(() =>
    {
        var availability = OcrModelLocator.Localizar();
        return availability.Modelos?.ForLanguage(profile) ?? throw new InvalidOperationException(availability.Motivo);
    });

    internal static RapidOcrEngine OpenEngine(OcrRecognitionProfile profile) => OpenEngine(Models(profile).Value);

    private static RapidOcrEngine OpenEngine(OcrModelSet models) => new(models, new OcrEngineOptions
    {
        IntraOpThreads = Math.Min(4, Environment.ProcessorCount), InterOpThreads = 1
    });

    public static Task<(int Added, bool Searchable)> RecognizePagesAsync(string source, string output,
        IReadOnlyList<int> pages, OcrRecognitionProfile language, IProgress<int>? progress, CancellationToken token) =>
        RunAsync(source, output, Models(language), pages.ToArray(), progress, token, TextPages.WithoutOcrLayer);

    public static async Task<(int Added, IReadOnlyList<int> UnreadPages)> PrepareExportCopyAsync(string source, string temporary,
        IReadOnlyList<int> pages, OcrRecognitionProfile language, IProgress<int>? progress, CancellationToken token)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(temporary), StringComparison.OrdinalIgnoreCase) || File.Exists(temporary))
            throw new IOException("A cópia temporária para exportação precisa de um caminho novo.");
        var unread = new List<int>();
        var result = await RunAsync(source, temporary, Models(language), pages.ToArray(), progress, token,
            TextPages.WithoutOcrLayer, temporaryExport: true, unread: unread).ConfigureAwait(false);
        return (result.Added, unread);
    }

    public static Task<(int Added, bool Searchable)> RecognizePagesAsync(string source, string output,
        IReadOnlyList<int> pages, OcrRecognitionProfile language, IProgress<int>? progress, CancellationToken token, bool skipTextPages,
        ReviewOcrPage? review = null, int recognitionDpi = 300, PreprocessProfile treatment = PreprocessProfile.Original) =>
        RunAsync(source, output, Models(language), pages.ToArray(), progress, token, skipTextPages ? TextPages.Skip : TextPages.ReadImages,
            review, recognitionDpi, treatment == PreprocessProfile.Original ? null : PreprocessOptions.FromProfile(treatment));

    private enum TextPages { Skip, WithoutOcrLayer, ReadImages }

    private static async Task<(int Added, bool Searchable)> RunAsync(string path, string output, Lazy<OcrModelSet> models,
        int[]? pages, IProgress<int>? progress, CancellationToken token, TextPages textPages, ReviewOcrPage? review = null, int recognitionDpi = 300,
        PreprocessOptions? treatment = null, bool temporaryExport = false, List<int>? unread = null)
    {
        if (recognitionDpi is < 72 or > 600) throw new ArgumentOutOfRangeException(nameof(recognitionDpi));
        await EngineSlot.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Recognize(path, output, models, pages, progress, token, textPages, review, recognitionDpi, treatment, temporaryExport, unread), token).ConfigureAwait(false); }
        finally { EngineSlot.Release(); }
    }

    private static (int Added, bool Searchable) Recognize(string path, string temporary, Lazy<OcrModelSet> models,
        int[]? pages, IProgress<int>? progress, CancellationToken token, TextPages textPages, ReviewOcrPage? review, int recognitionDpi,
        PreprocessOptions? treatment, bool temporaryExport, List<int>? unread)
    {
        using var original = File.OpenRead(path);
        using var display = new PdfiumDocumentService().Open(path);
        if (display.IsEncrypted) throw new InvalidOperationException("Abra o arquivo no editor de PDFs protegidos.");
        using var parsed = PdfDocument.Open(original, PdfReadOptions.Create());
        if (pages != null && (pages.Length == 0 || pages.Any(p => p < 1 || p > display.PageCount)))
            throw new ArgumentOutOfRangeException(nameof(pages), "A seleção contém uma página fora do documento.");
        List<SearchablePageText> layers = [];
        RapidOcrEngine? engine = null;
        bool searchable = false;
        try
        {
            foreach (int number in pages?.Distinct() ?? Enumerable.Range(1, display.PageCount))
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(number);
                int i = number - 1;
                var page = parsed.GetPage(number);
                var nativeText = !string.IsNullOrWhiteSpace(page.Text);
                bool hasImages = page.GetImages().Any();
                if (nativeText)
                {
                    searchable = true;
                    if (!hasImages || textPages == TextPages.Skip ||
                        textPages == TextPages.WithoutOcrLayer && page.Letters.Any(l => l.RenderingMode == UglyToad.PdfPig.Core.TextRenderingMode.Neither)) continue;
                }
                if (!hasImages && page.Paths.Count == 0) continue;
                engine ??= OpenEngine(models.Value);
                var size = display.GetPageSize(i);
                double scale = Math.Min(recognitionDpi / 72.0, 6000 / Math.Max(size.Width, size.Height));
                using var raster = display.RenderPage(i, scale, token);
                if (nativeText)
                {
                    using var canvas = new SKCanvas(raster);
                    using var erase = new SKPaint { Color = SKColors.White, IsAntialias = false, BlendMode = SKBlendMode.Src };
                    foreach (var box in display.GetTextRegions(i, token))
                        canvas.DrawRect(new SKRect((float)Math.Floor(box.X * raster.Width) - 1,
                            (float)Math.Floor(box.Y * raster.Height) - 1,
                            (float)Math.Ceiling((box.X + box.Width) * raster.Width) + 1,
                            (float)Math.Ceiling((box.Y + box.Height) * raster.Height) + 1), erase);
                }
                var recognized = engine.Recognize(raster, i, treatment, token);
                if (!recognized.HasText)
                {
                    if (!nativeText) unread?.Add(number);
                    continue;
                }
                token.ThrowIfCancellationRequested();
                var corrections = review?.Invoke(recognized, raster);
                if (review is not null && corrections is null) throw new OperationCanceledException();
                var layer = SearchableTextLayerBuilder.FromOcr(recognized, size.Width, size.Height, corrections);
                if (layer.Lines.Count > 0) layers.Add(layer with { DisplayToPage = display.DisplayToPage(i) });
            }
        }
        finally { engine?.Dispose(); }
        token.ThrowIfCancellationRequested();
        if (layers.Count > 0)
            GravadorComResgate.Aplicar(path, source => new IncrementalPatchWriter().ApplySearchableLayer(source, temporary, layers,
                permitirPerdaDeAssinatura: temporaryExport), permitirPerdaDeAssinatura: temporaryExport);
        return (layers.Count, searchable);
    }
}
