using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public sealed record TextTransferPreview(DrawingImage Artwork, MatrixTransform Placement)
{
    internal ModelPoint DropPoint { get; init; }
}

public partial class PdfViewerControl
{
    private sealed record PendingTextPlacement(TextObject Anchor, IReadOnlyList<TextObject> Lines, long? Version);
    private PendingTextPlacement? _textToPlace;

    private bool TextPlacementIsCurrent() => _textToPlace is { } pending &&
        ViewModel is { IsEditMode: true, TextDraft: null } viewer && viewer.SelectedObject == pending.Anchor &&
        viewer.Stack?.CurrentVersion == pending.Version;

    private void BeginTextPlacement(object? sender, EventArgs e)
    {
        if (ViewModel is not { } viewer) return;
        var lines = viewer.CommitTextForPlacement();
        if (lines.Count == 0 || viewer.SelectedObject is not { } anchor) return;
        _textToPlace = new(anchor, lines, viewer.Stack?.CurrentVersion);
        PageList.Cursor = Cursors.Cross;
        TransferMessage.Text = "Clique no PDF onde deve ficar o canto superior esquerdo do texto. Esc cancela o movimento.";
        TransferHint.Visibility = Visibility.Visible;
        PageList.Focus();
    }

    private void CancelTextPlacement()
    {
        if (_textToPlace == null) return;
        _textToPlace = null;
        PageList.ClearValue(CursorProperty);
        TransferHint.Visibility = Visibility.Collapsed;
    }

    internal async Task PlaceDraftTextAsync(int pageIndex, Point local)
    {
        if (!TextPlacementIsCurrent() || _textToPlace is not { } pending ||
            ViewModel is not { TransferPageGeometry: { } geometry, PlaceTextAtPoint: { } place } viewer)
        {
            CancelTextPlacement();
            return;
        }
        if (viewer.GetPageModel(pageIndex) is not { } original)
        {
            TransferMessage.Text = "A página ainda está carregando. Clique novamente para posicionar o texto.";
            return;
        }
        PageModel target;
        ModelMatrix transform;
        try
        {
            (target, transform) = geometry(original);
        }
        catch (Exception error) when (error is InvalidOperationException or System.IO.InvalidDataException)
        {
            TransferMessage.Text = error.Message;
            return;
        }
        var point = transform.Transform(local.X / viewer.Zoom, original.HeightPt - local.Y / viewer.Zoom);
        var position = viewer.PositionOnScreen(new(point.X, point.Y, 0, 0), target);
        CancelTextPlacement();
        await place(viewer, pending.Lines, target.PageIndex + 1, new(position.X, position.Y));
    }

    private ImageSource? _grabSurface;
    private DrawingImage? _transferArtwork;
    private ModelBounds _transferBounds;
    private PdfPageViewModel? _transferSurface;
    private ModelMatrix _sourceToRevision;
    private ModelMatrix _targetToRevision;
    private PageModel? _transferTarget;

    private void HideTextTransfer()
    {
        if (_transferSurface != null) _transferSurface.TransferPreview = null;
        _transferSurface = null;
        _transferTarget = null;
    }

    private bool ShowTextTransfer(PdfViewerViewModel viewer, PdfPageViewModel surface, Point local)
    {
        if (viewer.TransferPageGeometry is not { } geometry ||
            viewer.GetPageModel(_dragSourcePage) is not { } source ||
            viewer.GetPageModel(surface.PageIndex) is not { } target) return false;
        if (_transferArtwork == null)
        {
            var lines = viewer.MovableTextLines(source);
            if (lines.Count == 0) return false;
            _transferArtwork = DrawDraggedLines(lines, source, viewer, _grabSurface ?? viewer.Pages[_dragSourcePage].Image, out _transferBounds);
        }
        if (surface != _transferSurface)
        {
            HideTextTransfer();
            try
            {
                (_, _sourceToRevision) = geometry(source);
                (_transferTarget, _targetToRevision) = geometry(target);
            }
            catch (InvalidOperationException) { return false; } // A page removed in the organizer can still be on screen.
            _transferSurface = surface;
        }
        var box = _sourceToRevision.TransformBounds(_transferBounds);
        var grab = _sourceToRevision.Transform(_moveStart.X / _grabZoom, source.HeightPt - _moveStart.Y / _grabZoom);
        var drop = _targetToRevision.Transform(local.X / viewer.Zoom, target.HeightPt - local.Y / viewer.Zoom);
        var center = viewer.TextTransferCenter(box, _transferTarget!, drop.X - grab.X, drop.Y - grab.Y);
        if (center is null || !_targetToRevision.TryInvert(out var fromRevision))
        {
            surface.TransferPreview = null;
            return false;
        }
        // DrawingImage starts at the top left of the selected lines. The PDF models use Y upwards.
        var m = new ModelMatrix(1, 0, 0, -1, _transferBounds.Left, _transferBounds.Top)
            .Multiply(_sourceToRevision)
            .Multiply(ModelMatrix.Translation(center.Value.X - box.CenterX, center.Value.Y - box.CenterY))
            .Multiply(fromRevision)
            .Multiply(new ModelMatrix(viewer.Zoom, 0, 0, -viewer.Zoom, 0, target.HeightPt * viewer.Zoom));
        var placement = new MatrixTransform(m.A, m.B, m.C, m.D, m.E, m.F);
        placement.Freeze();
        surface.TransferPreview = new(_transferArtwork, placement) { DropPoint = new(drop.X, drop.Y) };
        return true;
    }

    private static DrawingImage DrawDraggedLines(IReadOnlyList<TextObject> lines, PageModel page,PdfViewerViewModel viewer, ImageSource? surface,
        out ModelBounds bounds)
    {
        var drawing = new DrawingGroup();
        bounds = ModelBounds.Empty;
        using (var dc = drawing.Open())
        {
            Point ToDrawing(ModelPoint p) => new(p.X, page.HeightPt - p.Y);
            foreach (var line in lines)
            {
                var quad = viewer.DisplayTextQuad(line);
                var box = quad.Bounds;
                if (box.IsEmpty) continue;
                bounds = bounds.Union(box);
                var polygon = new StreamGeometry();
                using (var shape = polygon.Open())
                {
                    shape.BeginFigure(ToDrawing(quad.P0), true, true);
                    shape.PolyLineTo([ToDrawing(quad.P1), ToDrawing(quad.P2), ToDrawing(quad.P3)], true, false);
                }
                Brush fill = surface == null ? Brushes.LightSteelBlue : new ImageBrush(surface)
                {
                    Viewbox = new Rect(box.Left / page.WidthPt, (page.HeightPt - box.Top) / page.HeightPt,
                        box.Width / page.WidthPt, box.Height / page.HeightPt),
                    ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.Fill
                };
                dc.DrawGeometry(fill, null, polygon);
            }
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
