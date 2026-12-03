using Microsoft.Extensions.DependencyInjection;
using PDFStudio.App;
using System.Windows;
using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace PDFStudio.Tests.App;

public sealed partial class SessionTests
{
    [Fact]
    public Task ArchiveOpensInAReadOnlyTabUntilEditingIsExplicitlyEnabled() => Sta(async () =>
    {
        await using var f = new Fixture();
        var archive = Path.Combine(f.Folder, "Contrato arquivado.pdf");
        const string xmp = """<rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:id="http://www.aiim.org/pdfa/ns/id/"><rdf:Description rdf:about=""><id:part>2</id:part><id:conformance>B</id:conformance></rdf:Description></rdf:RDF>""";
        PDFStudio.Core.Pdf.PdfXmpPacket.Write(f.Source, archive, xmp, default);
        var bytes = File.ReadAllBytes(archive);
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, Width = 640, Height = 480, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            await f.Vm.OpenFileAsync(archive);
            await f.WaitForAnalysis();
            main.UpdateLayout();
            var viewer = f.Vm.Viewer!;
            Assert.Equal("PDF/A-2b", viewer.ArchiveReadLevel);
            Assert.True(main.ArchiveNavigation.IsVisible);
            Assert.False(main.EditorHeader.IsVisible);
            Assert.True(main.PageArea.IsVisible);
            Assert.Equal(archive, viewer.FilePath);
            Assert.Null(viewer.Stack);
            f.Vm.SelectedValidationProfile = "PDF/A-4";
            main.ValidateArchive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (f.Vm.IsBusy) await Task.Delay(20, timeout.Token);
            Assert.NotEmpty(f.Vm.PdfAStatusText);
            Assert.DoesNotContain("validado pelo veraPDF", f.Vm.PdfAStatusText);
            Assert.DoesNotContain("não verificada", f.Vm.PdfAStatusText);
            Assert.True(f.Vm.IsArchiveReadOnly);
            Assert.False(f.Vm.SaveAsCommand.CanExecute(null));
            Assert.False(ApplicationCommands.Replace.CanExecute(null, main));
            viewer.IsEditMode = true;
            viewer.IsInsertMode = true;
            Assert.False(viewer.IsEditMode);
            Assert.False(viewer.IsInsertMode);
            f.Vm.IsCommandPaletteOpen = true;
            Assert.False(f.Vm.IsCommandPaletteOpen);
            f.Vm.AddStickyNoteCommand.Execute(null);
            Assert.Empty(f.Vm.PageAnnotations);
            Assert.False(f.Vm.HasUnsavedEdits);
            var tab = f.Vm.ActiveTab;
            Assert.True(await f.Vm.OpenInNewTabAsync(f.Other));
            Assert.False(f.Vm.IsArchiveReadOnly);
            f.Vm.ActiveTab = tab;
            Assert.True(f.Vm.IsArchiveReadOnly);
            f.Vm.SearchText = "Amostra";
            await f.Vm.SearchCommand.ExecuteAsync(null);
            Assert.True(viewer.MatchCount > 0);
            viewer.GoToPage(2);
            main.EnableArchiveEditing.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (f.Vm.IsBusy) await Task.Delay(20, timeout.Token);
            await f.WaitForAnalysis();
            Assert.False(f.Vm.IsArchiveReadOnly, f.Vm.StatusText);
            Assert.True(main.EditorHeader.IsVisible);
            Assert.False(main.ArchiveNavigation.IsVisible);
            Assert.Equal(2, f.Vm.Viewer!.CurrentPage);
            f.Vm.StickyNoteText = "Revisão liberada";
            f.Vm.AddStickyNoteCommand.Execute(null);
            var output = Path.Combine(f.Folder, "Revisado.pdf");
            f.Dialogs.Destination = output;
            await f.Vm.SaveAsCommand.ExecuteAsync(null);
            using var saved = UglyToad.PdfPig.PdfDocument.Open(output);
            Assert.Contains(saved.GetPage(2).GetAnnotations(), a => a.Content == "Revisão liberada");
            Assert.Equal(bytes, File.ReadAllBytes(archive));
            await f.Vm.OpenFileAsync(archive);
            Assert.True(f.Vm.IsArchiveReadOnly);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task ArchiveReaderUsesDocumentMetadataAndRefusesToUnlockChangedFilesSilently() => Sta(async () =>
    {
        await using var f = new Fixture();
        const string prefix = """<rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:a="http://www.aiim.org/pdfa/ns/id/">""";
        var mentioned = Path.Combine(f.Folder, "PDF-A-2b.pdf");
        PDFStudio.Core.Pdf.PdfXmpPacket.Write(f.Source, mentioned, prefix + """<rdf:Description rdf:about="pagina-1" a:part="2" a:conformance="B"/></rdf:RDF>""", default);
        await f.Vm.OpenFileAsync(mentioned);
        Assert.False(f.Vm.IsArchiveReadOnly);
        var archive = Path.Combine(f.Folder, "Dossiê.pdf");
        PDFStudio.Core.Pdf.PdfXmpPacket.Write(f.Source, archive, prefix + """<rdf:Description rdf:about="" a:part="3" a:conformance="U"/></rdf:RDF>""", default);
        await f.Vm.OpenFileAsync(archive);
        var displayed = f.Vm.Viewer!;
        Assert.Equal("PDF/A-3u", displayed.ArchiveReadLevel);
        File.Copy(f.Other, archive, true);
        await f.Vm.EnableArchiveEditingAsync();
        Assert.Same(displayed, f.Vm.Viewer);
        Assert.True(f.Vm.IsArchiveReadOnly);
        Assert.Contains("mudou no disco", f.Vm.StatusText);
        await f.Vm.ReloadFileCommand.ExecuteAsync(null);
        Assert.False(f.Vm.IsArchiveReadOnly);
        Assert.Equal(1, f.Vm.Viewer!.PageCount);
    });

    [Fact]
    public Task SingleKeysSelectToolsOnlyOnThePageAndLeaveDraftAndSearchTypingAlone() => Sta(async () =>
    {
        using var temp = new Fixture();
        var history = new PDFStudio.App.Services.DocumentHistory(Path.Combine(temp.Folder, "preferencias.json"));
        using var f = new Fixture(history);
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, Top = -16000, ShowInTaskbar = false };
        try
        {
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var page = (ListBox)main.PrimaryViewerControl.FindName("PageList");
            var viewer = f.Vm.Viewer!;
            void Press(UIElement origin, Key key) => origin.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(main)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Press(page, Key.H);
            Assert.False(viewer.UseHandTool);
            f.Vm.SingleKeyTools = true;
            Press(page, Key.H);
            Assert.True(viewer.UseHandTool);
            Press(page, Key.Z);
            Assert.Equal(Cursors.Cross, page.Cursor);
            Press(page, Key.V);
            Assert.False(viewer.UseHandTool);
            Assert.NotEqual(Cursors.Cross, page.Cursor);
            Press(page, Key.E);
            Assert.True(viewer.IsEditMode);
            viewer.SelectAdjacentObject(1);
            viewer.EditSelectedTextCommand.Execute(null);
            var draft = viewer.TextDraft!;
            var original = draft.Text;
            Press(page, Key.H);
            Assert.Same(draft, viewer.TextDraft);
            Assert.Equal(original, draft.Text);
            Assert.False(viewer.UseHandTool);
            viewer.CommitPendingText();
            var field = Descendants<TextBox>(main).First(t => t.IsVisible && !t.IsReadOnly);
            Press(field, Key.H);
            Assert.False(viewer.UseHandTool);
            Assert.Contains(main.ReadShortcuts(), entry => entry.Keys == "E" && entry.Action.Contains("mover"));
            using var next = new Fixture(history);
            Assert.True(next.Vm.SingleKeyTools);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task FollowingWindowsThemeUpdatesBothShellsAndKeepsThePdfColorsAndManualPreference() => Sta(async () =>
    {
        using var a = new Fixture();
        using var b = new Fixture();
        await a.Open();
        var path = Path.Combine(a.Folder, "tema-do-teste.txt");
        bool systemDark = false;
        using var theme = new PDFStudio.App.Services.ShellAppearance(path, () => systemDark);
        a.Vm.UseAppearance(theme);
        b.Vm.UseAppearance(theme);
        Assert.True(a.Vm.FollowWindowsTheme);
        var light = ((System.Windows.Media.SolidColorBrush)Application.Current.Resources["ShellSurfaceBrush"]).Color;
        var pageColors = a.Vm.Viewer!.ReadingColors;
        try
        {
            systemDark = true;
            theme.RefreshSystem();
            Assert.True(a.Vm.IsDarkMode && b.Vm.IsDarkMode);
            Assert.NotEqual(light, ((System.Windows.Media.SolidColorBrush)Application.Current.Resources["ShellSurfaceBrush"]).Color);
            b.Vm.ToggleDarkModeCommand.Execute(null);
            Assert.False(a.Vm.IsDarkMode || b.Vm.FollowWindowsTheme);
            using var restored = new PDFStudio.App.Services.ShellAppearance(path, () => true);
            Assert.Equal(PDFStudio.App.Services.ShellThemeChoice.Light, restored.Choice);
            theme.RefreshSystem();
            Assert.False(a.Vm.IsDarkMode);
            a.Vm.FollowWindowsTheme = true;
            Assert.True(b.Vm.IsDarkMode && b.Vm.FollowWindowsTheme);
            Assert.Equal(pageColors, a.Vm.Viewer.ReadingColors);
            Assert.False(a.Vm.HasUnsavedEdits);
        }
        finally { systemDark = false; theme.RefreshSystem(); }
    });

    [Fact]
    public Task CommentsMenuHidesOpenHoverAndKeepsSplitViewsInSyncThroughSave() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var window = new MainWindow(f.Vm, services) { Left = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var viewer = f.Vm.Viewer!;
            var page = viewer.GetPageModel(0)!;
            var note = new PDFStudio.DocumentModel.PdfAnnotationItem { PageIndex = 0,
                Kind = PDFStudio.DocumentModel.PdfAnnotationKind.StickyNote, Bounds = new(40, 52, 20, 18), Text = "Conferir" };
            Assert.True(viewer.AddAnnotationBatch([(page, note)], "Nota"));
            var shown = viewer.Pages[0];
            double x = note.Bounds.CenterX * shown.Width / page.WidthPt;
            double y = (page.HeightPt - note.Bounds.CenterY) * shown.Height / page.HeightPt;
            viewer.SetPageHover(0, x, y);
            Assert.Contains("Conferir", viewer.HoverTooltip);
            var menu = window.ShowCommentsMenu;
            var toggle = (System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.MenuItemAutomationPeer(menu);
            Assert.True(menu.IsEnabled && menu.IsChecked);
            toggle.Toggle();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(viewer.ShowComments);
            Assert.Null(viewer.HoverTooltip);
            Assert.Null(viewer.CommentAt(0, x, y));
            viewer.SetPageHover(0, x, y);
            Assert.Null(viewer.HoverTooltip);
            await f.Vm.SaveCommand.ExecuteAsync(null);
            await f.WaitForAnalysis();
            Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
            Assert.False(f.Vm.Viewer!.ShowComments);
            Assert.Contains(f.Vm.Viewer.GetPageModel(0)!.ExistingComments, a => a.Text == "Conferir");
            await f.Vm.ToggleSplitViewCommand.ExecuteAsync(null);
            Assert.False(f.Vm.SecondaryViewer!.ShowComments);
            toggle.Toggle();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(f.Vm.Viewer.ShowComments && f.Vm.SecondaryViewer.ShowComments);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task HoveringShowsTheSavedCommentOrThePaperSizeAtEachRotatedLowerLeftCorner() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        var viewer = f.Vm.Viewer!;
        var page = viewer.GetPageModel(0)!;
        var box = new PDFStudio.DocumentModel.ModelBounds(40, 52, 20, 18);
        var item = new PDFStudio.DocumentModel.PdfAnnotationItem { PageIndex = 0, Bounds = box,
            Kind = PDFStudio.DocumentModel.PdfAnnotationKind.StickyNote, Author = "Ana", Text = "Revisar valor" };
        Assert.True(viewer.AddAnnotationBatch([(page, item)], "Nota"));
        await f.Vm.SaveCommand.ExecuteAsync(null);
        Assert.False(f.Vm.HasUnsavedEdits, f.Vm.StatusText);
        viewer = f.Vm.Viewer!;
        await f.WaitForAnalysis();
        page = viewer.GetPageModel(0)!;
        var saved = Assert.Single(page.ExistingComments, c => c.Text == "Revisar valor");
        var shown = viewer.Pages[0];
        var note = saved.Bounds;
        viewer.SetPageHover(0, note.CenterX * shown.Width / page.WidthPt, (page.HeightPt - note.CenterY) * shown.Height / page.HeightPt);
        Assert.Equal("Ana" + Environment.NewLine + "Revisar valor", viewer.HoverTooltip);
        string size = $"Página 1 · {page.WidthPt * 25.4 / 72:0.##} × {page.HeightPt * 25.4 / 72:0.##} mm";
        foreach (int rotation in new[] { 0, 90, 180, 270 })
        {
            viewer.ViewRotation = rotation;
            var (x, y) = rotation switch { 90 => (shown.Width - 1, shown.Height - 1), 180 => (shown.Width - 1, 1d),
                270 => (1d, 1d), _ => (1d, shown.Height - 1) };
            viewer.SetPageHover(0, x, y);
            Assert.Equal(size, viewer.HoverTooltip);
        }
        viewer.ClearHover();
        Assert.Null(viewer.HoverTooltip);
        Assert.False(f.Vm.HasUnsavedEdits);
    });

    [Fact]
    public Task FourPaneReadingScrollsByRowAndColumnAndSharesTheSamePageAndZoom() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        using var doc = new PDFStudio.Rendering.PdfiumDocumentService().Open(f.Source);
        var window = new SpreadsheetSplitWindow(doc, 1) { Left = -16000, Top = -16000, Width = 560, Height = 460, ShowInTaskbar = false };
        window.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await window.Completion;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var panes = window.Panes.Children.OfType<ScrollViewer>().ToArray();
            Assert.Equal(4, panes.Length);
            Assert.Equal(2, window.Panes.Children.OfType<GridSplitter>().Count());
            var pictures = panes.Select(pane => Assert.IsType<Image>(pane.Content)).ToArray();
            var first = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(pictures[0].Source);
            Assert.All(pictures, image => Assert.Same(first, image.Source));
            Assert.False(window.Previous.IsEnabled);
            double left = panes[0].HorizontalOffset, top = panes[0].VerticalOffset;
            panes[3].ScrollToHorizontalOffset(145);
            panes[3].ScrollToVerticalOffset(197);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(145, panes[1].HorizontalOffset, 3);
            Assert.Equal(197, panes[2].VerticalOffset, 3);
            Assert.Equal(left, panes[0].HorizontalOffset, 3);
            Assert.Equal(top, panes[0].VerticalOffset, 3);
            window.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Zoom.SelectedIndex = 5;
            await window.Completion;
            Assert.Equal("", window.Status.Text);
            Assert.Equal("Página 2 de 3", window.Position.Text);
            var second = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(pictures[0].Source);
            Assert.NotSame(first, second);
            using var expected = doc.RenderPage(1, 2.0 * 96 / 72);
            Assert.Equal((expected.Width, expected.Height), (second.PixelWidth, second.PixelHeight));
            Assert.All(pictures, image => Assert.Same(second, image.Source));
            Assert.True(window.Previous.IsEnabled);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { window.Close(); await window.Completion; }
    });

    [Fact]
    public Task AboutWindowIdentifiesTheLoadedBuildAndCopiesItsVersionAndFolder() => Sta(async () =>
    {
        string? copied = null;
        var window = new AboutWindow(text => copied = text) { Left = -16000, Top = -16000, Width = 350, ShowInTaskbar = false };
        window.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var assembly = typeof(MainWindow).Assembly;
            var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion!;
            Assert.Contains(version, window.Details.Text);
            Assert.Contains(assembly.ManifestModule.ModuleVersionId.ToString("D"), window.Details.Text);
            Assert.Contains(Path.GetDirectoryName(assembly.Location)!, window.Details.Text);
            window.CopyVersion.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("PDF Studio Local" + Environment.NewLine + window.Details.Text, copied);
            Assert.Contains("copiados", window.Feedback.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ToolsMenuUsesTheRegisteredLabelsShortcutsAndCommandsInDocumentAndHomeViews() => Sta(async () =>
    {
        using var f = new Fixture();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, Top = -16000, ShowInTaskbar = false };
        try
        {
            main.Show();
            var items = main.RegisteredToolsMenu.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(10, items.Length);
            Assert.Equal(2, main.RegisteredToolsMenu.Items.OfType<Separator>().Count());
            foreach (var menu in items)
            {
                var entry = f.Vm.CatalogueCommands.Single(tool => tool.Id == (string)menu.Tag);
                Assert.Equal(entry.Title, menu.Header);
                Assert.Equal(entry.Shortcut, menu.InputGestureText);
                Assert.Same(entry.Command, menu.Command);
            }
            var reduce = items.Single(item => Equals(item.Tag, "reduce-file-size"));
            Assert.False(reduce.IsEnabled);
            await f.Open();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(reduce.IsEnabled);
            var tools = items.Single(item => Equals(item.Tag, "view-tools"));
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.MenuItemAutomationPeer(tools)).Invoke();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(f.Vm.IsToolsViewActive);
            Assert.True(main.ToolResults.Items.Count > items.Length);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task PinnedToolsSurviveReopeningAndInvokeTheOriginalMenuAction() => Sta(async () =>
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var workspace = new Fixture();
        var history = new PDFStudio.App.Services.DocumentHistory(Path.Combine(workspace.Folder, "preferencias.json"));
        history.SetEnabled(false);
        for (int session = 0; session < 3; session++)
        {
            using var f = new Fixture(history);
            var main = new MainWindow(f.Vm, services) { Left = -16000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                main.Show();
                await f.Open();
                if (session == 1)
                {
                    var button = Assert.IsType<Button>(main.DocumentTools.Items[0]);
                    Assert.Equal("Reconhecer endereços no texto", button.Content);
                    var viewer = f.Vm.Viewer!;
                    bool previous = viewer.DetectTextAddresses;
                    var command = Assert.IsType<System.Windows.Input.RoutedCommand>(button.Command);
                    Assert.True(command.CanExecute(button.CommandParameter, main));
                    command.Execute(button.CommandParameter, main);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.NotEqual(previous, viewer.DetectTextAddresses);
                }
                f.Vm.ShowToolsCenterCommand.Execute(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                main.ToolQuery.Text = "enderecos no texto";
                Assert.Single(main.ToolResults.Items);
                Assert.Equal(session == 1 ? "Desafixar da barra" : "Fixar na barra", main.ToolPin.Content);
                if (session < 2) main.ToolPin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(session == 0 ? 1 : 0, history.Read().PinnedTools.Count);
            }
            finally { main.Close(); }
        }
    });

    [Fact]
    public Task ToolsCatalogueFindsMenuAndPaletteToolsAndRunsTheSameCheckableCommand() => Sta(async () =>
    {
        using var f = new Fixture();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, Top = -16000, Width = 620, Height = 470, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            f.Vm.ShowToolsCenterCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(main.ToolResults.Items.Count > 80);
            main.ToolQuery.Text = "enderecos no texto";
            Assert.Single(main.ToolResults.Items);
            Assert.False(main.ToolRun.IsEnabled);
            Assert.Contains("Abra um PDF", main.ToolReason.Text);
            await f.Open();
            var viewer = f.Vm.Viewer!;
            bool initial = viewer.DetectTextAddresses;
            f.Vm.ShowToolsCenterCommand.Execute(null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(main.ToolRun.IsEnabled);
            Assert.Equal(Visibility.Collapsed, main.ToolReason.Visibility);
            main.ToolQuery.Text = "desfazer";
            var undo = main.ToolResults.Items.Cast<PDFStudio.App.ViewModels.CommandPaletteItem>().First(item =>
                item.MenuCommand == f.Vm.UndoCommand || item.Command == f.Vm.UndoCommand);
            main.ToolResults.SelectedItem = undo;
            Assert.False(main.ToolRun.IsEnabled);
            Assert.Contains("Faça uma alteração", main.ToolReason.Text);
            main.ToolQuery.Text = "enderecos no texto";
            main.ToolRun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(!initial, viewer.DetectTextAddresses);
            Assert.True(f.Vm.IsDocumentViewActive);
            f.Vm.ShowToolsCenterCommand.Execute(null);
            main.ToolQuery.Text = "rolagem automatica";
            Assert.Single(main.ToolResults.Items);
            Assert.True(main.ToolRun.IsEnabled);
            main.ToolQuery.Text = "CPF telefone";
            var tool = Assert.IsType<PDFStudio.App.ViewModels.CommandPaletteItem>(Assert.Single(main.ToolResults.Items));
            Assert.Equal("sec-redact", tool.Id);
            main.ToolQuery.Text = "zzzz-inexistente";
            Assert.Empty(main.ToolResults.Items);
            Assert.False(main.ToolRun.IsEnabled);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task ShortcutReferenceCanFindTheRegisteredZoomAndReadingCommands() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var window = new ShortcutListWindow(main.ReadShortcuts());
            try
            {
                window.Filter.Text = "Ctrl++";
                var zoom = Assert.IsType<ShortcutListWindow.Row>(Assert.Single(window.Shortcuts.Items.Cast<object>()));
                Assert.Contains("Ampliar", zoom.Action);
                var binding = main.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.Add && b.Modifiers == ModifierKeys.Control);
                var viewer = f.Vm.Viewer!;
                double previous = viewer.Zoom;
                binding.Command.Execute(null);
                Assert.Equal(previous * 1.25, viewer.Zoom, 3);
                window.Filter.Text = "Ctrl+Shift+Y";
                Assert.Contains("Leitura", Assert.IsType<ShortcutListWindow.Row>(Assert.Single(window.Shortcuts.Items.Cast<object>())).Action);
                window.Filter.Text = "Ortografia";
                Assert.Equal("F7", Assert.IsType<ShortcutListWindow.Row>(Assert.Single(window.Shortcuts.Items.Cast<object>())).Keys);
            }
            finally { window.Close(); }
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task TypedZoomAndActualSizeUsePdfPointsAndWindowsDisplayUnits() => Sta(async () =>
    {
        using var f = new Fixture();
        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        pdf.AddPage(144, 216);
        File.WriteAllBytes(f.Source, pdf.Build());
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, Top = -16000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var viewer = f.Vm.Viewer!;
            var entry = (TextBox)main.FindName("ZoomEntry");
            void Enter(string text)
            {
                entry.SetCurrentValue(TextBox.TextProperty, text);
                entry.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main)!, 0, Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            }
            Enter("137.5%");
            await Task.Delay(280);
            Assert.Equal(264d, viewer.Pages[0].Width, 3);
            Enter("5000%");
            Assert.Equal(137.5, viewer.ExactZoomPercent, 2);
            Assert.Equal(f.Vm.ZoomDisplayText, entry.Text);
            f.Vm.SelectedZoomPreset = 100;
            await Task.Delay(280);
            Assert.Equal(192d, viewer.Pages[0].Width, 3);
            Assert.Equal("100%", f.Vm.ZoomDisplayText);
            Assert.False(f.Vm.HasUnsavedEdits);
        }
        finally { main.Close(); }
    });

    [Fact]
    public Task PresentationAdvancesAfterIntervalLoopsAndRestoresTheFacingView() => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services) { Left = -16000, Top = -16000, ShowActivated = false,
            ShowInTaskbar = false, Opacity = 0 };
        try
        {
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var viewer = f.Vm.Viewer!;
            viewer.DisplayMode = PDFStudio.UI.Viewing.PdfPageDisplay.Facing;
            viewer.SetZoom(.8);
            viewer.GoToLastPage();
            ((MenuItem)main.FindName("PresentationLoop")).IsChecked = true;
            var item = (MenuItem)main.FindName("PresentManual");
            item.Tag = "1";
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(PDFStudio.UI.Viewing.PdfPageDisplay.Single, viewer.DisplayMode);
            Assert.Equal(PDFStudio.UI.Viewing.PdfZoomMode.FitPage, viewer.ZoomMode);
            Assert.False(((FrameworkElement)main.FindName("ReadingNavigation")).IsVisible);
            var wrapped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            viewer.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(viewer.CurrentPage) && viewer.CurrentPage == 1) wrapped.TrySetResult();
            };
            await wrapped.Task.WaitAsync(TimeSpan.FromSeconds(8));
            main.AdvancePresentation(-1);
            Assert.Equal(3, viewer.CurrentPage);
            ((MenuItem)main.FindName("FullScreenItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(PDFStudio.UI.Viewing.PdfPageDisplay.Facing, viewer.DisplayMode);
            Assert.Equal(.8, viewer.Zoom, 4);
            Assert.False(f.Vm.ReadingMode);
            await Task.Delay(1150);
            Assert.Equal(3, viewer.CurrentPage);
        }
        finally { main.Close(); }
    });

    [Theory]
    [InlineData(WindowState.Normal)]
    [InlineData(WindowState.Maximized)]
    public Task ReadingAndFullScreenRestoreWindowPanelsAndPendingText(WindowState initial) => Sta(async () =>
    {
        using var f = new Fixture();
        await f.Open();
        using var services = new ServiceCollection().BuildServiceProvider();
        var main = new MainWindow(f.Vm, services)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000,
            ShowActivated = false, ShowInTaskbar = false, Width = 810, Height = 600, Opacity = 0
        };
        try
        {
            main.Show();
            main.WindowState = initial;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var originalBounds = main.RestoreBounds;
            var model = f.Vm;
            model.IsLeftRailExpanded = true;
            var viewer = model.Viewer!;
            viewer.IsEditMode = true;
            viewer.SelectAdjacentObject(1);
            viewer.EditSelectedTextCommand.Execute(null);
            viewer.TextDraft!.Text = "SOL";
            var header = (FrameworkElement)main.FindName("EditorHeader");
            var drawer = (FrameworkElement)main.FindName("NavigationDrawer");
            var page = (FrameworkElement)main.FindName("PageArea");
            var workspace = (FrameworkElement)main.FindName("DocumentWorkspace");
            void Invoke(string name) => ((MenuItem)main.FindName(name)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            void Escape() => main.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Invoke("ReadModeItem");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.False(header.IsVisible);
            Assert.False(drawer.IsVisible);
            Assert.InRange(Math.Abs(page.ActualWidth - workspace.ActualWidth), 0, 1);
            Assert.Equal(initial, main.WindowState);
            Invoke("FullScreenItem");
            Assert.Equal(WindowStyle.None, main.WindowStyle);
            Assert.Equal(WindowState.Maximized, main.WindowState);
            Escape();
            Assert.True(model.ReadingMode);
            Assert.Equal(initial, main.WindowState);
            Assert.Equal(WindowStyle.SingleBorderWindow, main.WindowStyle);
            Escape();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(header.IsVisible);
            Assert.True(drawer.IsVisible);
            Assert.Equal(originalBounds.Size, main.RestoreBounds.Size);
            Assert.Equal("SOL", viewer.TextDraft!.Text);
            Assert.True(viewer.CommitInlineEdit());
            await model.SaveCommand.ExecuteAsync(null);
        }
        finally { main.Close(); }
    });
}
