using System.Windows;

namespace PDFStudio.UI.Viewing;

public sealed class ThumbnailGridPanel : VirtualRowsPanel
{
    private double Scale => (double)GetValue(ThumbnailsPanel.GridScaleProperty);
    private double WidthPerPage => 150 * Scale;
    private double HeightPerPage => 45 + 147 * Scale;
    private int _columns = 1;
    private int _requested = -1;

    protected override Size ContentSize(Size available, int count)
    {
        double width = double.IsFinite(available.Width) ? available.Width : WidthPerPage;
        _columns = Math.Max(1, (int)(width / WidthPerPage));
        return new Size(width, Math.Ceiling(count / (double)_columns) * HeightPerPage);
    }

    protected override (int First, int Last) VisibleItems(double top, double height)
    {
        int first = (int)(top / HeightPerPage) * _columns;
        if (_requested != first && DataContext is ThumbnailsViewModel thumbnails)
        {
            _requested = first;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                if (_requested == first && DataContext == thumbnails && IsVisible) thumbnails.PrioritizePage(first);
            }));
        }
        return (first - _columns, ((int)((top + height) / HeightPerPage) + 2) * _columns - 1);
    }

    protected override Rect ItemBounds(int index, Size desired, double width) => index < 0 ? Rect.Empty :
        new Rect(index % _columns * width / _columns, index / _columns * HeightPerPage, width / _columns, HeightPerPage);
}
