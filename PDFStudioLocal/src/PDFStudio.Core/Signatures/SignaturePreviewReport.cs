using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Signatures;

public static class SignaturePreviewReport
{
    // Start at the current catalog. Earlier incremental revisions may contain discarded actions.
    public static IReadOnlyDictionary<string, int> Inspect(string path, CancellationToken token)
    {
        var pdf = QpdfInventory.Read(path, token);
        var counts = new SortedDictionary<string, int>(StringComparer.CurrentCulture);
        var pending = new Stack<JsonNode>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { pdf.CatalogId };
        pending.Push(pdf.Dictionary(pdf.CatalogId));
        void Count(string kind) => counts[kind] = counts.GetValueOrDefault(kind) + 1;
        void Push(JsonNode? value)
        {
            if (QpdfInventory.Reference(value) is { } id)
            {
                if (!visited.Add(id)) return;
                var entry = pdf.Entry(id);
                value = entry["value"] ?? entry["stream"]?["dict"];
            }
            if (value is JsonObject or JsonArray || QpdfInventory.Reference(value) != null) pending.Push(value!);
        }
        while (pending.TryPop(out var node))
        {
            token.ThrowIfCancellationRequested();
            if (node is JsonArray array)
            {
                foreach (var item in array) Push(item);
                continue;
            }
            if (node is not JsonObject dict) { Push(node); continue; }
            string? Name(string key) => pdf.Resolve(dict[key]) is JsonValue name && name.TryGetValue<string>(out var str) ? str : null;
            switch (Name("/S"))
            {
                case "/JavaScript": Count("Ações JavaScript"); break;
                case "/URI": case "/Launch": case "/GoToR": case "/SubmitForm": case "/ImportData":
                    Count("Ações que acessam endereços, arquivos ou formulários externos"); break;
                case "/SetOCGState": case "/Hide": case "/ResetForm":
                    Count("Ações que alteram a apresentação ou o formulário"); break;
            }
            if (Name("/Type") == "/OCG") Count("Camadas com visibilidade configurável");
            if (dict.ContainsKey("/EF")) Count("Referências a arquivos incorporados");
            if (dict.ContainsKey("/XFA")) Count("Formulários XFA");
            if (dict.ContainsKey("/FT")) Count("Declarações de campos de formulário");
            if (Name("/Subtype") is "/Movie" or "/Sound" or "/Screen" or "/RichMedia" or "/3D") Count("Anotações de mídia ou 3D");
            if (dict.ContainsKey("/Rect") && dict.ContainsKey("/Subtype") && pdf.Resolve(dict["/F"]) is JsonValue flags &&
                flags.TryGetValue<int>(out int value) && (value & 35) != 0) Count("Anotações com visibilidade restrita");
            foreach (var pair in dict) Push(pair.Value);
        }
        return counts;
    }
}
