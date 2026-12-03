using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.App.ViewModels;
using PDFStudio.Core.Shell;
using PDFStudio.UI.Viewing;

namespace PDFStudio.App;

public partial class MainWindow
{
    private IReadOnlyList<CommandPaletteItem> _catalogue = [];
    private IReadOnlyList<string> _pinnedTools = [];
    private readonly List<Button> _pinButtons = [];
    private static readonly RoutedCommand RunPinnedTool = new();

    internal IReadOnlyList<Button> PinnedToolButtons => _pinButtons;

    private void InitializeToolPins(MainViewModel model)
    {
        CommandBindings.Add(new CommandBinding(RunPinnedTool,
            (_, e) => ((CommandPaletteItem)e.Parameter).Command.Execute(null),
            (_, e) => e.CanExecute = !model.IsArchiveReadOnly && e.Parameter is CommandPaletteItem entry && entry.Command.CanExecute(null)));
        Activated += (_, _) =>
        {
            if (model.History?.Read().PinnedTools is { } pins && !_pinnedTools.SequenceEqual(pins))
            {
                _pinnedTools = pins;
                RefreshToolCatalogue(model);
            }
        };
        _pinnedTools = model.History?.Read().PinnedTools ?? [];
        if (_pinnedTools.Count > 0) RefreshToolCatalogue(model);
    }

    private void ToggleToolPin(object sender, RoutedEventArgs e)
    {
        if (ToolResults.SelectedItem is not CommandPaletteItem item) return;
        bool add = !_pinnedTools.Contains(item.Id);
        _pinnedTools = ViewModel?.History is { } history ? history.SetToolPinned(item.Id, add) :
            add ? [.. _pinnedTools, item.Id] : _pinnedTools.Where(id => id != item.Id).ToArray();
        RebuildPinnedButtons();
        UpdateToolAvailability();
    }

    private void RebuildPinnedButtons()
    {
        foreach (var button in _pinButtons) DocumentTools.Items.Remove(button);
        _pinButtons.Clear();
        foreach (var id in _pinnedTools)
        {
            var entry = _catalogue.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? ViewModel?.CatalogueCommands.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry is null) continue;
            var button = new Button { Content = entry.Title, ToolTip = entry.Category + " › " + entry.Title,
                Command = RunPinnedTool, CommandParameter = entry, CommandTarget = this,
                Style = (Style)FindResource("ModernToolButtonStyle") };
            DocumentTools.Items.Insert(_pinButtons.Count, button);
            _pinButtons.Add(button);
        }
    }

    internal void ApplyCustomToolSet(CustomToolSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        _pinnedTools = ViewModel?.History is { } history
            ? history.SetPinnedTools(set.ToolIds)
            : set.ToolIds.ToArray();
        if (ViewModel is { } model)
            RefreshToolCatalogue(model);
        else
            RebuildPinnedButtons();
        UpdateToolAvailability();
    }

    private void PopulateToolsMenu(MainViewModel model)
    {
        var commands = model.CatalogueCommands.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        AddGroup("pdfcraft", "pdfcraft-web", "view-tools");
        AddGroup("split-pdf", "protect-pdf", "unprotect-pdf");
        AddGroup("compress-pdf", "reduce-file-size", "create-pdf", "batch");

        void AddGroup(params string[] ids)
        {
            if (RegisteredToolsMenu.HasItems) RegisteredToolsMenu.Items.Add(new Separator());
            foreach (var id in ids)
            {
                var entry = commands[id];
                var menu = new MenuItem { Header = entry.Title, Command = entry.Command, Tag = entry.Id, InputGestureText = entry.Shortcut };
                if (id == "reduce-file-size") menu.ToolTip = "Salvar uma cópia menor com o perfil equilibrado";
                RegisteredToolsMenu.Items.Add(menu);
            }
        }
    }

    private void ToolCatalogueVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || ViewModel is not { } model) return;
        RefreshToolCatalogue(model);
    }

    private void RefreshToolCatalogue(MainViewModel model)
    {
        var entries = new List<CommandPaletteItem>();
        var commandsInMenu = new HashSet<ICommand>(ReferenceEqualityComparer.Instance);
        Visit(MainMenu.Items, "");
        entries.AddRange(model.CatalogueCommands.Where(t => t.Command != model.ShowToolsCenterCommand && !commandsInMenu.Contains(t.Command)));
        foreach (var customCmd in new CustomCommandStore().LoadAll())
        {
            var captured = customCmd;
            entries.Add(new(
                captured.Id,
                captured.Name,
                "Comandos personalizados › " + captured.Category,
                "",
                new RelayCommand(
                    () => OpenCustomCommandsWindow(),
                    () => model.CanInteract)));
        }
        _catalogue = entries.DistinctBy(t => (t.Category, t.Title.TrimEnd('.', '…')))
            .OrderBy(t => t.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        RebuildPinnedButtons();
        ShowToolResults();

        void Visit(ItemCollection items, string parent)
        {
            foreach (var menu in items.OfType<MenuItem>())
            {
                if (menu == RecentDocuments || menu.Header is not string header) continue;
                string title = header.Replace("_", "");
                if (menu.HasItems)
                {
                    Visit(menu.Items, parent.Length == 0 ? title : parent + " › " + title);
                    continue;
                }
                if (menu.Command == model.ShowToolsCenterCommand) continue;
                if (menu.Command is { } cmd && menu.CommandParameter is null) commandsInMenu.Add(cmd);
                bool documentViewOnly = BindingOperations.GetBinding(menu, IsEnabledProperty)?.Path.Path == nameof(model.IsDocumentViewActive);
                bool Enabled()
                {
                    if (model.IsToolsViewActive && (menu.Command == ApplicationCommands.SelectAll ||
                        menu.Command == PdfViewerControl.AutomaticScrollCommand))
                        return model.CanInteract && model.HasDocument;
                    return (menu.IsEnabled || documentViewOnly && model.CanInteract && model.HasDocument) && (menu.Command switch
                    {
                        RoutedCommand routed => routed.CanExecute(menu.CommandParameter, this),
                        { } command => command.CanExecute(menu.CommandParameter),
                        _ => true
                    });
                }
                void Invoke()
                {
                    if (menu.Command is RoutedCommand routed) routed.Execute(menu.CommandParameter, this);
                    else ((IInvokeProvider)new MenuItemAutomationPeer(menu)).Invoke();
                }
                entries.Add(new(parent + "/" + title, title, parent, menu.InputGestureText ?? "", new RelayCommand(Invoke, Enabled))
                    { MenuCommand = menu.Command });
            }
        }
    }

    private void FilterToolCatalogue(object sender, TextChangedEventArgs e) => ShowToolResults();
    private void ShowToolResults()
    {
        if (ToolResults is null) return;
        var tokens = CommandPaletteMatcher.Tokenize(ToolQuery.Text);
        var matches = _catalogue.Where(t => CommandPaletteMatcher.MatchesAllTokens(t.Title, t.Category, t.Shortcut, tokens)).ToArray();
        ToolResults.ItemsSource = matches;
        ToolResults.SelectedIndex = matches.Length > 0 ? 0 : -1;
        ToolCount.Text = matches.Length switch { 0 => "Nenhuma ferramenta encontrada.", 1 => "1 ferramenta", _ => $"{matches.Length} ferramentas" };
        UpdateToolAvailability();
    }

    private void ToolSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateToolAvailability();
    private void UpdateToolAvailability()
    {
        if (ToolRun is null) return;
        var item = ToolResults.SelectedItem as CommandPaletteItem;
        ToolPin.IsEnabled = item != null;
        ToolPin.Content = item != null && _pinnedTools.Contains(item.Id) ? "Desafixar da barra" : "Fixar na barra";
        ToolRun.IsEnabled = item?.Command.CanExecute(null) == true;
        var reason = !ToolRun.IsEnabled && item is not null && ViewModel is { } model ?
            UnavailableReason(model, item.MenuCommand ?? item.Command) : "";
        ToolReason.Text = reason;
        ToolReason.Visibility = reason.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToolRun.ToolTip = reason.Length == 0 ? null : reason;
    }

    private static string UnavailableReason(MainViewModel model, ICommand command)
    {
        if (model.IsBusy) return "Aguarde o término da operação em andamento.";
        if (!model.HasDocument) return "Abra um PDF para usar esta ferramenta.";
        if (command == model.UndoCommand) return "Faça uma alteração no documento para poder desfazê-la.";
        if (command == model.RedoCommand) return "Desfaça uma alteração para poder refazê-la.";
        if (command == model.SaveCommand) return "O documento já está salvo.";
        if (command == model.PreviousPageCommand) return "Você está na primeira página.";
        if (command == model.NextPageCommand) return "Você está na última página.";
        return "A ferramenta está indisponível para a seleção atual.";
    }

    private async void RunSelectedTool(object sender, RoutedEventArgs e)
    {
        if (ToolResults.SelectedItem is not CommandPaletteItem item || !item.Command.CanExecute(null)) return;
        if (ViewModel?.ShowDocumentViewCommand.CanExecute(null) == true) ViewModel.ShowDocumentViewCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        if (item.Command.CanExecute(null)) item.Command.Execute(null);
    }

    private void ToolDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject node && ItemsControl.ContainerFromElement(ToolResults, node) is ListBoxItem)
            RunSelectedTool(sender, e);
    }

    private void ToolResultKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        RunSelectedTool(sender, e);
    }

    private void ToolQueryKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down) { ToolResultKey(sender, e); return; }
        if (ToolResults.SelectedIndex < 0) return;
        ToolResults.Focus();
        (ToolResults.ItemContainerGenerator.ContainerFromIndex(ToolResults.SelectedIndex) as ListBoxItem)?.Focus();
        e.Handled = true;
    }
}
