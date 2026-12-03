using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PDFStudio.UI.Viewing;

public partial class PdfViewerControl
{
    private PageOverviewWindow? _overview;

    public void ShowOverview()
    {
        if (ViewModel is null || Window.GetWindow(this) is not { } owner) return;
        if (_overview is { } current) { current.Activate(); return; }
        _overview = new PageOverviewWindow(this) { Owner = owner };
        _overview.Closed += (_, _) => _overview = null;
        _overview.Show();
    }

    internal (Border Page, Rect Visible, int Number, double Zoom)? OverviewState()
    {
        if (ViewModel is not { } viewer || viewer.CurrentPage < 1 || viewer.CurrentPage > viewer.Pages.Count ||
            ScrollViewer is not { ViewportWidth: > 0, ViewportHeight: > 0 } scroll ||
            RealizedImage(viewer.Pages[viewer.CurrentPage - 1]) is not { } image) return null;
        DependencyObject? element = image;
        while (element is not null && element is not Border) element = VisualTreeHelper.GetParent(element);
        if (element is not Border { ActualWidth: > 0, ActualHeight: > 0 } paper) return null;
        var origin = scroll.TranslatePoint(default, paper);
        var visible = Rect.Intersect(new Rect(origin, new Size(scroll.ViewportWidth, scroll.ViewportHeight)),
            new Rect(paper.RenderSize));
        if (!visible.IsEmpty) visible.Scale(1 / paper.ActualWidth, 1 / paper.ActualHeight);
        return (paper, visible, viewer.CurrentPage, viewer.Zoom);
    }

    internal void PanOverview(Point center)
    {
        if (OverviewState() is not { } state || ScrollViewer is not { } scroll) return;
        var paper = state.Page;
        static double Project(double value, double length, double viewport)
        {
            double half = Math.Min(length, viewport) / 2;
            return Math.Clamp(value * length, half, length - half);
        }
        var target = paper.TranslatePoint(new Point(Project(center.X, paper.ActualWidth, scroll.ViewportWidth),
            Project(center.Y, paper.ActualHeight, scroll.ViewportHeight)), scroll);
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + target.X - scroll.ViewportWidth / 2);
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + target.Y - scroll.ViewportHeight / 2);
    }

    internal void ZoomOverview(double factor)
    {
        if (OverviewState() is not { } state || state.Visible.IsEmpty || ScrollViewer is not { } scroll ||
            ViewModel is not { } viewer || FindPageImage(state.Page) is not { DataContext: PdfPageViewModel page } image) return;
        var middle = new Point((state.Visible.Left + state.Visible.Width / 2) * state.Page.ActualWidth,
            (state.Visible.Top + state.Visible.Height / 2) * state.Page.ActualHeight);
        var local = state.Page.TranslatePoint(middle, image);
        ZoomPageAt(state.Page.TranslatePoint(middle, this), viewer.Zoom * factor, viewer, page, scroll,
            local.X / image.ActualWidth, local.Y / image.ActualHeight, false);
    }
}
