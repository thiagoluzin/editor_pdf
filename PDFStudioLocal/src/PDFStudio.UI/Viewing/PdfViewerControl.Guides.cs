using System.Windows;
using System.Windows.Controls;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private sealed record GuideDrag(PdfViewerViewModel Viewer, Image Image, Point Start, bool Vertical,
        IReadOnlyList<PageGuide> Original, PageGuide? Replaced);
    private GuideDrag? _guideDrag;

    internal bool BeginGuideDrag(Image image, Point position, bool shift)
    {
        if (ViewModel is not { ShowGuides: true } viewer) return false;
        bool vertical;
        PageGuide? existing = null;
        if (viewer.ShowRulers && position.X < 16 && position.Y >= 16) vertical = true;
        else if (viewer.ShowRulers && position.Y < 16 && position.X >= 16) vertical = false;
        else
        {
            if (viewer.IsEditMode && !shift) return false;
            double Distance(PageGuide g) => Math.Abs(g.Position * viewer.Zoom - (g.Vertical ? position.X : position.Y));
            existing = viewer.Guides.Where(g => Distance(g) <= 3).OrderBy(Distance).Cast<PageGuide?>().FirstOrDefault();
            if (existing is not { } guide) return false;
            vertical = guide.Vertical;
        }
        _guideDrag = new(viewer, image, position, vertical, viewer.Guides, existing);
        return true;
    }

    internal void PositionGuide(Point position)
    {
        if (_guideDrag is not { } drag) return;
        if ((position - drag.Start).Length < SystemParameters.MinimumHorizontalDragDistance)
        { drag.Viewer.SetGuides(drag.Original); return; }
        var guides = drag.Original.Where(g => g != drag.Replaced).ToList();
        if (new Rect(drag.Image.RenderSize).Contains(position))
        {
            double at = (drag.Vertical ? position.X : position.Y) / drag.Viewer.Zoom;
            guides.Add(new PageGuide(drag.Vertical, at));
        }
        drag.Viewer.SetGuides(guides);
    }

    internal void CancelGuideDrag()
    {
        if (_guideDrag is not { } drag) return;
        _guideDrag = null;
        drag.Viewer.SetGuides(drag.Original);
    }

    internal void FinishGuideDrag(Point position)
    {
        PositionGuide(position);
        _guideDrag = null;
    }
}
