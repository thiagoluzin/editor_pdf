using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ViewerLoadedBeforeOpeningFollowsNavigationAndDetachesOldDocument() => Sta(async () =>
    {
        using var first = new Fixture();
        using var second = new Fixture();
        var panel = new PdfViewerControl();
        var host = new Window
        {
            Content = panel, Width = 650, Height = 450,
            Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false
        };
        try
        {
            host.Show();
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await first.Open();
            panel.DataContext = first.Vm.Viewer;
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var list = Assert.IsType<ListBox>(panel.FindName("PageList"));
            var scroll = FindScrollViewer(list);
            Assert.NotNull(scroll);
            Assert.True(scroll.ScrollableHeight > scroll.ViewportHeight);
            Assert.Equal(0, scroll.VerticalOffset);

            first.Vm.Viewer!.ScrollToPage(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(scroll.VerticalOffset > scroll.ViewportHeight,
                "Opening after Loaded must connect model navigation to the actual ScrollViewer.");

            await second.Open();
            panel.DataContext = second.Vm.Viewer;
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, scroll.VerticalOffset);
            second.Vm.Viewer!.ScrollToPage(2);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var offset = scroll.VerticalOffset;
            Assert.True(offset > scroll.ViewportHeight);
            first.Vm.Viewer.ScrollToPage(0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(offset, scroll.VerticalOffset);
            second.Vm.Viewer.ScrollToPage(0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, scroll.VerticalOffset);
        }
        finally { host.Close(); }
    });

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }
}
