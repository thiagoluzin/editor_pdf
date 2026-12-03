using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PDFStudio.Rendering;

namespace PDFStudio.UI.Viewing;

/// <summary>Virtualizes facing rows using their measured PDF page sizes, including rows not yet visited.</summary>
public sealed class PageSpreadPanel : VirtualRowsPanel
{
    public static readonly DependencyProperty DocumentLayoutProperty = DependencyProperty.Register(nameof(DocumentLayout), typeof(PageLayout),
        typeof(PageSpreadPanel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public PageLayout? DocumentLayout { get => (PageLayout?)GetValue(DocumentLayoutProperty); set => SetValue(DocumentLayoutProperty, value); }
    protected override Size ContentSize(Size available, int count) => DocumentLayout is { } layout && DataContext is PdfViewerViewModel viewer ?
        new Size(layout.MaxSpreadWidth + viewer.PageMargin.Right * 2, layout.TotalHeight) : default;
    protected override (int First, int Last) VisibleItems(double top, double height)
    {
        if (DocumentLayout is not { PageCount: > 0 } layout || DataContext is not PdfViewerViewModel viewer) return (0, -1);
        int Row(int page) => (page + (viewer.ShowCoverPage ? 1 : 0)) / 2;
        return (Row(layout.GetPageAt(top)) - 1, Row(layout.GetPageAt(top + height)) + 1);
    }
    protected override Rect ItemBounds(int index, Size size, double width)
    {
        if (DataContext is not PdfViewerViewModel viewer || (uint)index >= viewer.DisplayedSpreads.Count || DocumentLayout is not { } layout) return Rect.Empty;
        var row = viewer.DisplayedSpreads[index];
        if ((row.Left ?? row.Right) is not { } page || page.PageIndex >= layout.PageCount) return Rect.Empty;
        return new Rect((Math.Max(ExtentWidth, width) - size.Width) / 2, layout.GetPageTop(page.PageIndex), size.Width, size.Height);
    }
}

public abstract class VirtualRowsPanel : VirtualizingPanel, IScrollInfo
{
    protected abstract Size ContentSize(Size available, int count);
    protected abstract (int First, int Last) VisibleItems(double top, double height);
    protected abstract Rect ItemBounds(int index, Size desired, double width);
    private Size _extent, _viewport;
    private Point _offset;
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public ScrollViewer? ScrollOwner { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;

    protected override Size MeasureOverride(Size available)
    {
        if (ItemsControl.GetItemsOwner(this) is not { } owner) return default;
        var extent = ContentSize(available, owner.Items.Count);
        var viewport = new Size(double.IsFinite(available.Width) ? available.Width : extent.Width,
            double.IsFinite(available.Height) ? available.Height : extent.Height);
        var offset = new Point(Math.Clamp(_offset.X, 0, Math.Max(0, extent.Width - viewport.Width)),
            Math.Clamp(_offset.Y, 0, Math.Max(0, extent.Height - viewport.Height)));
        if (_extent != extent || _viewport != viewport || _offset != offset)
        {
            _extent = extent; _viewport = viewport; _offset = offset;
            ScrollOwner?.InvalidateScrollInfo();
        }
        var range = VisibleItems(offset.Y, viewport.Height);
        int first = Math.Max(0, range.First);
        int last = Math.Min(owner.Items.Count - 1, range.Last);
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            int row = generator.IndexFromGeneratorPosition(position);
            if (row >= first && row <= last) continue;
            if (generator is IRecyclingItemContainerGenerator recycling) recycling.Recycle(position, 1);
            else generator.Remove(position, 1);
            RemoveInternalChildRange(i, 1);
        }
        if (first <= last)
        {
            var start = generator.GeneratorPositionFromIndex(first);
            int childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
            using (generator.StartAt(start, GeneratorDirection.Forward, true))
                for (int row = first; row <= last; row++, childIndex++)
                {
                    var child = (UIElement)generator.GenerateNext(out bool isNew);
                    if (isNew || childIndex >= children.Count || children[childIndex] != child)
                    {
                        int previous = children.IndexOf(child);
                        if (previous >= 0) RemoveInternalChildRange(previous, 1);
                        if (childIndex == children.Count) AddInternalChild(child);
                        else InsertInternalChild(childIndex, child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                }
        }
        return viewport;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var bounds = ItemBounds(ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)), child.DesiredSize, finalSize.Width);
            if (bounds.IsEmpty) continue;
            bounds.Offset(-HorizontalOffset, -VerticalOffset);
            child.Arrange(bounds);
        }
        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset && InternalChildren.Count > 0) RemoveInternalChildRange(0, InternalChildren.Count);
        else if (args.ItemUICount > 0 && args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move)
            RemoveInternalChildRange(args.Action == NotifyCollectionChangedAction.Move ? args.OldPosition.Index : args.Position.Index, args.ItemUICount);
        InvalidateMeasure();
    }
    protected override void BringIndexIntoView(int index)
    {
        if (index < 0) return;
        var box = ItemBounds(index, default, ViewportWidth);
        if (box.IsEmpty) return;
        if (box.Top < VerticalOffset) SetVerticalOffset(box.Top);
        else if (box.Bottom > VerticalOffset + ViewportHeight) SetVerticalOffset(box.Bottom - ViewportHeight);
    }
    public void SetVerticalOffset(double value) => SetOffset(HorizontalOffset, value);
    public void SetHorizontalOffset(double value) => SetOffset(value, VerticalOffset);
    private void SetOffset(double x, double y)
    {
        var next = new Point(Math.Clamp(x, 0, Math.Max(0, ExtentWidth - ViewportWidth)), Math.Clamp(y, 0, Math.Max(0, ExtentHeight - ViewportHeight)));
        if (next == _offset) return;
        _offset = next;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }
    public void LineUp() => SetVerticalOffset(VerticalOffset - 16);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 16);
    public void LineLeft() => SetHorizontalOffset(HorizontalOffset - 16);
    public void LineRight() => SetHorizontalOffset(HorizontalOffset + 16);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - WheelStep(ViewportHeight));
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + WheelStep(ViewportHeight));
    public void MouseWheelLeft() => SetHorizontalOffset(HorizontalOffset - WheelStep(ViewportWidth));
    public void MouseWheelRight() => SetHorizontalOffset(HorizontalOffset + WheelStep(ViewportWidth));
    private static double WheelStep(double dimension) => SystemParameters.WheelScrollLines < 0 ? dimension : 16 * SystemParameters.WheelScrollLines;
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void PageLeft() => SetHorizontalOffset(HorizontalOffset - ViewportWidth);
    public void PageRight() => SetHorizontalOffset(HorizontalOffset + ViewportWidth);
    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (rectangle.IsEmpty || !IsAncestorOf(visual)) return Rect.Empty;
        var box = visual.TransformToAncestor(this).TransformBounds(rectangle);
        double dx = box.Left < 0 ? box.Left : Math.Max(0, box.Right - ViewportWidth);
        double dy = box.Top < 0 ? box.Top : Math.Max(0, box.Bottom - ViewportHeight);
        SetOffset(HorizontalOffset + dx, VerticalOffset + dy);
        box.Offset(-dx, -dy);
        return Rect.Intersect(box, new Rect(_viewport));
    }
}
