using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Compliance;

[Flags]
public enum PrintBoxRule { None = 0, SetTrim = 1, PreferTrim = 2, ClipToMedia = 4, SetBleed = 8, All = 15 }

public sealed record PrintBoxIssue(int Page, PrintBoxRule Rule, string Key, string Message);

public static class PrintBoxCorrections
{
    private readonly record struct Box(double Left,double Bottom,double Right,double Top)
    {
        public bool HasArea => Left < Right && Bottom < Top;
        public Box Intersect(Box b) => new(Math.Max(Left,b.Left),Math.Max(Bottom,b.Bottom),Math.Min(Right,b.Right),Math.Min(Top,b.Top));
        public Box Union(Box b) => new(Math.Min(Left,b.Left),Math.Min(Bottom,b.Bottom),Math.Max(Right,b.Right),Math.Max(Top,b.Top));
        public JsonArray ToArray() => new(Left,Bottom,Right,Top);
    }

    public static IReadOnlyList<PrintBoxIssue> Check(string file, PrintBoxRule rules, CancellationToken token) =>
        Process(file,rules,null,null,token);

    public static IReadOnlyList<PrintBoxIssue> Apply(string file,string output,PrintBoxRule rules,PrintBoxIssue? selected,CancellationToken token) =>
        Process(file,rules,selected,output,token);

    private static List<PrintBoxIssue> Process(string file,PrintBoxRule rules,PrintBoxIssue? selected,string? output,CancellationToken token)
    {
        var issues = new List<PrintBoxIssue>();
        if (rules == PrintBoxRule.None) return issues;
        if ((rules & ~PrintBoxRule.All) != 0) throw new InvalidDataException("Regra de correção desconhecida.");
        var pdf = QpdfInventory.Read(file,token);
        Box? Read(JsonNode? value)
        {
            if (pdf.Resolve(value) is not JsonArray { Count: 4 } array) return null;
            var coordinates = new double[4];
            for (int i=0;i<4;i++)
                if (pdf.Resolve(array[i]) is not JsonValue number || !number.TryGetValue<double>(out coordinates[i]) || !double.IsFinite(coordinates[i])) return null;
            var box = new Box(coordinates[0],coordinates[1],coordinates[2],coordinates[3]);
            return box.HasArea ? box : null;
        }
        JsonNode? Inherited(JsonObject page,string key)
        {
            var visited = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
            JsonObject? node = page;
            while (node != null && visited.Add(node))
            {
                if (node[key] is { } value) return value;
                node = pdf.Resolve(node["/Parent"]) as JsonObject;
            }
            return null;
        }
        var updates = new Dictionary<string,JsonObject>();
        for (int i=0;i<pdf.Pages.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            int pageNumber = i+1;
            if (selected != null && selected.Page != pageNumber) continue;
            string id = pdf.Pages[i];
            var page = pdf.Dictionary(id);
            bool Enabled(PrintBoxRule rule,string key) => rules.HasFlag(rule) && (selected == null || (rule == selected.Rule && key == selected.Key));
            var manual = new HashSet<string>();
            void Review(string key,string message)
            {
                if (manual.Add(key)) issues.Add(new(pageNumber,PrintBoxRule.None,key,message));
            }
            void Change(PrintBoxRule rule,string key,Box? rect,string message)
            {
                issues.Add(new(pageNumber,rule,key,message));
                // A reported occurrence must also be applicable on its own to this revision.
                if (output == null) return;
                if (rect is { } box) page[key] = box.ToArray();
                else page.Remove(key);
                updates[id] = page;
            }
            if (Read(Inherited(page,"/MediaBox")) is not { } media)
            {
                issues.Add(new(pageNumber,PrintBoxRule.None,"/MediaBox","MediaBox inválida. Defina o tamanho do papel antes de corrigir as caixas."));
                continue;
            }
            var cropValue = Inherited(page,"/CropBox");
            Box? visible = cropValue == null ? media : Read(cropValue)?.Intersect(media);
            if (rules.HasFlag(PrintBoxRule.ClipToMedia))
                foreach (string key in new[]{"/TrimBox","/ArtBox","/BleedBox"})
                {
                    if (!Enabled(PrintBoxRule.ClipToMedia,key) || page[key] == null) continue;
                    var original = Read(page[key]);
                    var clipped = original?.Intersect(media);
                    if (clipped is not { HasArea: true } valid)
                        Review(key,$"{key[1..]} sem interseção válida com o papel. Confira a página.");
                    else if (valid != original) Change(PrintBoxRule.ClipToMedia,key,valid,$"Limitar {key[1..]} à MediaBox.");
                }
            if (Enabled(PrintBoxRule.PreferTrim,"/ArtBox") && page["/ArtBox"] != null && page["/TrimBox"] != null)
            {
                if (Read(page["/TrimBox"]) is { } trim && trim.Intersect(media) == trim)
                    Change(PrintBoxRule.PreferTrim,"/ArtBox",null,"Conservar a TrimBox e remover a ArtBox concorrente.");
                else Review("/TrimBox","Confira a TrimBox antes de remover a ArtBox concorrente.");
            }
            if (Enabled(PrintBoxRule.SetTrim,"/TrimBox") && page["/TrimBox"] == null && page["/ArtBox"] == null)
            {
                if (visible is { HasArea: true } crop)
                    Change(PrintBoxRule.SetTrim,"/TrimBox",crop,"Definir a TrimBox pela área visível da página.");
                else Review("/CropBox","CropBox inválida. Confira a área visível antes de definir o acabamento.");
            }
            if (!Enabled(PrintBoxRule.SetBleed,"/BleedBox")) continue;
            var trimBox = Read(page["/TrimBox"]);
            var artBox = Read(page["/ArtBox"]);
            if ((page["/TrimBox"] != null && trimBox == null) || (page["/ArtBox"] != null && artBox == null))
            {
                Review("/BleedBox","Confira as caixas de acabamento inválidas antes de definir a sangria.");
                continue;
            }
            var finish = trimBox is { } t && artBox is { } a ? t.Union(a) : trimBox ?? artBox ?? visible;
            if (finish is not { HasArea: true } finished || finished.Intersect(media) != finished)
            {
                Review("/BleedBox","Confira a área de acabamento e os limites do papel antes de definir a sangria.");
                continue;
            }
            var previous = Read(page["/BleedBox"]);
            var baseBox = page["/BleedBox"] == null ? visible : previous;
            if (baseBox is not { HasArea: true } initial || initial.Intersect(media) != initial)
            {
                Review("/BleedBox","Confira a área de sangria existente antes de definir a BleedBox.");
                continue;
            }
            var extent = initial.Union(finished);
            if (extent != previous)
                Change(PrintBoxRule.SetBleed,"/BleedBox",extent,"Definir a BleedBox explícita para conter o acabamento e preservar a sangria existente.");
        }
        if (output != null && updates.Count > 0)
        {
            var workspace = Directory.CreateTempSubdirectory("pdfstudio-preflight-");
            try
            {
                var writer = new PdfCatalogUpdate(file,token);
                foreach (var (id,page) in updates) writer.SetDictionary(id,page.DeepClone().AsObject());
                writer.Write(workspace.FullName,output,"1.3");
            }
            finally { workspace.Delete(true); }
        }
        return issues;
    }
}
