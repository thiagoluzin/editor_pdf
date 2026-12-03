using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Shell;

namespace PDFStudio.App;

public partial class CustomCommandsWindow : Window
{
    private readonly CustomCommandStore _commandStore;
    private readonly CustomToolSetStore _toolSetStore;
    private readonly string? _currentPdfPath;
    private readonly Action<CustomToolSet>? _onActivateToolSet;

    private IReadOnlyList<CustomCommandDefinition> _commands = [];
    private IReadOnlyList<CustomToolSet> _toolSets = [];

    internal string? LastGeneratedPdfPath { get; private set; }
    internal CustomToolSet? LastActivatedToolSet { get; private set; }

    public CustomCommandsWindow(
        string? currentPdfPath = null,
        CustomCommandStore? commandStore = null,
        CustomToolSetStore? toolSetStore = null,
        Action<CustomToolSet>? onActivateToolSet = null)
    {
        InitializeComponent();
        _currentPdfPath = currentPdfPath;
        _commandStore = commandStore ?? new CustomCommandStore();
        _toolSetStore = toolSetStore ?? new CustomToolSetStore();
        _onActivateToolSet = onActivateToolSet;

        StepTypeChoice.ItemsSource = GuidedAction.Types;
        StepTypeChoice.SelectedIndex = 0;

        ReloadCommands();
        ReloadToolSets();
        RunCommandButton.IsEnabled = !string.IsNullOrWhiteSpace(_currentPdfPath) && File.Exists(_currentPdfPath);
    }

    private void ReloadCommands(string? selectId = null)
    {
        _commands = _commandStore.LoadAll();
        CommandsList.ItemsSource = _commands;
        if (!string.IsNullOrWhiteSpace(selectId))
            CommandsList.SelectedItem = _commands.FirstOrDefault(c => string.Equals(c.Id, selectId, StringComparison.OrdinalIgnoreCase));
        else if (_commands.Count > 0 && CommandsList.SelectedIndex < 0)
            CommandsList.SelectedIndex = 0;
    }

    private void ReloadToolSets(string? selectId = null)
    {
        var state = _toolSetStore.LoadState();
        _toolSets = state.Sets;
        ToolSetsList.ItemsSource = _toolSets;
        var target = selectId ?? state.ActiveSetId;
        if (!string.IsNullOrWhiteSpace(target))
            ToolSetsList.SelectedItem = _toolSets.FirstOrDefault(s => string.Equals(s.Id, target, StringComparison.OrdinalIgnoreCase));
        else if (_toolSets.Count > 0 && ToolSetsList.SelectedIndex < 0)
            ToolSetsList.SelectedIndex = 0;
    }

    private void CommandSelected(object sender, SelectionChangedEventArgs e)
    {
        if (CommandsList.SelectedItem is not CustomCommandDefinition cmd) return;
        CommandNameBox.Text = cmd.Name;
        CommandCategoryBox.Text = cmd.Category;
        StepTypeChoice.SelectedValue = cmd.StepType;
        DefaultParamBox.Text = cmd.DefaultParameter ?? "";
        PromptParamCheck.IsChecked = cmd.PromptForParameter;
    }

    private void StepTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StepTypeChoice.SelectedItem is GuidedStepType step)
        {
            DefaultParamBox.IsEnabled = step.UsesText;
            PromptParamCheck.IsEnabled = step.UsesText && step.Id != "instruction";
            if (!step.UsesText) PromptParamCheck.IsChecked = false;
        }
    }

    private void NewCommandClick(object sender, RoutedEventArgs e)
    {
        CommandsList.SelectedIndex = -1;
        CommandNameBox.Clear();
        CommandCategoryBox.Text = "Personalizado";
        StepTypeChoice.SelectedIndex = 0;
        DefaultParamBox.Clear();
        PromptParamCheck.IsChecked = false;
        CommandNameBox.Focus();
    }

    internal CustomCommandDefinition SaveCurrentCommand()
    {
        var existing = CommandsList.SelectedItem as CustomCommandDefinition;
        var id = existing?.Id ?? "cmd-" + Guid.NewGuid().ToString("N")[..8];
        var stepId = StepTypeChoice.SelectedValue as string ?? GuidedAction.Types[0].Id;
        var def = new CustomCommandDefinition(
            id,
            CommandNameBox.Text.Trim(),
            string.IsNullOrWhiteSpace(CommandCategoryBox.Text) ? "Personalizado" : CommandCategoryBox.Text.Trim(),
            stepId,
            string.IsNullOrWhiteSpace(DefaultParamBox.Text) ? null : DefaultParamBox.Text.Trim(),
            PromptParamCheck.IsChecked == true);
        _commandStore.Save(def);
        ReloadCommands(def.Id);
        StatusText.Text = $"Comando «{def.Name}» salvo.";
        return def;
    }

    private void SaveCommandClick(object sender, RoutedEventArgs e)
    {
        try { SaveCurrentCommand(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void DeleteCommandClick(object sender, RoutedEventArgs e)
    {
        if (CommandsList.SelectedItem is not CustomCommandDefinition cmd) return;
        _commandStore.Delete(cmd.Id);
        ReloadCommands();
        StatusText.Text = $"Comando «{cmd.Name}» removido.";
    }

    internal async Task<string> ExecuteCurrentCommandToFolderAsync(string destinationFolder, string? parameterOverride = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_currentPdfPath) || !File.Exists(_currentPdfPath))
            throw new InvalidOperationException("Abra um PDF antes de executar o comando.");
        var def = CommandsList.SelectedItem as CustomCommandDefinition ?? SaveCurrentCommand();
        var generated = await CustomCommandStore.ExecuteOnCopyAsync(def, _currentPdfPath, destinationFolder, parameterOverride, ct);
        LastGeneratedPdfPath = generated;
        StatusText.Text = $"Cópia gerada em {Path.GetFileName(generated)}.";
        return generated;
    }

    private async void RunCommandClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog { Title = "Escolha a pasta de destino para a cópia" };
            if (dialog.ShowDialog(this) != true) return;
            await ExecuteCurrentCommandToFolderAsync(dialog.FolderName, DefaultParamBox.Text);
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void ExportCommandsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Exportar comandos personalizados",
            Filter = "JSON (*.json)|*.json",
            FileName = "comandos-personalizados.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        _commandStore.ExportToFile(dialog.FileName);
        StatusText.Text = $"Comandos exportados para {Path.GetFileName(dialog.FileName)}.";
    }

    private void ImportCommandsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Importar comandos personalizados",
            Filter = "JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _commandStore.ImportFromFile(dialog.FileName);
            ReloadCommands();
            StatusText.Text = "Comandos importados com sucesso.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void ToolSetSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ToolSetsList.SelectedItem is not CustomToolSet set) return;
        ToolSetNameBox.Text = set.Name;
        ToolSetDescBox.Text = set.Description;
        ToolSetIdsBox.Text = string.Join(Environment.NewLine, set.ToolIds);
    }

    private void NewToolSetClick(object sender, RoutedEventArgs e)
    {
        ToolSetsList.SelectedIndex = -1;
        ToolSetNameBox.Clear();
        ToolSetDescBox.Clear();
        ToolSetIdsBox.Text = "document-content-search\nfind-replace";
        ToolSetNameBox.Focus();
    }

    internal CustomToolSet SaveCurrentToolSet()
    {
        var existing = ToolSetsList.SelectedItem as CustomToolSet;
        var id = existing?.Id ?? "set-" + Guid.NewGuid().ToString("N")[..8];
        var ids = ToolSetIdsBox.Text
            .Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var set = new CustomToolSet(id, ToolSetNameBox.Text.Trim(), ToolSetDescBox.Text.Trim(), ids);
        _toolSetStore.SaveSet(set);
        ReloadToolSets(set.Id);
        StatusText.Text = $"Conjunto «{set.Name}» salvo ({set.ToolIds.Count} ferramenta(s)).";
        return set;
    }

    private void SaveToolSetClick(object sender, RoutedEventArgs e)
    {
        try { SaveCurrentToolSet(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void DeleteToolSetClick(object sender, RoutedEventArgs e)
    {
        if (ToolSetsList.SelectedItem is not CustomToolSet set) return;
        _toolSetStore.DeleteSet(set.Id);
        ReloadToolSets();
        StatusText.Text = $"Conjunto «{set.Name}» removido.";
    }

    internal CustomToolSet ActivateSelectedOrCurrentToolSet()
    {
        var set = ToolSetsList.SelectedItem as CustomToolSet ?? SaveCurrentToolSet();
        _toolSetStore.SetActiveSet(set.Id);
        LastActivatedToolSet = set;
        _onActivateToolSet?.Invoke(set);
        StatusText.Text = $"Conjunto «{set.Name}» ativado na barra de ferramentas.";
        return set;
    }

    private void ActivateToolSetClick(object sender, RoutedEventArgs e)
    {
        try { ActivateSelectedOrCurrentToolSet(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void ExportToolSetClick(object sender, RoutedEventArgs e)
    {
        if (ToolSetsList.SelectedItem is not CustomToolSet set) return;
        var dialog = new SaveFileDialog
        {
            Title = "Exportar conjunto de ferramentas",
            Filter = "JSON (*.json)|*.json",
            FileName = $"{set.Id}.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        _toolSetStore.ExportSet(set.Id, dialog.FileName);
        StatusText.Text = $"Conjunto exportado para {Path.GetFileName(dialog.FileName)}.";
    }

    private void ImportToolSetClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Importar conjunto de ferramentas",
            Filter = "JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var state = _toolSetStore.ImportSet(dialog.FileName);
            ReloadToolSets(state.Sets.LastOrDefault()?.Id);
            StatusText.Text = "Conjunto importado com sucesso.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        try { DialogResult = true; }
        catch (InvalidOperationException) { Close(); }
    }
}
