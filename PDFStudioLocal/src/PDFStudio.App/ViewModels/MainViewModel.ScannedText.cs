using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.ScannedEdit;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using SkiaSharp;

namespace PDFStudio.App.ViewModels;

public sealed partial class MainViewModel
{
    private Task ConvertScannedPageAsync() => WithCurrentRevisionAsync("Converter digitalização", async (source, viewer) =>
    {
        if (!ConfirmarPerdaDeAssinatura()) return;
        int index = PageIndexInCurrentRevision(viewer.CurrentPage - 1);
        if (index < 0) throw new InvalidOperationException("A página foi retirada do documento.");
        var revision = TemporaryEditPath();
        var background = TemporaryEditPath();
        using var cancel = new CancellationTokenSource();
        _ocrCancellation = cancel;
        OnPropertyChanged(nameof(IsOcrEmAndamento));
        OcrCancelCommand.NotifyCanExecuteChanged();
        try
        {
            int count = await Task.Run(() =>
            {
                var model = new PdfAnalyzer().Analyze(source, cancel.Token);
                var page = model.Pages[index];
                var classification = new PageClassifier().Classify(page);
                if (classification.Kind != PageKind.Scanned || page.VisibleTextCount != 0)
                    throw new InvalidOperationException("Escolha uma página digitalizada. O texto digital desta página já pode ser editado.");
                var image = page.ImageObjects.Where(i => i.CanReplaceInPlace)
                    .MaxBy(i => (long)i.WidthInSamples * i.HeightInSamples) ??
                    throw new InvalidOperationException("Não foi possível localizar a imagem da digitalização.");
                if (image.IsImageMask) throw new InvalidOperationException("A imagem selecionada é um estêncil do PDF.");
                using var pixels = ReadScanPixels(source, image);
                var saved = SavedScannedPage.HasOwnedLayer(page);
                var ocr = saved && EditableScanConversion.UsesPagePixelGrid(page, image)
                    ? SavedScannedPage.Restore(page, classification)?.Ocr : null;
                if (ocr == null)
                {
                    if (_ocrMotor == null || _ocrDisponibilidade is not { Disponivel: true })
                        throw new InvalidOperationException("Os modelos de OCR locais são necessários para reconhecer esta imagem.");
                    ocr = _ocrMotor.Value.Recognize(pixels, index, _ocrPreprocessamento, cancel.Token);
                    ocr = EditableScanConversion.KeepSearchableWording(ocr, image, page, pixels);
                }
                var conversion = EditableScanConversion.Create(pixels, image, ocr, viewer.TextEngine,
                    EditPlanBuilder.SharedReferenceCount(model.Pages, image), cancel.Token);
                var writer = new IncrementalPatchWriter();
                GravadorComResgate.Aplicar(source, path => writer.ApplyScannedEdit(path, background, [conversion.Background], true));
                // The first write may isolate a shared image or detach a previous OCR stream.
                // Resolve any remaining foreign hidden text against the new operator offsets.
                var remaining = new PdfAnalyzer().Analyze(background, cancel.Token).Pages[index].TextObjects;
                var plans = remaining.Where(t => t.OriginalText.Length > 0).Select(TextEngine.ClearInvisibleScanText)
                    .Concat(conversion.Text).Concat(conversion.Figures).ToArray();
                cancel.Token.ThrowIfCancellationRequested();
                writer.Apply(background, revision, plans, permitirPerdaDeAssinatura: true);
                return conversion.Text.Count;
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (!await AdoptEditedRevisionAsync(viewer, revision, "Converter digitalização em texto editável")) return;
            _viewer!.GoToPage(index + 1);
            _viewer.IsEditMode = true;
            StatusText = $"Página {index + 1} convertida. {count} linha(s) agora podem ser editadas e movidas como texto do PDF.";
        }
        catch (OperationCanceledException) { StatusText = "Conversão cancelada."; }
        finally
        {
            if (ReferenceEquals(_ocrCancellation, cancel)) _ocrCancellation = null;
            OnPropertyChanged(nameof(IsOcrEmAndamento));
            OcrCancelCommand.NotifyCanExecuteChanged();
            DiscardRevision(background);
            DiscardRevision(revision);
        }
    });

    private static SKBitmap ReadScanPixels(string path, ImageObject image)
    {
        if (image.HasTransparencyMask)
            return PdfiumDocumentService.ReadImagePixels(path, image.PageIndex + 1, image.ImageIndex);
        var extracted = ImageExtractor.Plan(path, image);
        if (!extracted.CanApply) throw new InvalidOperationException(extracted.Warning);
        return SKBitmap.Decode(extracted.Bytes) ?? throw new InvalidOperationException("Não foi possível ler os pixels da imagem.");
    }

    private Task RecognizeEditedScanAsync(int originalPage) =>
        WithCurrentRevisionAsync("Reconhecer a página editada", async (source, viewer) =>
        {
            if (_ocrMotor is not { } engine || !ConfirmarPerdaDeAssinatura()) return;
            int index = PageIndexInCurrentRevision(originalPage);
            if (index < 0) { StatusText = "A página foi retirada do documento."; return; }
            var revision = TemporaryEditPath();
            using var cancel = new CancellationTokenSource();
            _ocrCancellation = cancel;
            OnPropertyChanged(nameof(IsOcrEmAndamento));
            OcrCancelCommand.NotifyCanExecuteChanged();
            try
            {
                var recognized = await Task.Run(() =>
                {
                    using var pdf = _documentService.Open(source);
                    var model = new PdfAnalyzer().Analyze(source, cancel.Token);
                    var page = model.Pages[index];
                    var result = new PageOcrService(engine.Value, _ocrPreprocessamento).Executar(page, new PageClassifier().Classify(page),
                        (scale, token) => pdf.RenderPage(index, scale, token), cancel.Token);
                    if (!result.Ok || result.Ocr == null) throw new InvalidOperationException(result.Motivo);
                    var size = pdf.GetPageSize(index);
                    var layer = SearchableTextLayerBuilder.FromOcr(result.Ocr, size.Width, size.Height) with { DisplayToPage = pdf.DisplayToPage(index) };
                    var patch = new ScannedEditPatch(index, [], layer.Lines) { DisplayToPage = layer.DisplayToPage };
                    GravadorComResgate.Aplicar(source, path => new IncrementalPatchWriter().ApplyScannedEdit(path, revision, [patch], permitirPerdaDeAssinatura: true));
                    return (Ocr: result.Ocr, Layer: layer, Size: size);
                }, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                _ocrCancellation = null;
                if (!await AdoptEditedRevisionAsync(viewer, revision, "Reconhecer a página editada")) return;
                if (_openReport?.Model is not { } activeModel || _viewer == null) return;
                var current = activeModel.Pages[index];
                var plan = ScannedEditPlanner.Plan(_openReport.Classifications[index], recognized.Ocr, current.ImageObjects, current.Rotation);
                var shared = plan.Regions.FirstOrDefault() is { } region ? EditPlanBuilder.SharedReferenceCount(activeModel.Pages, region.Image) : 1;
                _armazemS20c.Registrar(recognized.Ocr, plan, recognized.Layer, recognized.Size.Width, recognized.Size.Height, shared);
                _viewer.GoToPage(index + 1);
                _painelRegioes.Abrir(index);
                StatusText = $"Texto reconhecido na versão editada da página {index + 1}.";
            }
            catch (OperationCanceledException) { StatusText = "Reconhecimento cancelado."; }
            finally
            {
                if (ReferenceEquals(_ocrCancellation, cancel)) _ocrCancellation = null;
                OnPropertyChanged(nameof(IsOcrEmAndamento));
                OcrCancelCommand.NotifyCanExecuteChanged();
                DiscardRevision(revision);
            }
        });
}
