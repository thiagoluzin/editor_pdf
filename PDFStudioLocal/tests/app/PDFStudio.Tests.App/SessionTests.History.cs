using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using PDFStudio.App.Services;
using PDFStudio.App.ViewModels;
using PDFStudio.UI.Viewing;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task DocumentPreferencesApplyOnConfirmationAndKeepTabRestorationIndependent() => Sta(async () =>
    {
        var directory = Directory.CreateTempSubdirectory("pdfstudio-document-preferences-");
        try
        {
            var path = Path.Combine(directory.FullName, "history.json");
            File.WriteAllText(path, """{"RecentLimit":999,"RecoveryInterval":"oops","SingleKeyTools":true}""");
            var history = new DocumentHistory(path);
            Assert.Equal(24, history.Read().RecentCount);
            Assert.Equal(60, history.Read().RecoverySeconds);
            Assert.True(history.Read().SingleKeyTools);
            await using var f = new Fixture(history);
            await f.Open();
            await f.Vm.OpenInNewTabAsync(f.Other);
            f.Vm.RememberOpenTabs(f.Other);
            using var services = new ServiceCollection().BuildServiceProvider();
            var main = new MainWindow(f.Vm, services) { Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                main.Show();
                f.Vm.ShowHomeViewCommand.Execute(null);
                void Edit(Action<DocumentPreferencesWindow> interact)
                {
                    Exception? error = null;
                    main.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        var dialog = main.OwnedWindows.OfType<DocumentPreferencesWindow>().Single();
                        try { interact(dialog); }
                        catch (Exception ex) { error = ex; }
                        finally { if (dialog.IsVisible) dialog.Close(); }
                    }));
                    main.DocumentPreferencesMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                }
                Edit(d => { d.RecentCount.Text = "0"; });
                Assert.Equal(2, history.Read().Recent.Count);
                Edit(d =>
                {
                    d.SizeToContent = SizeToContent.Manual;
                    d.Width = d.MinWidth;
                    d.Height = d.MinHeight;
                    d.UpdateLayout();
                    var buttonBottom = d.SavePreferences.TranslatePoint(
                        new Point(d.SavePreferences.ActualWidth, d.SavePreferences.ActualHeight), (UIElement)d.Content);
                    Assert.InRange(buttonBottom.X, 1, ((FrameworkElement)d.Content).ActualWidth);
                    Assert.InRange(buttonBottom.Y, 1, ((FrameworkElement)d.Content).ActualHeight);
                    d.RecoverySeconds.Text = "0";
                    d.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(d.IsVisible);
                    Assert.Equal(Visibility.Visible, d.ValidationMessage.Visibility);
                    d.RecentCount.Text = "50";
                    d.RecoverySeconds.Text = "2";
                    d.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                for (int i = 0; i < 54; i++)
                    history.Opened(new DocumentView(Path.Combine(directory.FullName, $"{i}.pdf"), 1, 1, PdfZoomMode.Free));
                Edit(d =>
                {
                    Assert.Equal("50", d.RecentCount.Text);
                    Assert.Equal("2", d.RecoverySeconds.Text);
                    d.RecentCount.Text = "8";
                    // A second editor window independently changed the recovery interval.
                    Assert.True(new DocumentHistory(path).SetDocumentPreferences(null, 7));
                    d.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                Assert.Equal(8, main.HomeRecentFiles.Items.Count);
                Assert.Equal("53.pdf", Path.GetFileName(history.Read().Recent[0].Path));
                Edit(d => { d.RecentCount.Text = "0"; d.SavePreferences.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); });
                Assert.Equal(Visibility.Collapsed, main.HomeHistory.Visibility);
                history.Opened(new DocumentView(f.Source, 1, 1, PdfZoomMode.Free));
                var reopened = new DocumentHistory(path).Read();
                Assert.Empty(reopened.Recent);
                Assert.Equal(7, reopened.RecoverySeconds);
                Assert.Equal(new[] { f.Source, f.Other }, reopened.Tabs.Select(v => v.Path));
                Assert.Equal(f.Other, reopened.Selected);
            }
            finally { main.Close(); }
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task HomeShowsRecentFilesAndOpensTheExistingTabAndHonorsHistoryPrivacy() => Sta(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-historico-inicio-");
        try
        {
            var history = new DocumentHistory(Path.Combine(dir.FullName, "recentes.json"));
            using var f = new Fixture(history);
            await f.Open();
            await f.Vm.OpenInNewTabAsync(f.Other);
            using var services = new ServiceCollection().BuildServiceProvider();
            var main = new MainWindow(f.Vm, services) { Width = 500, Height = 500, Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                main.Show();
                f.Vm.ShowHomeViewCommand.Execute(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var files = Descendants<Button>(main.HomeRecentFiles).ToArray();
                Assert.Equal(new[] { f.Other, f.Source }, files.Select(b => (string)b.Tag).ToArray());
                files[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(f.Source, f.Vm.Viewer!.FilePath);
                Assert.True(f.Vm.IsDocumentViewActive);
                Assert.Equal(2, f.Vm.Tabs.Count);
                history.SetEnabled(false);
                f.Vm.ShowHomeViewCommand.Execute(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Empty(main.HomeRecentFiles.Items);
                Assert.Equal(Visibility.Collapsed, main.HomeHistory.Visibility);
            }
            finally { main.Close(); }
        }
        finally { dir.Delete(true); }
    });

    [Fact]
    public Task PreviousAndNextViewsRestoreZoomPageAndOffsetsAcrossSaveAndClearForwardOnBranch() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.DisplayMode = PdfPageDisplay.Single;
        viewer.SetZoom(2);
        viewer.UpdateViewport(214, 420, 640, 139);
        viewer.RestoreNavigationHistory(null);
        Assert.False(viewer.PreviousViewCommand.CanExecute(null));
        double left = -1, top = -1;
        viewer.ScrollToHorizontalOffsetRequested += (_, offset) => left = offset;
        viewer.ScrollToOffsetRequested += (_, offset) => top = offset;
        viewer.GoToPage(3);
        viewer.PreviousViewCommand.Execute(null);
        Assert.Equal(1, viewer.CurrentPage);
        Assert.Equal(2, viewer.Zoom);
        Assert.Equal(214, top, 2);
        Assert.Equal(139, left, 2);
        viewer.NextViewCommand.Execute(null);
        Assert.Equal(3, viewer.CurrentPage);
        f.Vm.NewBookmarkTitle = "Fim";
        f.Vm.AddBookmarkCommand.Execute(null);
        await f.Vm.SaveCommand.ExecuteAsync(null);
        viewer = f.Vm.Viewer!;
        viewer.PreviousViewCommand.Execute(null);
        Assert.Equal(1, viewer.CurrentPage);
        Assert.True(viewer.NextViewCommand.CanExecute(null));
        viewer.FitWidth();
        Assert.False(viewer.NextViewCommand.CanExecute(null));
        viewer.PreviousViewCommand.Execute(null);
        Assert.Equal(PdfZoomMode.Free, viewer.ZoomMode);
        Assert.Equal(2, viewer.Zoom);
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task FitPageWidthAndHeightFollowTheSelectedPageInAMixedSizeDocument() => Sta(async () =>
    {
        using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        pdf.AddPage(400, 600);
        pdf.AddPage(1600, 800);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        var viewer = f.Vm.Viewer!;
        viewer.UpdateViewport(0, 500, 900);
        f.Vm.FitPageCommand.Execute(null);
        Assert.Equal(484.0 / 600, viewer.Zoom, 5);
        viewer.GoToPage(2);
        Assert.Equal(884.0 / 1600, viewer.Zoom, 5);
        f.Vm.FitHeightCommand.Execute(null);
        Assert.Equal(484.0 / 800, viewer.Zoom, 5);
        viewer.GoToFirstPage();
        Assert.Equal(484.0 / 600, viewer.Zoom, 5);
        f.Vm.FitWidthCommand.Execute(null);
        Assert.Equal(884.0 / 400, viewer.Zoom, 5);
        viewer.UpdateViewport(0, 700, 600);
        Assert.Equal(584.0 / 400, viewer.Zoom, 5);
    });

    [Fact]
    public Task RecentDocumentsRestoreBothTabsWithTheirPagesZoomAndSelection() => Sta(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("pdfstudio-historico-");
        var file = Path.Combine(dir.FullName, "historico.json");
        var history = new DocumentHistory(file);
        using var f = new Fixture(history);
        await f.Open();
        f.Vm.Viewer!.SetZoom(1.4);
        f.Vm.Viewer.GoToPage(3);
        Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
        f.Vm.Viewer!.FitPage();
        f.Vm.RememberOpenTabs(f.Source);
        await f.Vm.DisposeAsync();
        var onDisk = new DocumentHistory(file);
        Assert.False(onDisk.Read().RestoreAtStartup);
        onDisk.RestoreOnStart(true);
        var saved = onDisk.Read();
        Assert.True(saved.RestoreAtStartup);
        Assert.Equal(new[] { f.Other, f.Source }, saved.Recent.Select(r => r.Path));
        Assert.Equal(3, saved.Tabs[0].Page);
        using var next = new Fixture(onDisk);
        await next.Vm.RestoreOpenTabsAsync(saved);
        Assert.Equal(2, next.Vm.Tabs.Count);
        Assert.Equal(f.Source, next.Vm.Viewer!.FilePath);
        Assert.Equal(3, next.Vm.Viewer.CurrentPage);
        Assert.Equal(1.4, next.Vm.Viewer.Zoom, 5);
        next.Vm.ActiveTab = next.Vm.Tabs[1];
        Assert.Equal(PdfZoomMode.FitPage, next.Vm.Viewer!.ZoomMode);
        await next.Vm.RestoreOpenTabsAsync(saved);
        Assert.Equal(2, next.Vm.Tabs.Count);
        onDisk.SetEnabled(false);
        next.Vm.RememberOpenTabs();
        Assert.Empty(history.Read().Recent);
        Assert.Empty(history.Read().Tabs);
        Assert.False(history.Read().RestoreAtStartup);
        Assert.DoesNotContain(f.Source, File.ReadAllText(file));
        File.Delete(file);
        dir.Delete();
    });
}
