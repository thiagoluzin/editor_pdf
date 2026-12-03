using System.Globalization;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

public sealed record FieldPlacement(int PageIndex, ModelBounds Bounds, int RotationDelta);

public static class DuplicateFormField
{
    public static void Write(string source, PdfFormField field, IReadOnlyList<FieldPlacement> placements,
        string destination, CancellationToken token)
    {
        if (placements.Count == 0 || placements.Select(p => p.PageIndex).Distinct().Count() != placements.Count)
            throw new ArgumentException("Selecione as páginas de destino.");
        var listing = new QpdfTool().Run(["--json", "--json-key=pages", source], token);
        if (!listing.Success) throw new IOException(listing.StandardError);
        var pages = JsonNode.Parse(listing.StandardOutput)!["pages"]!.AsArray().Select(p => (string)p!["object"]!).ToArray();
        var update = new PdfCatalogUpdate(source, token);
        int next = int.Parse(update.NextReference.Split(' ')[0], CultureInfo.InvariantCulture);
        string Allocate() => FormattableString.Invariant($"{checked(next++)} 0 R");
        var origin = update.ReadDictionary(pages[field.PageIndex]);
        string widgetRef = update.ReadArray(origin, "/Annots").OfType<JsonValue>().Select(n => (string)n!)
            .First(r => r.StartsWith(field.WidgetObjectNumber.ToString(CultureInfo.InvariantCulture) + " ", StringComparison.Ordinal));
        var widget = update.ReadDictionary(widgetRef);
        if ((string?)widget["/Subtype"] != "/Widget" || ((int?)widget["/F"] & 128) == 128)
            throw new InvalidOperationException("O campo selecionado mudou ou está bloqueado.");
        var formRef = update.Catalog["/AcroForm"] as JsonValue;
        var form = formRef is null ? update.Catalog["/AcroForm"]!.AsObject() : update.ReadDictionary((string)formRef!);
        string ownerRef;
        JsonObject owner;
        JsonArray kids;
        if (field.ParentFieldObjectNumber > 0)
        {
            ownerRef = (string)widget["/Parent"]!;
            owner = update.ReadDictionary(ownerRef);
            kids = update.ReadArray(owner, "/Kids");
            if (!kids.Any(k => (string?)k == widgetRef)) throw new InvalidDataException("O campo não contém a anotação selecionada.");
        }
        else
        {
            ownerRef = Allocate();
            owner = new JsonObject();
            string? ancestorRef = (string?)widget["/Parent"];
            var ancestor = ancestorRef is null ? form : update.ReadDictionary(ancestorRef);
            string key = ancestorRef is null ? "/Fields" : "/Kids";
            var siblings = update.ReadArray(ancestor, key);
            if (!Replace(siblings, widgetRef, ownerRef)) throw new InvalidDataException("O campo não consta na árvore do formulário.");
            ancestor[key] = siblings;
            if (ancestorRef is not null) update.SetDictionary(ancestorRef, ancestor);
            foreach (string property in new[] { "/FT","/Parent","/T","/TU","/TM","/Ff","/V","/DV","/DA","/Q","/DS","/RV","/MaxLen","/Opt","/TI","/I","/Lock","/SV" })
                Move(widget, owner, property);
            if (widget["/AA"] is { } actions)
            {
                var triggers = actions is JsonValue a ? update.ReadDictionary((string)a!) : actions.DeepClone().AsObject();
                var fieldTriggers = new JsonObject();
                foreach (string trigger in new[] { "/K", "/F", "/V", "/C" }) Move(triggers, fieldTriggers, trigger);
                if (fieldTriggers.Count > 0) owner["/AA"] = fieldTriggers;
                if (triggers.Count > 0) widget["/AA"] = triggers;
                else widget.Remove("/AA");
            }
            if (form["/CO"] is not null)
            {
                var order = update.ReadArray(form, "/CO");
                if (Replace(order, widgetRef, ownerRef)) form["/CO"] = order;
            }
            kids = new JsonArray(widgetRef);
            widget["/Parent"] = ownerRef;
            update.SetDictionary(widgetRef, widget);
            if (formRef is not null) update.SetDictionary((string)formRef!, form);
        }
        var faces = new Dictionary<(string, int), string>();
        foreach (var placement in placements)
        {
            if ((uint)placement.PageIndex >= pages.Length || placement.PageIndex == field.PageIndex || placement.Bounds.IsEmpty)
                throw new ArgumentException("Página ou posição de destino inválida.");
            string pageRef = pages[placement.PageIndex];
            var page = update.ReadDictionary(pageRef);
            var annots = update.ReadArray(page, "/Annots");
            string added = Allocate();
            var copy = widget.DeepClone().AsObject();
            copy.Remove("/StructParent");
            copy.Remove("/Popup");
            if (copy.ContainsKey("/NM")) copy["/NM"] = "u:" + Guid.NewGuid().ToString("D");
            var b = placement.Bounds;
            copy["/Rect"] = new JsonArray(b.Left, b.Bottom, b.Right, b.Top);
            copy["/P"] = pageRef;
            if (placement.RotationDelta != 0)
            {
                var mk = copy["/MK"] switch { JsonValue r => update.ReadDictionary((string)r!), JsonObject d => d.DeepClone().AsObject(), _ => new JsonObject() };
                mk["/R"] = (((int?)mk["/R"] ?? 0) + placement.RotationDelta + 360) % 360;
                copy["/MK"] = mk;
                if (copy["/AP"] is { } ap)
                    copy["/AP"] = RotateAppearances(update, ap, placement.RotationDelta, faces, Allocate);
            }
            update.SetDictionary(added, copy);
            annots.Add(added);
            page["/Annots"] = annots;
            update.SetDictionary(pageRef, page);
            kids.Add(added);
        }
        if (field.Kind == PdfFormFieldKind.RadioButton) owner["/Ff"] = field.OriginalFieldFlags | (1 << 25);
        owner["/Kids"] = kids;
        update.SetDictionary(ownerRef, owner);
        var work = Directory.CreateTempSubdirectory("pdfstudio-duplicar-campo-");
        try { update.Write(work.FullName, destination, "1.3"); }
        finally { work.Delete(true); }
    }

    private static JsonObject RotateAppearances(PdfCatalogUpdate update, JsonNode appearances, int rotation,
        Dictionary<(string, int), string> wrapped, Func<string> allocate)
    {
        var result = appearances is JsonValue r ? update.ReadDictionary((string)r!) : appearances.DeepClone().AsObject();
        foreach (string key in new[] { "/N", "/D", "/R" })
        {
            if (result[key] is not { } entry) continue;
            JsonNode? states = entry;
            if (entry is JsonValue reference)
            {
                var definition = update.ReadDefinition((string)reference!);
                if (definition["stream"] is not null) { result[key] = Wrap((string)reference!, definition); continue; }
                states = definition["value"];
            }
            if (states is not JsonObject options) continue;
            var rotated = new JsonObject();
            foreach (var (name, face) in options)
            {
                string stream = (string)face!;
                rotated[name] = Wrap(stream, null);
            }
            result[key] = rotated;
        }
        return result;

        string Wrap(string sourceReference, JsonObject? definition)
        {
            if (wrapped.TryGetValue((sourceReference, rotation), out var existing)) return existing;
            var dict = (definition ?? update.ReadDefinition(sourceReference))["stream"]!["dict"]!;
            double[] Numbers(JsonNode? node) => (node is JsonValue v ? update.ReadValue((string)v!) : node)!
                .AsArray().Select(n => (double)n!).ToArray();
            var corners = Numbers(dict["/BBox"]);
            var bbox = ModelBounds.FromEdges(corners[0], corners[1], corners[2], corners[3]);
            if (dict["/Matrix"] is { } matrix)
            {
                var m = Numbers(matrix);
                bbox = new ModelMatrix(m[0], m[1], m[2], m[3], m[4], m[5]).TransformBounds(bbox);
            }
            var turn = ModelMatrix.DisplayToPage(ModelBounds.Empty, rotation);
            string output = allocate();
            update.SetStream(output, new JsonObject {
                ["/Type"] = "/XObject", ["/Subtype"] = "/Form",
                ["/BBox"] = new JsonArray(bbox.Left, bbox.Bottom, bbox.Right, bbox.Top),
                ["/Matrix"] = new JsonArray(turn.A, turn.B, turn.C, turn.D, 0, 0),
                ["/Resources"] = new JsonObject { ["/XObject"] = new JsonObject { ["/Source"] = sourceReference } }
            }, "/Source Do\n"u8);
            wrapped[(sourceReference, rotation)] = output;
            return output;
        }
    }

    private static bool Replace(JsonArray list, string from, string to)
    {
        bool found = false;
        for (int i = 0; i < list.Count; i++)
            if ((string?)list[i] == from) { list[i] = to; found = true; }
        return found;
    }

    private static void Move(JsonObject from, JsonObject to, string key)
    {
        if (!from.Remove(key, out var value)) return;
        to[key] = value;
    }
}
