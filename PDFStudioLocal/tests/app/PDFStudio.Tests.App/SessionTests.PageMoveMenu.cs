using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public Task PageMoveMenuUsesOneUndoableCommand(int direction) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var panel = new ThumbnailsPanel { DataContext = f.Vm.Thumbnails };
        var host = new Window { Content = panel, Width = 170, Height = 650,
            Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            var list = Assert.IsType<ListBox>(panel.FindName("ThumbList"));
            list.SelectedIndex = direction < 0 ? 2 : 0;
            var container = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex));
            var menu = container.ContextMenu!;
            menu.PlacementTarget = container;
            menu.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var header = direction < 0 ? "Mover página para cima" : "Mover página para baixo";
            var action = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));
            Assert.NotNull(action.Command);
            Assert.True(action.Command.CanExecute(null));
            action.Command.Execute(null);
            menu.IsOpen = false;
            Assert.Equal(direction < 0 ? new[] { 0, 2, 1 } : new[] { 1, 0, 2 },
                f.Vm.Thumbnails!.Items.Select(item => item.PageIndex));
            Assert.Equal(1, f.Vm.Viewer!.Stack!.UndoCount);
            Assert.True(f.Vm.SaveCommand.CanExecute(null));
            f.Vm.UndoCommand.Execute(null);
            Assert.Equal(new[] { 0, 1, 2 }, f.Vm.Thumbnails.Items.Select(item => item.PageIndex));
        }
        finally { host.Close(); }
    });
}
