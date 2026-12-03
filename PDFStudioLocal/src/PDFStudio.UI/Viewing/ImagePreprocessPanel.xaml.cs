using System.Windows.Controls;

namespace PDFStudio.UI.Viewing;

/// <summary>
/// Painel de preview lado a lado (antes/depois) do pré-processamento — S18.
/// Sem lógica: o contrato proíbe regra de negócio em code-behind.
/// </summary>
public partial class ImagePreprocessPanel : UserControl
{
    public ImagePreprocessPanel()
    {
        InitializeComponent();
    }

    private void SyncPreview(object sender, ScrollChangedEventArgs e)
    {
        if (ActualPixels?.IsChecked != true || BeforeScroll is null || AfterScroll is null) return;
        var from = (ScrollViewer)sender;
        var to = from == BeforeScroll ? AfterScroll : BeforeScroll;
        if (e.ExtentWidthChange != 0 || e.ExtentHeightChange != 0)
        {
            // When a new treatment finishes, restore its viewport from the original.
            if (from != AfterScroll) return;
            (from, to) = (to, from);
        }
        else if (e.HorizontalChange == 0 && e.VerticalChange == 0) return;
        if (from.ScrollableWidth > 0 && to.ScrollableWidth > 0)
        {
            double left = from.HorizontalOffset / from.ScrollableWidth * to.ScrollableWidth;
            if (Math.Abs(to.HorizontalOffset - left) > .5) to.ScrollToHorizontalOffset(left);
        }
        if (from.ScrollableHeight > 0 && to.ScrollableHeight > 0)
        {
            double top = from.VerticalOffset / from.ScrollableHeight * to.ScrollableHeight;
            if (Math.Abs(to.VerticalOffset - top) > .5) to.ScrollToVerticalOffset(top);
        }
    }
}
