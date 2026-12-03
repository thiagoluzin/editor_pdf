using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using PDFStudio.Core.Editing.Commands;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private ObjectSelectionAdorner? _objectGroup;
    private Point? _objectDragStart;
    private bool _committingGroup;

    public IReadOnlySet<string> SelectedLayoutObjectIds()
    {
        if (_objectGroup is { } group) return group.Selection.Select(item => item.Id).ToHashSet();
        var selection = new HashSet<string>();
        if ((ViewModel?.SelectedObjectId ?? ViewModel?.SelectedImageId) is { } id) selection.Add(id);
        return selection;
    }

    internal bool PickObjectGroup(Image image, Point position, bool toggle)
    {
        if (ViewModel is not { IsEditMode: true, Stack: { } stack } viewer ||
            image.DataContext is not PdfPageViewModel sheet || viewer.GetPageModel(sheet.PageIndex) is not { } page)
            return false;
        if (_objectGroup is { } prior && prior.PageImage != image) ClearObjectGroup();
        if (!toggle && _objectGroup is null && page.VectorPaths.Count == 0) return false;
        var hit = viewer.HitTestPageObject(sheet.PageIndex, position.X, position.Y);
        string? id = hit.Text?.Id ?? hit.Image?.Id;
        var point = new ModelPoint(position.X / viewer.Zoom, page.HeightPt - position.Y / viewer.Zoom);
        VectorPath? drawing = null;
        if (hit.Text?.IsInserted != true && hit.Image?.IsInserted != true)
        {
            drawing = page.VectorPaths.LastOrDefault(path => VectorOutlineHitTester.Contains(path, point, 3 / viewer.Zoom)
                && PageLayoutItem.CanMoveDrawing(path));
            if (drawing?.Source is { } source && (id is null || PaintedAfter(page, source,
                    hit.Text?.SourceStreamId ?? hit.Image!.SourceStreamId, hit.Text?.FormPath ?? hit.Image!.FormPath,
                    hit.Text?.OperatorRange ?? hit.Image!.Range))) id = drawing.Id;
            else drawing = null;
        }
        if (!toggle && _objectGroup is null && drawing is null) return false;
        var items = viewer.MovablePageObjects(page);
        var item = items.FirstOrDefault(i => i.Id == id);
        if (item is null) { ClearObjectGroup(); return toggle; }
        if (!toggle && _objectGroup is { } active && active.Selection.All(i => i.Id != id)) ClearObjectGroup();
        if (toggle || _objectGroup is null && drawing is not null)
        {
            if (_objectGroup is null)
            {
                if (AdornerLayer.GetAdornerLayer(image) is not { } layer) return false;
                _objectGroup = new ObjectSelectionAdorner(image, page, viewer) { IsHitTestVisible = false };
                layer.Add(_objectGroup);
                image.Unloaded += GroupImageUnloaded;
                image.DataContextChanged += GroupImageRecycled;
                stack.Changed += GroupHistoryChanged;
                var previous = viewer.SelectedObjectId ?? viewer.SelectedImageId;
                if (toggle && items.FirstOrDefault(i => i.Id == previous) is { } existing)
                    _objectGroup.Selection.Add(existing);
                viewer.ClearObjectSelection();
            }
            if (_objectGroup.Selection.RemoveAll(i => i.Id == item.Id) == 0) _objectGroup.Selection.Add(item);
            if (_objectGroup.Selection.Count == 0) ClearObjectGroup();
            else
            {
                int count = _objectGroup.Selection.Count;
                Announce(count == 1 ? "Um objeto selecionado." : $"{count} objetos selecionados.", "object-selection");
                _objectGroup.InvalidateVisual();
            }
            if (toggle) return true;
        }
        if (_objectGroup is null) return false;
        _objectDragStart = position;
        return true;
    }

    private static bool PaintedAfter(PageModel page, VectorPaintSource drawing, string stream,
        IReadOnlyList<FormInvocation> forms, OperatorRange range)
    {
        if (!range.IsValid) return false;
        // Each Form is painted at its parent's Do operator. Only offsets in the same stream are comparable.
        int RootIndex(string id)
        {
            for (int i = 0; i < page.ContentStreamIds.Count; i++)
            {
                string root = page.ContentStreamIds[i];
                if (id == root || id.StartsWith(root + "/", StringComparison.Ordinal)) return i;
            }
            return -1;
        }
        int first = RootIndex(drawing.StreamId), second = RootIndex(stream);
        if (first < 0 || second < 0) return false;
        if (first != second) return first > second;
        int depth = 0;
        while (depth < drawing.FormPath.Count && depth < forms.Count &&
               drawing.FormPath[depth].Range == forms[depth].Range) depth++;
        long a = depth < drawing.FormPath.Count ? drawing.FormPath[depth].Range.Start : drawing.Range.Start;
        long b = depth < forms.Count ? forms[depth].Range.Start : range.Start;
        return a > b;
    }

    internal void PreviewObjectGroup(Point position)
    {
        if (_objectGroup is not { } group || _objectDragStart is not { } start) return;
        Vector drag = position - start;
        if (Math.Abs(drag.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(drag.Y) < SystemParameters.MinimumVerticalDragDistance) group.Offset = default;
        else group.Offset = group.Clamp(drag.X / group.Viewer.Zoom, -drag.Y / group.Viewer.Zoom, snap: true);
        group.InvalidateVisual();
    }

    internal void FinishObjectGroup(bool apply)
    {
        if (_objectGroup is not { } group || _objectDragStart is null) return;
        _objectDragStart = null;
        if (Mouse.Captured == PageList) PageList.ReleaseMouseCapture();
        var delta = group.Offset;
        group.Offset = default;
        if (apply) MoveObjectGroup(group, delta);
        group.InvalidateVisual();
    }

    private void MoveObjectGroup(ObjectSelectionAdorner group, ModelPoint delta)
    {
        if (delta == default || !ReferenceEquals(group.Viewer, ViewModel) || !group.Viewer.IsEditMode ||
            group.Viewer.GetPageModel(group.Page.PageIndex) != group.Page) return;
        _committingGroup = true;
        try { group.Viewer.MovePageObjects(group.Selection, delta); }
        finally { _committingGroup = false; }
    }

    internal bool GroupKey(Key key, ModifierKeys modifiers)
    {
        if (_objectGroup is not { } group) return false;
        if (key == Key.Escape) { ClearObjectGroup(); return true; }
        if (key == Key.Tab) { ClearObjectGroup(); return false; }
        if (_objectDragStart.HasValue || modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return false;
        int n = modifiers == ModifierKeys.Shift ? 10 : 1;
        var screen = key switch
        {
            Key.Left => new ModelPoint(-n, 0), Key.Right => new ModelPoint(n, 0),
            Key.Down => new ModelPoint(0, n), Key.Up => new ModelPoint(0, -n), _ => default
        };
        if (screen == default) return false;
        var (right, down) = group.Viewer.ScreenDeltaToPage(screen.X, screen.Y);
        MoveObjectGroup(group, group.Clamp(right, -down, snap: false));
        group.InvalidateVisual();
        return true;
    }

    private void GroupHistoryChanged(object? sender, EventArgs e) { if (!_committingGroup) ClearObjectGroup(); }
    private void GroupImageUnloaded(object sender, RoutedEventArgs e) => ClearObjectGroup();
    private void GroupImageRecycled(object sender, DependencyPropertyChangedEventArgs e) => ClearObjectGroup();
    private void ClearObjectGroup()
    {
        if (_objectGroup is not { } group) return;
        FinishObjectGroup(false);
        _objectGroup = null;
        group.PageImage.Unloaded -= GroupImageUnloaded;
        group.PageImage.DataContextChanged -= GroupImageRecycled;
        if (group.Viewer.Stack is { } stack) stack.Changed -= GroupHistoryChanged;
        PageList.ClearValue(AutomationProperties.ItemStatusProperty);
        if (VisualTreeHelper.GetParent(group) is AdornerLayer layer) layer.Remove(group);
    }

    private sealed class ObjectSelectionAdorner(Image image, PageModel page, PdfViewerViewModel viewer) : Adorner(image)
    {
        internal Image PageImage { get; } = image;
        internal PageModel Page { get; } = page;
        internal PdfViewerViewModel Viewer { get; } = viewer;
        internal List<PageLayoutItem> Selection { get; } = [];
        internal ModelPoint Offset { get; set; }

        internal ModelPoint Clamp(double x, double y, bool snap)
        {
            var bounds = ModelBounds.FromEdges(Selection.Min(i => i.Bounds.Left), Selection.Min(i => i.Bounds.Bottom),
                Selection.Max(i => i.Bounds.Right), Selection.Max(i => i.Bounds.Top));
            if (snap)
            {
                var placed = Viewer.SnapPlacement(bounds.Offset(x, y), Page.HeightPt);
                x = placed.Left - bounds.Left;
                y = placed.Bottom - bounds.Bottom;
            }
            return new(Math.Clamp(x, Math.Min(0, -bounds.Left), Math.Max(0, Page.WidthPt - bounds.Right)),
                Math.Clamp(y, Math.Min(0, -bounds.Bottom), Math.Max(0, Page.HeightPt - bounds.Top)));
        }

        protected override void OnRender(DrawingContext drawing)
        {
            double zoom = Viewer.Zoom;
            var pen = new Pen(Brushes.DarkOrange, 2);
            foreach (var item in Selection)
            {
                var b = item.Bounds;
                var rect = new Rect((b.Left + Offset.X) * zoom, (Page.HeightPt - b.Top - Offset.Y) * zoom,
                    Math.Max(2, b.Width * zoom), Math.Max(2, b.Height * zoom));
                if (Offset != default && PageImage.Source is { } bitmap)
                {
                    var brush = new ImageBrush(bitmap) { Viewbox = new Rect(b.Left / Page.WidthPt,
                        (Page.HeightPt - b.Top) / Page.HeightPt, b.Width / Page.WidthPt, b.Height / Page.HeightPt),
                        Stretch = Stretch.Fill, Opacity = 0.8 };
                    if (b.Width > 0 && b.Height > 0) drawing.DrawRectangle(brush, null, rect);
                }
                drawing.DrawRectangle(null, pen, rect);
            }
        }
    }
}
