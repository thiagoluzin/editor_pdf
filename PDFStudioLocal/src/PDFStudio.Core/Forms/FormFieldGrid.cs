using System.Globalization;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

public sealed record FieldGridSelection(PdfFormField Field, int Rows, int Columns, double HorizontalGap, double VerticalGap);

public static class FormFieldGrid
{
    public static IReadOnlyList<ModelBounds> Positions(FieldGridSelection grid, ModelMatrix displayToPage, ModelBounds area)
    {
        if (grid.Rows < 1 || grid.Columns < 1 || (long)grid.Rows * grid.Columns is < 2 or > 10000)
            throw new ArgumentException("Escolha uma grade de 2 a 10.000 campos, contando o original.");
        if (!double.IsFinite(grid.HorizontalGap) || !double.IsFinite(grid.VerticalGap) || grid.HorizontalGap < 0 || grid.VerticalGap < 0)
            throw new ArgumentException("Os espaçamentos precisam ser números positivos ou zero.");
        if (!displayToPage.TryInvert(out var toDisplay)) throw new InvalidDataException("A página tem uma transformação inválida.");
        var start = toDisplay.TransformBounds(grid.Field.Bounds);
        double dx = start.Width + grid.HorizontalGap, dy = start.Height + grid.VerticalGap;
        if (start.IsEmpty || start.Left < area.Left - .01 || start.Top > area.Top + .01 ||
            start.Right + (grid.Columns - 1) * dx > area.Right + .01 || start.Bottom - (grid.Rows - 1) * dy < area.Bottom - .01)
            throw new ArgumentException("A grade ultrapassa a página. Reduza as linhas, colunas ou o espaçamento.");
        var positions = new List<ModelBounds>();
        for (int row = 0; row < grid.Rows; row++)
            for (int col = row == 0 ? 1 : 0; col < grid.Columns; col++)
                positions.Add(displayToPage.TransformBounds(start with { Left = start.Left + col * dx, Bottom = start.Bottom - row * dy }));
        return positions;
    }

    public static void Write(string source, FieldGridSelection grid, ModelMatrix displayToPage, ModelBounds area,
        string destination, CancellationToken token)
    {
        var positions = Positions(grid, displayToPage, area);
        var field = grid.Field;
        var listing = new QpdfTool().Run(["--json", "--json-key=pages", source], token);
        if (!listing.Success) throw new IOException(listing.StandardError);
        var pageRef = (string)JsonNode.Parse(listing.StandardOutput)!["pages"]![field.PageIndex]!["object"]!;
        var update = new PdfCatalogUpdate(source, token);
        int next = int.Parse(update.NextReference.Split(' ')[0], CultureInfo.InvariantCulture);
        string Allocate() => FormattableString.Invariant($"{checked(next++)} 0 R");
        var page = update.ReadDictionary(pageRef);
        var annotations = update.ReadArray(page, "/Annots");
        string widgetRef = annotations.OfType<JsonValue>().Select(v => (string)v!)
            .Single(r => r.StartsWith(field.WidgetObjectNumber.ToString(CultureInfo.InvariantCulture) + " ", StringComparison.Ordinal));
        var widget = update.ReadDictionary(widgetRef);
        if ((string?)widget["/Subtype"] != "/Widget" || (((int?)widget["/F"] ?? 0) & 128) != 0)
            throw new InvalidOperationException("O campo mudou ou está bloqueado.");
        bool shared = field.ParentFieldObjectNumber > 0;
        string ownerRef = shared ? (string)widget["/Parent"]! : widgetRef;
        var owner = shared ? update.ReadDictionary(ownerRef) : widget;
        if (field.Kind == PdfFormFieldKind.SignatureField && owner["/V"] != null)
            throw new InvalidOperationException("Escolha um campo de assinatura ainda vazio.");
        string? formRef = (string?)(update.Catalog["/AcroForm"] as JsonValue);
        var form = formRef == null ? update.Catalog["/AcroForm"]!.AsObject() : update.ReadDictionary(formRef);
        string? parentRef = (string?)owner["/Parent"];
        var parent = parentRef == null ? form : update.ReadDictionary(parentRef);
        string key = parentRef == null ? "/Fields" : "/Kids";
        var siblings = update.ReadArray(parent, key);
        if (!siblings.Any(s => (string?)s == ownerRef)) throw new InvalidDataException("Campo ausente da árvore do formulário.");
        var used = update.ReadDictionaries(siblings.Select(s => (string)s!))
            .Select(s => (string?)s.Dictionary["/T"]).ToHashSet(StringComparer.Ordinal);
        string stem = field.Name.Split('.').Last();
        var order = update.ReadArray(form, "/CO");
        int calcIndex = order.Select(n => (string?)n).ToList().IndexOf(ownerRef);
        var kids = shared ? update.ReadArray(owner, "/Kids") : null;
        int widgetIndex = kids?.Select(n => (string?)n).ToList().IndexOf(widgetRef) ?? 0;
        if (widgetIndex < 0) throw new InvalidDataException("O controle selecionado não pertence ao campo.");
        var radioOptions = field.Kind == PdfFormFieldKind.RadioButton ? update.ReadArray(owner, "/Opt") : null;
        for (int i = 0; i < positions.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            string copyRef = Allocate(), faceRef = shared ? Allocate() : copyRef;
            var copy = owner.DeepClone().AsObject();
            var face = shared ? widget.DeepClone().AsObject() : copy;
            if (shared)
            {
                copy["/Kids"] = new JsonArray(faceRef);
                face["/Parent"] = copyRef;
            }
            if (field.Kind == PdfFormFieldKind.RadioButton)
            {
                if (radioOptions is { Count: > 0 })
                    copy["/Opt"] = new JsonArray(radioOptions[widgetIndex]!.DeepClone());
                copy["/V"] = field.OriginalChecked ? "/" + field.OnState : "/Off";
                if ((string?)copy["/DV"] != "/" + field.OnState) copy.Remove("/DV");
            }
            string baseName = FormattableString.Invariant($"u:{stem}_{(i + 1) / grid.Columns + 1}_{(i + 1) % grid.Columns + 1}");
            string name = baseName;
            for (int n = 2; !used.Add(name); n++) name = FormattableString.Invariant($"{baseName}_{n}");
            copy["/T"] = name;
            copy.Remove("/TM");
            face.Remove("/StructParent");
            face.Remove("/Popup");
            if (face.ContainsKey("/NM")) face["/NM"] = "u:" + Guid.NewGuid().ToString("D");
            var rect = positions[i];
            face["/Rect"] = new JsonArray(rect.Left, rect.Bottom, rect.Right, rect.Top);
            face["/P"] = pageRef;
            update.SetDictionary(copyRef, copy);
            if (shared) update.SetDictionary(faceRef, face);
            annotations.Add(faceRef);
            siblings.Add(copyRef);
            if (calcIndex >= 0) order.Insert(++calcIndex, copyRef);
        }
        if (calcIndex >= 0) form["/CO"] = order;
        parent[key] = siblings;
        if (parentRef != null) update.SetDictionary(parentRef, parent);
        if (formRef != null) update.SetDictionary(formRef, form);
        page["/Annots"] = annotations;
        update.SetDictionary(pageRef, page);
        var work = Directory.CreateTempSubdirectory("pdfstudio-grade-");
        try { update.Write(work.FullName, destination, "1.3"); }
        finally { work.Delete(true); }
    }
}
