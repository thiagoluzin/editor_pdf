using System.Windows.Media.Imaging;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using System.IO;
using PDFStudio.DocumentModel;
using PDFStudio.Rendering;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly PageClipboardStore _objectClipboard;
    private readonly bool _ownsClipboard;
    public bool HasCopiedPageObjects => _objectClipboard.HasContent;
    private void ClipboardChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(HasCopiedPageObjects));

    internal sealed record ObjectSelection(IReadOnlyList<PdfPageObjectRef> Items, bool Cut);
    internal sealed record ObjectPlacement(ModelPoint Centre, bool Shrink);
    internal sealed record ObjectPagePreview(PageModel Geometry, BitmapSource Background);

    internal Task CopySelectedImageAsync(Action<BitmapSource> copy) =>
        WithSelectedImageAsync("Copiar imagem", (frame, _, _) =>
        {
            copy(frame);
            StatusText = $"Imagem copiada ({frame.PixelWidth} × {frame.PixelHeight} px).";
        });

    internal Task EditImageInApplicationAsync(Func<string, string?> edit) =>
        WithSelectedImageAsync("Editar imagem em aplicativo local", (frame, viewer, selected) =>
        {
            var folder = Directory.CreateTempSubdirectory("pdfstudio-editar-imagem-");
            try
            {
                string png = Path.Combine(folder.FullName, "Imagem.png");
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(frame));
                using (var stream = File.Create(png)) encoder.Save(stream);
                byte[] before;
                using (var initial = File.OpenRead(png)) before = System.Security.Cryptography.SHA256.HashData(initial);
                if (edit(png) is not { } result) return;
                using var changed = File.OpenRead(result);
                if (before.AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(changed))) return;
                if (!viewer.ApplyExternalImage(selected, result))
                    throw new InvalidOperationException(viewer.ImageMessage ?? "A imagem selecionada mudou durante a edição.");
                StatusText = "Imagem atualizada no PDF. Use Salvar para gravar a alteração.";
            }
            finally
            {
                try { folder.Delete(true); }
                catch (IOException) { Serilog.Log.Debug("O editor de imagens ainda está usando a cópia temporária."); }
            }
        });

    internal Task CleanScanImageAsync(Func<OpenCvSharp.Mat, BitmapSource?> choose) =>
        WithSelectedImageAsync("Limpar imagem digitalizada", async (frame, viewer, selected) =>
        {
            var version = viewer.Stack?.CurrentVersion;
            var selection = viewer.SelectedImage;
            int currentPage = viewer.CurrentPage;
            using var source = await Task.Run(() => ImagePixels(frame));
            bool IsCurrent() => viewer == _viewer && viewer.SelectedImage == selection && viewer.CurrentPage == currentPage &&
                viewer.Stack?.CurrentVersion == version;
            if (!IsCurrent() || choose(source) is not { } edited) return;
            var stream = await Task.Run(() =>
            {
                using var result = ImagePixels(edited);
                if (result.Size() != source.Size()) throw new InvalidOperationException("A limpeza precisa manter as dimensões da imagem.");
                if (OpenCvSharp.Cv2.Norm(source, result, OpenCvSharp.NormTypes.INF) == 0) return null;
                return ImageStreamBuilder.BuildFromBytes(result.ImEncode(".png"), "Digitalização.png");
            });
            if (stream is null) { StatusText = "A imagem já corresponde ao ajuste escolhido."; return; }
            if (!IsCurrent()) return;
            if (!viewer.ApplyImagePixels(selected, stream, "Digitalização.png"))
                throw new InvalidOperationException(viewer.ImageMessage ?? "A imagem selecionada mudou durante a limpeza.");
            StatusText = "Limpeza aplicada à imagem selecionada. Use Salvar para gravar.";
        }, allowPageImage: true);

    private static OpenCvSharp.Mat ImagePixels(BitmapSource source)
    {
        var frame = source.Format == System.Windows.Media.PixelFormats.Bgra32 ? source :
            new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int stride = checked(frame.PixelWidth * 4);
        int length = checked(stride * frame.PixelHeight);
        var result = new OpenCvSharp.Mat(frame.PixelHeight, frame.PixelWidth, OpenCvSharp.MatType.CV_8UC4);
        try { frame.CopyPixels(System.Windows.Int32Rect.Empty, result.Data, length, stride); return result; }
        catch { result.Dispose(); throw; }
    }

    private Task WithSelectedImageAsync(string title, Action<BitmapSource, PdfViewerViewModel, ImageObject> use) =>
        WithSelectedImageAsync(title, (frame, viewer, image) => { use(frame, viewer, image); return Task.CompletedTask; });

    private async Task WithSelectedImageAsync(string title, Func<BitmapSource, PdfViewerViewModel, ImageObject, Task> use,
        bool allowPageImage = false)
    {
        if (_viewer is not { } owner || _pages is null) return;
        var selection = owner.SelectedImage;
        var selected = selection;
        int currentPage = owner.CurrentPage;
        if (allowPageImage && (selected is null || selected.PageIndex != currentPage - 1))
        {
            var images = owner.GetPageModel(currentPage - 1)?.ImageObjects.Where(i => !i.IsDeleted).ToArray() ?? [];
            if (images.Length != 1)
            {
                StatusText = images.Length == 0 ? "A página atual não contém uma imagem digitalizada." :
                    "Em Editar PDF, selecione a imagem que deseja limpar.";
                return;
            }
            selected = images[0];
        }
        if (selected is null || selected.IsDeleted) return;
        if (allowPageImage && !selected.CanReplaceInPlace) { StatusText = "A estrutura desta imagem impede a substituição dos pixels."; return; }
        await WithCurrentRevisionAsync(title, async (path, viewer) =>
        {
            var version = viewer.Stack?.CurrentVersion;
            if (viewer != owner || viewer.SelectedImage != selection || viewer.CurrentPage != currentPage) return;
            if (viewer.GetPageModel(selected.PageIndex) is not { } original) return;
            var (page, transform) = PageInCurrentRevision(original);
            int pageIndex = page.PageIndex;
            var bounds = transform.TransformBounds(selected.CurrentBounds);
            var frame = await Task.Run(() =>
            {
                // Resolve against the revision being displayed, including replacement,
                // insertion, redaction and page reordering that have not been saved yet.
                var images = PDFStudio.Analysis.PdfAnalyzer.ReadPageImages(path, pageIndex);
                var matches = images.Where(i => Math.Abs(i.BoundingBox.Left - bounds.Left) < .05 &&
                    Math.Abs(i.BoundingBox.Right - bounds.Right) < .05 && Math.Abs(i.BoundingBox.Bottom - bounds.Bottom) < .05 &&
                    Math.Abs(i.BoundingBox.Top - bounds.Top) < .05).ToArray();
                var image = matches.Length == 1 ? matches[0] : matches.FirstOrDefault(i => !selected.IsInserted &&
                    i.ImageIndex == selected.ImageIndex && i.XObjectObjectNumber == selected.XObjectObjectNumber);
                if (image is null) throw new InvalidOperationException("Selecione a imagem na página atual para copiá-la.");
                using var pixels = PdfiumDocumentService.ReadImagePixels(path, pageIndex + 1, image.ImageIndex);
                return SkiaBitmapConverter.ToBitmapSource(pixels);
            });
            if (viewer == _viewer && viewer.SelectedImage == selection && viewer.CurrentPage == currentPage &&
                viewer.Stack?.CurrentVersion == version) await use(frame, viewer, selected);
        });
    }

    public CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<string> ImagePaintOrderCommand { get; }
    public CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<string> ConvertImageColorCommand { get; }

    private Task ConvertImageColorAsync(string? name)
    {
        if (!Enum.TryParse<PdfDeviceColorSpace>(name, out var space) || !Enum.IsDefined(space) ||
            _viewer is not { CanReplaceSelectedImage: true } view || view.ImageColorSpaceText.TrimStart('/') == name) return Task.CompletedTask;
        return WithSelectedImageAsync("Converter cor da imagem", async (frame, viewer, image) =>
        {
            var version = viewer.Stack?.CurrentVersion;
            var converted = await Task.Run(() =>
            {
                var pixels = frame.Format == System.Windows.Media.PixelFormats.Bgra32 ? frame :
                    new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                int stride = checked(pixels.PixelWidth * 4);
                var data = new byte[checked(stride * pixels.PixelHeight)];
                pixels.CopyPixels(data, stride, 0);
                return ImageStreamBuilder.ConvertBgra(data, pixels.PixelWidth, pixels.PixelHeight, space);
            });
            if (_viewer != viewer || image != viewer.SelectedImage || viewer.Stack?.CurrentVersion != version) return;
            if (!viewer.ApplyImagePixels(image, converted, "Conversão de cor"))
                throw new InvalidOperationException(viewer.ImageMessage ?? "A imagem selecionada mudou durante a conversão.");
            StatusText = $"Imagem convertida para {space}. Use Salvar para gravar.";
        });
    }

    private async Task ChangeImagePaintOrderAsync(string? action)
    {
        if (action is null || _viewer?.SelectedImage is not { } image) return;
        var pageNumber = image.PageIndex;
        var bounds = image.CurrentBounds;
        await WithCurrentRevisionAsync("Ordenar imagem", async (path, viewer) =>
        {
            if (viewer.GetPageModel(pageNumber) is not { } original || !ConfirmarPerdaDeAssinatura()) return;
            var (page, transform) = PageInCurrentRevision(original);
            var revision = TemporaryEditPath();
            try
            {
                await ImagePaintOrder.ChangeAsync(path, page, transform.TransformBounds(bounds), action, revision, default);
                await AdoptEditedRevisionAsync(viewer, revision, "Ordenar imagem");
            }
            finally { DiscardRevision(revision); }
        });
    }

    private abstract record TextPlacement;
    private sealed record PointerPlacement(int PageIndex, ModelPoint Grab, ModelPoint Drop) : TextPlacement;
    private sealed record CornerPlacement(int? PageIndex, ModelPoint TopLeft, bool PickedOnPage) : TextPlacement;

    private Task MoveTextBetweenPagesAsync(PdfViewerViewModel owner, int sourceIndex, int targetIndex,
        IReadOnlyList<TextObject> text, ModelPoint start, ModelPoint end)
        => MoveSelectedTextAsync(owner, sourceIndex, text, new PointerPlacement(targetIndex, start, end));

    private Task PositionTextOnPageAsync(PdfViewerViewModel owner, IReadOnlyList<TextObject> text, int? pageNumber, ModelPoint topLeft)
        => MoveSelectedTextAsync(owner, text[0].PageIndex, text, new CornerPlacement(pageNumber - 1, topLeft, PickedOnPage: false));

    private Task ResizeExistingParagraphAsync(PdfViewerViewModel owner, TextObject selected, ModelBounds bounds, double width)
    {
        var tab = _activeTab;
        var version = owner.Stack?.CurrentVersion;
        bool Current() => owner == _viewer && owner.SelectedObject == selected && owner.Stack?.CurrentVersion == version && owner.TextDraft == null;
        return WithCurrentRevisionAsync("Ajustar largura do parágrafo", async (path, viewer) =>
        {
            if (!Current() || viewer.GetPageModel(selected.PageIndex) is not { } original || !ConfirmarPerdaDeAssinatura()) return;
            var (page, transform) = PageInCurrentRevision(original);
            var revision = TemporaryEditPath();
            try
            {
                var placed = await ParagraphWidth.ApplyAsync(path, page, selected.CurrentText, transform.TransformBounds(bounds), width, revision, default);
                if (Current() && await AdoptEditedRevisionAsync(viewer, revision, "Ajustar largura do parágrafo") &&
                    tab == _activeTab && _viewer is { } next)
                {
                    next.GoToPage(page.PageIndex + 1);
                    next.IsEditMode = true;
                    if (next.GetPageModel(page.PageIndex) is { } updated) next.SelectResizedParagraph(updated, placed);
                    StatusText = "Largura do parágrafo ajustada.";
                }
            }
            finally { DiscardRevision(revision); }
        });
    }

    private Task PlaceTextAtPointAsync(PdfViewerViewModel owner, IReadOnlyList<TextObject> text, int pageNumber, ModelPoint topLeft)
        => MoveSelectedTextAsync(owner, text[0].PageIndex, text, new CornerPlacement(pageNumber - 1, topLeft, PickedOnPage: true));

    private async Task MoveSelectedTextAsync(PdfViewerViewModel owner, int sourceIndex,
        IReadOnlyList<TextObject> text, TextPlacement placement)
    {
        if (owner != _viewer || owner.SelectedObject is not { } grabbed || !text.Contains(grabbed)) return;
        var tab = _activeTab;
        var version = owner.Stack?.CurrentVersion;
        bool SelectionIsCurrent() => owner == _viewer && owner.SelectedObject == grabbed && owner.Stack?.CurrentVersion == version
            && owner.TextDraft == null;
        bool moveParagraph = owner.MoveParagraphTogether;
        await WithCurrentRevisionAsync("Mover texto entre páginas", async (path, viewer) =>
        {
            if (owner != viewer || !SelectionIsCurrent() || viewer.GetPageModel(sourceIndex) is not { } sourceView) return;
            var (source, sourceTransform) = PageInCurrentRevision(sourceView);
            static bool NeedsWrittenText(TextObject t) => t.IsInserted || t.HasEditedAppearance;
            var materialized = text.Any(NeedsWrittenText)
                ? await Task.Run(() => PdfAnalyzer.ReadSelectedPages(path, [source.PageIndex + 1], default).Single()) : null;
            var runs = new List<(TextObject Line, ModelBounds Bounds)>();
            var box = ModelBounds.Empty;
            var anchor = sourceTransform.TransformBounds(grabbed.BoundingBox);
            var selectionAfterMove = grabbed;
            var selectionBounds = anchor;
            foreach (var item in text)
            {
                var bounds = sourceTransform.TransformBounds(item.BoundingBox);
                IReadOnlyList<TextObject>? written = null;
                if (item.IsInserted)
                    written = FindWrittenInsertion(materialized!, viewer.WrittenInsertionLayout(item), sourceTransform);
                else if (NeedsWrittenText(item) && item.OriginalBaselineStart is { } start)
                    written = FindWrittenRuns(materialized!, sourceTransform.Transform(start.X + item.MoveOffset.X,
                        start.Y + item.MoveOffset.Y), TextContent(item.CurrentText));
                if (written == null)
                    runs.Add((item, bounds));
                else
                {
                    runs.AddRange(written.Select(line => (line, line.BoundingBox)));
                    // Inserted blocks retain their requested paragraph box, including alignment and padding.
                    if (!item.IsInserted) bounds = written.Aggregate(ModelBounds.Empty, (b, line) => b.Union(line.BoundingBox));
                    if (item == grabbed)
                    {
                        anchor = bounds;
                        selectionAfterMove = written[0];
                        selectionBounds = written[0].BoundingBox;
                    }
                }
                box = box.Union(bounds);
            }
            PageModel target;
            ModelPoint offset;
            if (placement is CornerPlacement exact)
            {
                int count = _pages!.Visible.Count;
                int destination = exact.PageIndex ?? source.PageIndex;
                if ((uint)destination >= count) throw new InvalidOperationException($"Informe uma página de 1 a {count}.");
                target = destination == source.PageIndex ? source : await Task.Run(() => PdfAnalyzer.ReadPageGeometry(path, destination));
                offset = viewer.TextPlacementOffset(exact.PickedOnPage ? box : anchor, target, exact.TopLeft);
            }
            else
            {
                var pointer = (PointerPlacement)placement;
                if (viewer.GetPageModel(pointer.PageIndex) is not { } targetView) return;
                var targetGeometry = PageInCurrentRevision(targetView);
                target = targetGeometry.Page;
                var grab = sourceTransform.Transform(pointer.Grab.X, pointer.Grab.Y);
                var drop = targetGeometry.FromViewer.Transform(pointer.Drop.X, pointer.Drop.Y);
                offset = new(drop.X - grab.X, drop.Y - grab.Y);
            }
            ModelPoint center;
            if (placement is CornerPlacement { PickedOnPage: false })
            {
                var result = box.Offset(offset.X, offset.Y);
                if (result.Left < -.00001 || result.Bottom < -.00001 || result.Right > target.WidthPt + .00001 ||
                    result.Top > target.HeightPt + .00001) throw new InvalidOperationException("Essa posição deixaria parte do texto fora da página de destino.");
                center = new(result.CenterX, result.CenterY);
            }
            else center = viewer.TextTransferCenter(box, target, offset.X, offset.Y)
                ?? throw new InvalidOperationException("O texto é maior que a página de destino. Em Colar objetos, é possível ajustar o tamanho.");
            if (target.PageIndex == source.PageIndex)
            {
                double dx = center.X - box.CenterX, dy = center.Y - box.CenterY;
                if (Math.Abs(dx) < .00005 && Math.Abs(dy) < .00005) return;
                if (_pages!.Visible.Count(p => p.SourceIndex == sourceIndex) == 1)
                {
                    if (!SelectionIsCurrent() || !sourceTransform.TryInvert(out var inverse)) return;
                    var delta = new ModelPoint(inverse.A*dx + inverse.C*dy,inverse.B*dx + inverse.D*dy);
                    var position = viewer.PositionOnScreen(inverse.TransformBounds(anchor.Offset(dx,dy)),sourceView);
                    if (viewer.ApplyWrittenTextPosition(text,delta,new(position.X,position.Y))) StatusText = "Texto reposicionado.";
                    return;
                }
            }
            if (!ConfirmarPerdaDeAssinatura()) return;
            var objects = await PdfObjectClipboard.ReadPageAsync(path, source, default);
            var chosen = MatchDraggedLines(runs, objects);
            var cut = TemporaryEditPath();
            var moved = TemporaryEditPath();
            try
            {
                using var clip = await PdfObjectClipboard.CopyAsync(path, source, chosen, cut, default);
                var placed = selectionBounds.Offset(center.X - box.CenterX, center.Y - box.CenterY);
                await clip.PasteTranslatedTextAsync(cut, target, box, center, moved, default);
                if (SelectionIsCurrent() && await AdoptEditedRevisionAsync(viewer, moved, "Mover texto entre páginas") && tab == _activeTab && _viewer is { } next)
                {
                    next.GoToPage(target.PageIndex + 1);
                    next.IsEditMode = true;
                    next.MoveParagraphTogether = moveParagraph;
                    next.SelectTransferredText(target.PageIndex, selectionAfterMove, placed);
                    StatusText = $"Texto movido para a página {target.PageIndex + 1}.";
                }
            }
            finally { DiscardRevision(cut); DiscardRevision(moved); }
        });
    }

    private (PageModel Page, ModelMatrix FromViewer) PageInCurrentRevision(PageModel original)
    {
        var pages = _pages!.Visible;
        int position = _thumbnails?.SelectedIndex ?? -1;
        if (position < 0 || position >= pages.Count || pages[position].SourceIndex != original.PageIndex)
            position = pages.ToList().FindIndex(entry => entry.SourceIndex == original.PageIndex);
        if (position < 0) throw new InvalidOperationException("Esta página foi removida do documento.");
        var entry = pages[position];
        if (position == original.PageIndex && entry.RotationDelta == 0 && entry.CropBoxOverride is null)
            return (original, ModelMatrix.Identity);
        var crop = entry.CropBoxOverride ?? (original.CropBox.IsEmpty ? original.MediaBox : original.CropBox);
        int rotation = (original.Rotation + 90 * entry.RotationDelta) % 360;
        var page = new PageModel
        {
            PageIndex = position, MediaBox = original.MediaBox, CropBox = crop, Rotation = rotation,
            WidthPt = rotation is 90 or 270 ? crop.Height : crop.Width,
            HeightPt = rotation is 90 or 270 ? crop.Width : crop.Height
        };
        if (!page.DisplayToPage.TryInvert(out var toDisplay)) throw new InvalidDataException("A geometria da página é inválida.");
        return (page, original.DisplayToPage.Multiply(toDisplay));
    }

    private static string TextContent(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));

    private static IReadOnlyList<TextObject> FindWrittenInsertion(PageModel page, TextInsertionPlan plan, ModelMatrix toRevision)
    {
        // A new editing box can span the whole page while its first word occupies only a few points.
        // Match the emitted operators by their baseline and text before cutting anything.
        int first = plan.Lines.ToList().FindIndex(line => !string.IsNullOrWhiteSpace(line.Text));
        if (first < 0) throw new InvalidOperationException("O bloco inserido está vazio.");
        var line = plan.Lines[first];
        var glyph = line.Glyphs?.FirstOrDefault();
        var origin = toRevision.Transform(plan.BaselineX + (glyph?.X ?? line.XOffsetPt),
            plan.BaselineY - first * plan.LineStepPt + (glyph?.Y ?? 0));
        var expected = TextContent(string.Concat(plan.Lines.Select(l => l.Text)));
        return FindWrittenRuns(page, origin, expected) ??
            throw new InvalidOperationException("Não foi possível identificar as linhas do bloco inserido na revisão atual.");
    }

    private sealed record WrittenShapeRequest(TextObject Original,int Page,(double X,double Y) Origin,string Text,ModelMatrix ToViewer);

    private List<WrittenShapeRequest> CaptureWrittenShapeRequests(PdfViewerViewModel viewer,IReadOnlyList<TextEditPlan> plans)
    {
        var requests = new List<WrittenShapeRequest>();
        foreach (var group in plans.GroupBy(p => TryParsePageIndexFromId(p.State.ObjectId)))
        {
            if (group.Key < 0 || viewer.GetPageModel(group.Key) is not { } page ||
                _pages == null || !_pages.Visible.Any(p => p.SourceIndex == group.Key)) continue;
            var ids = group.Select(p => p.State.ObjectId).ToHashSet();
            var (revision,transform) = PageInCurrentRevision(page);
            if (!transform.TryInvert(out var inverse)) continue;
            foreach (var item in page.TextObjects)
            {
                if (!ids.Contains(item.Id) || !item.HasEditedAppearance || item.IsDeleted || item.OriginalBaselineStart is not { } start) continue;
                requests.Add(new(item,revision.PageIndex,transform.Transform(start.X+item.MoveOffset.X,start.Y+item.MoveOffset.Y),
                    TextContent(item.CurrentText),inverse));
            }
        }
        return requests;
    }

    private static Dictionary<TextObject,ModelQuad[]> ReadWrittenShapes(string path,List<WrittenShapeRequest> requests,CancellationToken token)
    {
        var shapes = new Dictionary<TextObject,ModelQuad[]>();
        if (requests.Count == 0) return shapes;
        var byPage = requests.ToLookup(r => r.Page);
        foreach (var page in PdfAnalyzer.ReadSelectedPages(path,byPage.Select(group => group.Key+1).ToArray(),token))
        {
            foreach (var request in byPage[page.PageIndex])
            {
                token.ThrowIfCancellationRequested();
                var lines = FindWrittenRuns(page,request.Origin,request.Text,rejectAmbiguous:false);
                if (lines == null) continue;
                ModelPoint ToViewer(ModelPoint p)
                {
                    var (x,y) = request.ToViewer.Transform(p.X,p.Y);
                    return new(x,y);
                }
                shapes[request.Original] = lines.Select(line => line.Quad)
                    .Select(q => new ModelQuad(ToViewer(q.P0),ToViewer(q.P1),ToViewer(q.P2),ToViewer(q.P3))).ToArray();
            }
        }
        return shapes;
    }

    private static IReadOnlyList<TextObject>? FindWrittenRuns(PageModel page, (double X, double Y) origin, string expected,bool rejectAmbiguous = true)
    {
        List<TextObject>? found = null;
        var objects = page.TextObjects;
        for (int i = 0; i < objects.Count; i++)
        {
            var start = objects[i];
            if (start.OriginalBaselineStart is not { } baseline || Math.Abs(origin.X - baseline.X) > .1 ||
                Math.Abs(origin.Y - baseline.Y) > .1) continue;
            int length = 0;
            var run = new List<TextObject>();
            for (int j = i; j < objects.Count && objects[j].SourceStreamId == start.SourceStreamId; j++)
            {
                string part = TextContent(objects[j].OriginalText);
                if (!expected.AsSpan(length).StartsWith(part, StringComparison.Ordinal)) break;
                length += part.Length;
                run.Add(objects[j]);
                if (length < expected.Length) continue;
                if (found != null)
                {
                    if (rejectAmbiguous) throw new InvalidOperationException("Há dois textos iguais na mesma posição da página.");
                    return null;
                }
                found = run;
                break;
            }
        }
        return found;
    }

    private static IReadOnlyList<PdfPageObjectRef> MatchDraggedLines(IReadOnlyList<(TextObject Line, ModelBounds Bounds)> text,
        IReadOnlyList<PdfPageObjectRef> objects)
    {
        var matches = new List<PdfPageObjectRef>();
        var used = new HashSet<TextObject>();
        var centres = text.Select(item => (item.Line, At: new ModelPoint(item.Bounds.CenterX, item.Bounds.CenterY))).ToArray();
        foreach (var item in objects.Where(item => item.Kind == "text"))
        {
            var parts = centres.Where(t => t.At.X >= item.Bounds.Left - 1 && t.At.X <= item.Bounds.Right + 1 &&
                t.At.Y >= item.Bounds.Bottom - 1 && t.At.Y <= item.Bounds.Top + 1).Select(t => t.Line).ToList();
            if (parts.Count == 0 || TextContent(string.Concat(parts.Select(t => t.CurrentText))) != TextContent(item.Label)) continue;
            if (parts.Any(t => !used.Add(t))) throw new InvalidOperationException("Há objetos de texto sobrepostos. Selecione o objeto em Copiar ou recortar objetos.");
            matches.Add(item);
        }
        if (used.Count != text.Count || matches.Count == 0)
            throw new InvalidOperationException("O PDF reúne este trecho e o texto vizinho em um único objeto. Selecione a linha completa em Copiar ou recortar objetos.");
        return matches;
    }

    private Task<ObjectPagePreview> ReadObjectPagePreviewAsync(string path, PageModel page) => Task.Run(() =>
    {
        using var document = _documentService.Open(path);
        return new ObjectPagePreview(page, RenderRevisionPage(document, page.PageIndex));
    });

    internal async Task EditDrawingLayoutAsync(string title, Action<PdfViewerViewModel, ObjectPagePreview> edit)
    {
        if (await PrepareTextSearchAsync() is null) return;
        await WithCurrentRevisionAsync(title, async (path, viewer) =>
        {
            if (viewer.Stack is not { } stack || viewer.GetPageModel(viewer.CurrentPage - 1) is not { } page) return;
            var version = stack.CurrentVersion;
            var preview = await ReadObjectPagePreviewAsync(path, page);
            if (viewer == _viewer && version == stack.CurrentVersion && viewer.CurrentPage == page.PageIndex + 1)
                edit(viewer, preview);
        });
    }

    internal async Task CopyPageObjectsAsync(Func<ObjectPagePreview, IReadOnlyList<PdfPageObjectRef>, ObjectSelection?> select)
    {
        if (await PrepareTextSearchAsync() is null) return;
        await WithCurrentRevisionAsync("Copiar objetos", async (path, viewer) =>
        {
            if (viewer.GetPageModel(viewer.CurrentPage - 1) is not { } page) return;
            var items = await PdfObjectClipboard.ReadPageAsync(path, page, default);
            var preview = await ReadObjectPagePreviewAsync(path, page);
            if (select(preview, items) is not { } chosen || chosen.Items.Count == 0 || chosen.Cut && !ConfirmarPerdaDeAssinatura()) return;
            string? revision = chosen.Cut ? TemporaryEditPath() : null;
            PdfObjectClipboard? captured = null;
            try
            {
                captured = await PdfObjectClipboard.CopyAsync(path, page, chosen.Items, revision, default);
                if (revision != null && !await AdoptEditedRevisionAsync(viewer, revision, "Recortar objetos")) return;
                _objectClipboard.Replace(captured);
                captured = null;
                StatusText = chosen.Cut ? "Objetos recortados." : "Objetos copiados.";
            }
            finally { captured?.Dispose(); DiscardRevision(revision); }
        });
    }

    internal async Task PastePageObjectsAsync(Func<ObjectPagePreview, ModelBounds, BitmapSource, ObjectPlacement?> place)
    {
        if (!HasCopiedPageObjects || await PrepareTextSearchAsync() is null) return;
        await WithCurrentRevisionAsync("Colar objetos", (path, viewer) => _objectClipboard.PasteAsync(async (clipboard, preview) =>
        {
            if (viewer.GetPageModel(viewer.CurrentPage - 1) is not { } page) return;
            var background = await ReadObjectPagePreviewAsync(path, page);
            if (place(background, clipboard.Bounds, preview) is not { } chosen || !ConfirmarPerdaDeAssinatura()) return;
            var revision = TemporaryEditPath();
            try
            {
                await clipboard.PasteAsync(path, page, chosen.Centre, chosen.Shrink, revision, default);
                if (await AdoptEditedRevisionAsync(viewer, revision, "Colar objetos")) StatusText = "Objetos colados.";
            }
            finally { DiscardRevision(revision); }
        }));
    }
}
