using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFStudio.UI.Viewing;
using PDFStudio.App.Services;

namespace PDFStudio.App;

public partial class MainWindow
{
    private Func<string, string, string, bool> _matchComment = PDFStudio.Core.Annotations.PdfReviewComment.Search("");

    private void MatchSidebarComment(object sender, System.Windows.Data.FilterEventArgs e)
    {
        e.Accepted = e.Item is PDFStudio.DocumentModel.PdfAnnotationItem item && _matchComment(item.Text, item.Author, item.DisplayType);
    }

    private void SearchSidebarComments(object sender, TextChangedEventArgs e)
    {
        _matchComment = PDFStudio.Core.Annotations.PdfReviewComment.Search(((TextBox)sender).Text);
        ((System.Windows.Data.CollectionViewSource)Resources["SidebarComments"]).View?.Refresh();
    }

    internal IReadOnlyList<ShortcutListWindow.Row> ReadShortcuts()
    {
        var rows = new Dictionary<string, ShortcutListWindow.Row>(StringComparer.OrdinalIgnoreCase);
        void Add(string keys, string name, string section) => rows.TryAdd(keys, new(keys, name, section));
        void AddMenu(ItemCollection items, string category)
        {
            foreach (var item in items.OfType<MenuItem>())
            {
                string label = item.Header?.ToString()?.Replace("_", "").TrimEnd('.', '…') ?? "";
                if (item.InputGestureText.Length > 0) Add(item.InputGestureText, label, category);
                if (item.HasItems) AddMenu(item.Items, category.Length == 0 ? label : category);
            }
        }
        AddMenu(MainMenu.Items, "");
        if (ViewModel is { } model)
            foreach (var tool in model.RegisteredShortcuts) Add(tool.Shortcut, tool.Title.TrimEnd('.', '…'), tool.Category);
        Add("Ctrl+K", "Pesquisar comandos", "Ferramentas");
        Add("F7", "Revisar ortografia do texto em edição", "Editar");
        Add("Ctrl+L", "Alternar tela cheia", "Exibir");
        Add("F6", "Avançar o foco para o próximo painel", "Navegação");
        Add("Shift+F6", "Voltar ao painel anterior", "Navegação");
        if (ViewModel?.SingleKeyTools == true)
        {
            Add("H", "Arrastar a página com a mão", "Página");
            Add("V", "Selecionar texto para leitura", "Página");
            Add("E", "Editar e mover objetos", "Página");
            Add("Z", "Ampliar uma área da página", "Página");
        }
        return rows.Values.OrderBy(r => r.Section).ThenBy(r => r.Action).ToArray();
    }
    private void OpenShortcutList(object sender, RoutedEventArgs e) => new ShortcutListWindow(ReadShortcuts()) { Owner = this }.ShowDialog();
    internal void OpenUserGuide(object sender, RoutedEventArgs e) => new UserGuideWindow(ReadShortcuts()) { Owner = this }.ShowDialog();
    private void AboutEditor(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    internal PDFStudio.Core.Diagnostics.UpdateCheckResult RunUpdateCheck(string? manifestPath = null)
    {
        var version = typeof(MainWindow).Assembly.GetName().Version ?? new Version(2, 1, 0);
        return PDFStudio.Core.Diagnostics.LocalUpdateChecker.CheckFromFile(version, manifestPath);
    }

    private void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        var result = RunUpdateCheck();
        string details = string.IsNullOrWhiteSpace(result.ReleaseNotes)
            ? result.Summary
            : $"{result.Summary}{Environment.NewLine}{Environment.NewLine}{result.ReleaseNotes}";
        MessageBox.Show(this, details, "Verificar atualizações", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    internal void CaptureWindowScreenshot(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Salvar captura da janela",
            Filter = "Imagem PNG|*.png",
            FileName = "pdf-studio-captura.png"
        };
        if (dialog.ShowDialog(this) != true) return;
        WindowScreenshotService.CaptureWindowToPng(this, dialog.FileName);
    }
    private void ShowReadingColors(object sender, RoutedEventArgs e)
    {
        foreach (var item in ((MenuItem)sender).Items.OfType<MenuItem>())
            item.IsChecked = Equals(item.Tag, ViewModel?.ReadingColors.ToString());
    }

    private void SetReadingColors(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model && sender is MenuItem { Tag: string tag } &&
            Enum.TryParse<PDFStudio.Rendering.PageReadingColors>(tag, out var palette)) model.ReadingColors = palette;
    }

    private void RotateView(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Viewer is { } viewer && sender is MenuItem { Tag: string tag } && int.TryParse(tag, out int degrees))
            viewer.ViewRotation += degrees;
    }
    private void ShowNamedDestinations(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Viewer is { } viewer) new NamedDestinationsWindow(viewer) { Owner = this }.ShowDialog();
    }
    private void ShowActualSize(object sender, RoutedEventArgs e) => ViewModel?.Viewer?.SetZoom(PdfViewerViewModel.ActualSizeScale);
    private void ShowPageOverview(object sender, RoutedEventArgs e) => PrimaryViewerControl.ShowOverview();
    private void StartAreaZoom(object sender, RoutedEventArgs e) => PrimaryViewerControl.ArmAreaZoom();
    private void StartDragZoom(object sender, RoutedEventArgs e) => PrimaryViewerControl.ArmAreaZoom(dynamicZoom: true);
    private async void FitVisibleContent(object sender, RoutedEventArgs e)
    {
        try { if (ViewModel?.Viewer is { } viewer) await viewer.FitVisibleContentAsync(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Ajustar ao conteúdo visível"); }
    }
    private void FinishZoomEntry(object sender, KeyboardFocusChangedEventArgs e) => ApplyZoomEntry();
    private void ApplyZoomEntry()
    {
        if (ViewModel is { HasDocument: true } model && ZoomEntry.Text != model.ZoomDisplayText)
        {
            model.ApplyZoomPercentage(ZoomEntry.Text);
            ZoomEntry.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        }
    }
    private void EditZoomKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyZoomEntry();
        else if (e.Key == Key.Escape) ZoomEntry.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        else return;
        e.Handled = true;
        PrimaryViewerControl.Focus();
    }
    private readonly DocumentHistory _websiteHistory;
    internal Action<Uri> LaunchExternalAddress { get; set; } = address =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });

    private void ManageWebsiteAccess(object sender, RoutedEventArgs e) =>
        new WebsiteAccessWindow(_websiteHistory) { Owner = this }.ShowDialog();

    internal void OpenExternalLink(object? sender, Uri address)
    {
        if (ViewModel is { IsProtectedView: true } model)
        {
            model.ReportProtectedViewBlock("Links externos estão bloqueados no modo de exibição protegida. Clique em 'Habilitar recursos' para desbloquear.");
            return;
        }
        var owner = sender is DependencyObject originator ? Window.GetWindow(originator) ?? this : this;
        var settings = PdfWebsiteAccess.Read(_websiteHistory.Read().WebsiteAccess);
        switch (settings.Decide(address))
        {
            case WebsiteDecision.Block:
                ViewModel?.ReportBlockedLink();
                return;
            case WebsiteDecision.Ask:
                var origin = settings.Mode == WebsiteDecision.Ask && address.UserInfo.Length == 0 ? PdfWebsiteAccess.Origin(address) : null;
                var prompt = new PdfLinkPrompt(address, origin) { Owner = owner };
                if (prompt.ShowDialog() != true) return;
                if (origin != null && prompt.Remember.IsChecked == true &&
                    !_websiteHistory.UpdateWebsiteAccess(s => s.Sites[origin] = prompt.OpenRequested ? WebsiteDecision.Allow : WebsiteDecision.Block))
                    MessageBox.Show(owner, "Não foi possível guardar a escolha para este site.", "Link do documento");
                if (!prompt.OpenRequested) return;
                if (PdfWebsiteAccess.Read(_websiteHistory.Read().WebsiteAccess).Decide(address) == WebsiteDecision.Block)
                {
                    ViewModel?.ReportBlockedLink();
                    return;
                }
                break;
        }
        try { LaunchExternalAddress(address); }
        catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show(owner, ex.Message, "Abrir link"); }
    }

    private (WindowState State, WindowStyle Style, ResizeMode Resize, bool Reading)? _beforeFullScreen;
    private (PdfViewerViewModel Viewer, PdfPageDisplay Display, PdfZoomMode Mode, double Zoom)? _presentation;
    private DispatcherTimer? _slideTimer;

    private void StartPresentation(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.Viewer is not { } viewer || !viewer.CommitPendingText() || _beforeFullScreen.HasValue ||
            sender is not MenuItem { Tag: string value }) return;
        int seconds;
        if (value == "prefs") seconds = ViewModel.FullScreenDefaults.AdvanceSeconds;
        else if (!int.TryParse(value, out seconds)) return;
        var page = viewer.CurrentPage;
        _presentation = (viewer, viewer.DisplayMode, viewer.ZoomMode, viewer.Zoom);
        ToggleFullScreen(sender, e);
        viewer.DisplayMode = PdfPageDisplay.Single;
        viewer.GoToPage(page);
        viewer.FitPage();
        ReadingNavigation.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
        if (seconds > 0)
        {
            _slideTimer = new DispatcherTimer(TimeSpan.FromSeconds(seconds), DispatcherPriority.Background,
                (_, _) => AdvancePresentation(1), Dispatcher);
            _slideTimer.Start();
        }
    }

    internal void AdvancePresentation(int direction)
    {
        if (_presentation is not { } slides || ViewModel?.Viewer != slides.Viewer) return;
        var page = slides.Viewer.CurrentPage + direction;
        if (page > slides.Viewer.PageCount || page < 1)
        {
            if (PresentationLoop.IsChecked) page = page < 1 ? slides.Viewer.PageCount : 1;
            else { _slideTimer?.Stop(); return; }
        }
        slides.Viewer.GoToPage(page);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (_presentation.HasValue && PrimaryViewerControl.PageAt(e.GetPosition(PrimaryViewerControl)) is not null)
        {
            if (PresentationClick.IsChecked) AdvancePresentation(1);
            e.Handled = true;
        }
    }

    private void ToggleReading(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { IsDocumentViewActive: true } model) return;
        if (model.ReadingMode) ExitReadingMode();
        else model.ReadingMode = true;
    }

    private void ToggleFullScreen(object sender, RoutedEventArgs e)
    {
        if (_beforeFullScreen.HasValue) { LeaveFullScreen(); return; }
        if (ViewModel is not { IsDocumentViewActive: true } model) return;
        _beforeFullScreen = (WindowState, WindowStyle, ResizeMode, model.ReadingMode);
        model.ReadingMode = true;
        WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
    }

    private void LeaveFullScreen()
    {
        if (_beforeFullScreen is not { } previous) return;
        _beforeFullScreen = null;
        _slideTimer?.Stop();
        _slideTimer = null;
        if (_presentation is { } slides)
        {
            _presentation = null;
            if (ViewModel?.Viewer == slides.Viewer)
            {
                slides.Viewer.DisplayMode = slides.Display;
                switch (slides.Mode)
                {
                    case PdfZoomMode.FitPage: slides.Viewer.FitPage(); break;
                    case PdfZoomMode.FitWidth: slides.Viewer.FitWidth(); break;
                    case PdfZoomMode.FitHeight: slides.Viewer.FitHeight(); break;
                    default: slides.Viewer.SetZoom(slides.Zoom); break;
                }
            }
            ReadingNavigation.GetBindingExpression(VisibilityProperty)?.UpdateTarget();
        }
        WindowState = WindowState.Normal;
        WindowStyle = previous.Style;
        ResizeMode = previous.Resize;
        WindowState = previous.State;
        if (ViewModel is { } model) model.ReadingMode = previous.Reading;
    }

    private void EndReading(object sender, RoutedEventArgs e) => ExitReadingMode();
    private void ExitReadingMode()
    {
        LeaveFullScreen();
        if (ViewModel is { } model) model.ReadingMode = false;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (CommentPlacementHost?.Content is CommentPlacementPanel panel)
        {
            e.Handled = panel.HandleKey(e.Key,Keyboard.Modifiers) || Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ||
                e.Key is Key.F11 or Key.F8 or Key.F9;
            return;
        }
        if (e.Handled || ViewModel is not { IsDocumentViewActive: true } model) return;
        var modifiers = Keyboard.Modifiers;
        if (model.IsArchiveReadOnly)
        {
            // The full editor and its shortcuts return when the reader enables editing.
            if (e.Key is Key.F8 or Key.F9 || modifiers == ModifierKeys.Control && e.Key is Key.K or Key.D or Key.S)
                e.Handled = true;
            return;
        }
        if (modifiers == ModifierKeys.None && model.SingleKeyTools && model.CanInteract && !model.ReadingMode &&
            PrimaryViewerControl.SelectToolByKey(e.Key, e.OriginalSource))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.D1 && modifiers == ModifierKeys.Control) ShowActualSize(this, e);
        else if (e.Key == Key.F11 && modifiers == ModifierKeys.Shift) ToggleReading(this, e);
        else if ((e.Key == Key.F11 && modifiers == ModifierKeys.None) || (e.Key == Key.L && modifiers == ModifierKeys.Control))
            ToggleFullScreen(this, e);
        else if (model.ReadingMode && modifiers == ModifierKeys.None && e.Key == Key.Escape)
        {
            if (_beforeFullScreen.HasValue)
            {
                if (!model.FullScreenDefaults.EscapeExits) return;
                LeaveFullScreen();
            }
            else ExitReadingMode();
        }
        else if (_presentation.HasValue && modifiers == ModifierKeys.None && e.Key is Key.Left or Key.Right or Key.Next or Key.Prior or Key.Space)
            AdvancePresentation(e.Key is Key.Left or Key.Prior ? -1 : 1);
        else if (model.ReadingMode && model.Viewer?.KeyboardCursor != true && modifiers == ModifierKeys.None && e.Key is Key.Left or Key.Right &&
                 Keyboard.FocusedElement is not TextBoxBase && model.Viewer?.TextDraft is null)
        {
            var command = e.Key == Key.Right ? model.NextPageCommand : model.PreviousPageCommand;
            if (command.CanExecute(null)) command.Execute(null);
        }
        else return;
        e.Handled = true;
    }
}
