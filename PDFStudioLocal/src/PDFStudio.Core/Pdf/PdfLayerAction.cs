using System.Text.Json.Nodes;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Pdf;

public enum LayerOperation { ON, OFF, Toggle }
public sealed record LayerChange(string Reference, LayerOperation Operation);
public sealed record PdfLayerAction(IReadOnlyList<LayerChange> Changes, bool PreserveRadioGroups = true)
{
    internal static PdfLayerAction? Read(PdfDocument pdf, DictionaryToken action)
    {
        LayerOperation? operation = null;
        var changes = new List<LayerChange>();
        foreach (var token in PdfTokenNavigator.GetArray(pdf, action, "State"))
        {
            if (token is NameToken name)
            {
                operation = name.Data switch { "ON" => LayerOperation.ON, "OFF" => LayerOperation.OFF, "Toggle" => LayerOperation.Toggle, _ => null };
                if (operation == null) return null;
            }
            else if (operation.HasValue && PdfTokenNavigator.ReferenceOf(token) is { } reference)
                changes.Add(new(reference, operation.Value));
            else return null;
        }
        return changes.Count == 0 ? null : new(changes,
            PdfTokenNavigator.Resolve(pdf, PdfTokenNavigator.Get(action, "PreserveRB")) is not BooleanToken { Data: false });
    }
}

public sealed record PdfLayerChoice(string Reference, string Name);

public static class PdfLayerActions
{
    private static JsonObject Dictionary(PdfCatalogUpdate update, JsonNode? node) => node switch
    {
        JsonObject dict => dict.DeepClone().AsObject(),
        JsonValue reference => update.ReadDictionary((string)reference!),
        _ => new JsonObject()
    };

    private static JsonObject ViewConfiguration(PdfCatalogUpdate update, JsonObject properties)
    {
        foreach (var item in update.ReadArray(properties, "/Configs"))
        {
            var config = Dictionary(update, item);
            var intent = config["/Intent"];
            if (intent is JsonValue value && ((string)value!).EndsWith(" R", StringComparison.Ordinal)) intent = update.ReadValue((string)value!);
            bool view = intent is JsonArray list ? list.Any(n => (string?)n is "/View" or "/All") : (string?)intent is "/View" or "/All";
            if (view) return config;
        }
        return Dictionary(update, properties["/D"]);
    }

    public static IReadOnlyList<PdfLayerChoice> List(string source, CancellationToken token)
    {
        var update = new PdfCatalogUpdate(source, token);
        var properties = Dictionary(update, update.Catalog["/OCProperties"]);
        var references = update.ReadArray(properties, "/OCGs").Select(n => (string)n!).Distinct(StringComparer.Ordinal);
        return update.ReadDictionaries(references).Where(g => (string?)g.Dictionary["/Type"] == "/OCG")
            .Select(g => new PdfLayerChoice(g.Reference, ((string?)g.Dictionary["/Name"]) is { } name && name.StartsWith("u:")
                ? name[2..] : g.Reference)).ToArray();
    }

    // The render-only file uses the original references. The viewer keeps reading links and saving edits from its source revision.
    public static IReadOnlyDictionary<string, bool> WriteView(string source, string output, PdfLayerAction action,
        IReadOnlyDictionary<string, bool> previous, CancellationToken token, string? password = null)
    {
        var update = new PdfCatalogUpdate(source, token, password);
        var properties = Dictionary(update, update.Catalog["/OCProperties"]);
        var config = ViewConfiguration(update, properties);
        var groups = update.ReadArray(properties, "/OCGs").Select(n => (string)n!).ToHashSet(StringComparer.Ordinal);
        var previousOn = update.ReadArray(config, "/ON").Select(n => (string)n!).ToHashSet(StringComparer.Ordinal);
        var previousOff = update.ReadArray(config, "/OFF").Select(n => (string)n!).ToHashSet(StringComparer.Ordinal);
        var radio = update.ReadArray(config, "/RBGroups").Select(n => n is JsonArray a ? a : update.ReadValue((string)n!).AsArray())
            .Select(a => a.Select(n => (string)n!).ToArray()).ToArray();
        var overrides = new Dictionary<string, bool>(previous);
        var initialToggles = action.Changes.Where(c => c.Operation == LayerOperation.Toggle && !previous.ContainsKey(c.Reference))
            .Select(c => c.Reference).Where(groups.Contains).Distinct();
        var definitions = update.ReadDictionaries(initialToggles)
            .ToDictionary(g => g.Reference, g => g.Dictionary);
        var automatic = new Dictionary<string, bool>();
        foreach (var item in update.ReadArray(config, "/AS"))
        {
            var rule = Dictionary(update, item);
            if ((rule["/Event"] != null && (string?)rule["/Event"] != "/View") || rule["/View"] == null) continue;
            bool enabled = (string?)Dictionary(update, rule["/View"])["/ViewState"] != "/OFF";
            foreach (var group in update.ReadArray(rule, "/OCGs")) automatic[(string)group!] = enabled;
        }
        bool Visible(string reference)
        {
            if (overrides.TryGetValue(reference, out var visible)) return visible;
            var usage = Dictionary(update, definitions[reference]["/Usage"]);
            var view = Dictionary(update, usage["/View"]);
            if ((string?)view["/ViewState"] is { } state) return state != "/OFF";
            if (automatic.TryGetValue(reference, out var enabled)) return enabled;
            return !previousOff.Contains(reference) && (previousOn.Contains(reference) || (string?)config["/BaseState"] != "/OFF");
        }
        foreach (var change in action.Changes)
        {
            if (!groups.Contains(change.Reference)) continue;
            bool on = change.Operation == LayerOperation.ON || change.Operation == LayerOperation.Toggle && !Visible(change.Reference);
            overrides[change.Reference] = on;
            if (on && action.PreserveRadioGroups)
                foreach (var set in radio.Where(set => set.Contains(change.Reference)))
                    foreach (var peer in set.Where(p => p != change.Reference && groups.Contains(p))) overrides[peer] = false;
        }
        foreach (var (reference, group) in update.ReadDictionaries(overrides.Keys.Where(groups.Contains).Except(definitions.Keys)))
            definitions.Add(reference, group);
        foreach (var (reference, group) in definitions)
        {
            bool visible = overrides[reference];
            var usage = Dictionary(update, group["/Usage"]);
            var view = Dictionary(update, usage["/View"]);
            view["/ViewState"] = visible ? "/ON" : "/OFF";
            usage["/View"] = view;
            group["/Usage"] = usage;
            update.SetDictionary(reference, group);
        }
        var folder = Directory.CreateTempSubdirectory("pdfstudio-estado-camadas-");
        try { update.Write(folder.FullName, output, "1.5"); }
        finally { folder.Delete(true); }
        return overrides;
    }
}
