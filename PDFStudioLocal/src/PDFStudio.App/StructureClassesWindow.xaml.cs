using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using PDFStudio.Core.Compliance;

namespace PDFStudio.App;

internal partial class StructureClassesWindow : Window
{
    private readonly StructureClassMap _map;
    private StructureClassMap.Entry? _selected;
    private bool _loading;
    private const string Sample = "{\n  \"/O\": \"/Layout\",\n  \"/TextAlign\": \"/Start\"\n}";
    private sealed record Choice(string Label,string Name);
    private sealed record Property(string Label,string Owner,string Key,Choice[] Values);
    private static readonly Property[] Properties = [
        new("Alinhamento","/Layout","/TextAlign",[new("Início","/Start"),new("Centro","/Center"),new("Fim","/End"),new("Justificado","/Justify")]),
        new("Posicionamento","/Layout","/Placement",[new("Em linha","/Inline"),new("Em bloco","/Block"),new("Antes","/Before"),new("No início","/Start"),new("No fim","/End")]),
        new("Cabeçalho da tabela","/Table","/Scope",[new("Linha","/Row"),new("Coluna","/Column"),new("Ambos","/Both")])
    ];
    internal StructureClassMap.Change? Result { get; private set; }

    internal StructureClassesWindow(StructureClassMap map, string? tag)
    {
        _map = map;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .9);
        Assigned.Content = tag == null ? "Aplicar à tag selecionada" : $"Aplicar à tag {tag}";
        Assigned.IsEnabled = map.HasSelectedTag;
        Classes.ItemsSource = map.Entries;
        PropertyChoice.DisplayMemberPath = ValueChoice.DisplayMemberPath = "Label";
        PropertyChoice.ItemsSource = Properties;
        PropertyChoice.SelectedIndex = 0;
        Classes.SelectedItem = map.Entries.FirstOrDefault(e => e.OnSelectedTag) ?? map.Entries.FirstOrDefault();
        Populate();
    }
    private void SelectClass(object sender, RoutedEventArgs e) => Populate();
    private void Populate()
    {
        _loading = true;
        _selected = Classes.SelectedItem as StructureClassMap.Entry;
        ClassName.Text = _selected?.Name ?? "";
        Attributes.Text = _selected?.Attributes ?? Sample;
        Assigned.IsChecked = _selected?.OnSelectedTag == true;
        Uses.Text = _selected == null ? "Nova classe" : $"Tags que usam esta classe: {_selected.Uses}";
        LoadQuickValue();
        _loading = false;
        Edited(this,new RoutedEventArgs());
    }
    private void NewClass(object sender, RoutedEventArgs e) { Classes.SelectedIndex = -1; ClassName.Focus(); }
    private void Edited(object sender, RoutedEventArgs e)
    {
        if (_loading || Error == null) return;
        bool dirty = ClassName.Text != (_selected?.Name ?? "") || Attributes.Text != (_selected?.Attributes ?? Sample) ||
            (Assigned.IsChecked == true) != (_selected?.OnSelectedTag == true);
        Classes.IsEnabled = _map.Entries.Count > 0 && !dirty;
        NewButton.IsEnabled = DeleteButton.IsEnabled = _selected != null && !dirty;
        Error.Text = "";
    }
    private void SelectProperty(object sender,RoutedEventArgs e)
    {
        if (PropertyChoice.SelectedItem is not Property property) return;
        ValueChoice.ItemsSource = property.Values;
        LoadQuickValue();
    }
    private static IEnumerable<JsonObject> Dictionaries(JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonObject>() : node is JsonObject obj ? [obj] : [];
    private static JsonObject? FindOwner(JsonNode? node, Property property) =>
        Dictionaries(node).Where(d => d["/O"] is JsonValue v && v.TryGetValue<string>(out var owner) && owner == property.Owner)
            .OrderBy(d => d.ContainsKey(property.Key)).LastOrDefault();
    private void LoadQuickValue()
    {
        if (PropertyChoice.SelectedItem is not Property property) return;
        JsonNode? node;
        try { node = JsonNode.Parse(Attributes.Text); } catch (JsonException) { node = null; }
        var current = FindOwner(node,property)?[property.Key]?.ToString();
        ValueChoice.SelectedItem = property.Values.FirstOrDefault(v => v.Name == current);
    }
    private void SetQuickAttribute(object sender,RoutedEventArgs e)
    {
        if (PropertyChoice.SelectedItem is not Property property || ValueChoice.SelectedItem is not Choice value)
        { Error.Text = "Escolha o valor do atributo."; return; }
        try
        {
            var node = JsonNode.Parse(Attributes.Text) ?? throw new JsonException();
            var owner = FindOwner(node,property);
            if (owner == null)
            {
                owner = new JsonObject { ["/O"] = property.Owner };
                if (node is JsonArray array) array.Add(owner); else node = new JsonArray(node,owner);
            }
            owner[property.Key] = value.Name;
            Attributes.Text = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException) { Error.Text = "Confira os atributos em JSON antes de definir outro valor."; }
    }
    private void ApplyClass(object sender, RoutedEventArgs e) => Finish(false);
    private void DeleteClass(object sender, RoutedEventArgs e) => Finish(true);
    private void Finish(bool remove)
    {
        var change = new StructureClassMap.Change(_selected?.Name, ClassName.Text, Attributes.Text, remove, Assigned.IsChecked == true);
        try { _map.Validate(change); Result = change; DialogResult = true; }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
        { Error.Text = ex.Message; if (ex is JsonException) Advanced.IsExpanded = true; }
    }
}
