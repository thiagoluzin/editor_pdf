using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Forms;

public static class FormFieldVisibility
{
    public static int Apply(string source, IReadOnlyList<string> targets, bool hide, string destination, CancellationToken token)
    {
        if (targets.Count == 0) return 0;
        var listing = new QpdfTool().Run(["--json", "--json-key=acroform", source], token);
        if (!listing.Success) throw new IOException(listing.StandardError);
        var fields = JsonNode.Parse(listing.StandardOutput)!["acroform"]!["fields"]!.AsArray();
        var changes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if ((string?)field?["fullname"] is not { } name ||
                !targets.Any(t => name == t || name.StartsWith(t + ".", StringComparison.Ordinal))) continue;
            var annotation = field!["annotation"];
            if ((string?)annotation?["object"] is not { } reference) continue;
            int flags = (int?)annotation["annotationflags"] ?? 0;
            int next = hide ? flags | 2 : flags & ~2;
            if (next != flags) changes[reference] = next;
        }
        if (changes.Count == 0) return 0;
        var update = new PdfCatalogUpdate(source, token);
        foreach (var (reference, widget) in update.ReadDictionaries(changes.Keys))
        {
            if ((string?)widget["/Subtype"] != "/Widget") throw new InvalidDataException("A anotação selecionada não é um campo do formulário.");
            widget["/F"] = changes[reference];
            update.SetDictionary(reference, widget);
        }
        var work = Directory.CreateTempSubdirectory("pdfstudio-visibilidade-");
        try { update.Write(work.FullName, destination, "1.2"); }
        finally { work.Delete(true); }
        return changes.Count;
    }
}
