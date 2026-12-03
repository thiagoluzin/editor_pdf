using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

public enum FieldArrangement { Left, Right, Top, Bottom, CenterX, CenterY, HorizontalGaps, VerticalGaps, Width, Height, Size }

public sealed record FieldLayoutSelection(PdfFormField Anchor, IReadOnlyList<PdfFormField> Fields, FieldArrangement Arrangement);

public static class FormFieldLayout
{
    public static int Apply(string source, ModelMatrix displayToPage, FieldLayoutSelection selection,
        string destination, CancellationToken token)
    {
        var fields = selection.Fields.Distinct().ToArray();
        var anchor = selection.Anchor;
        if (fields.Length < 2 || !fields.Contains(anchor) || fields.Any(f => f.IsNew || f.PageIndex != anchor.PageIndex))
            throw new ArgumentException("Selecione campos da mesma página e um deles como referência.");
        if (!displayToPage.TryInvert(out var toDisplay))
            throw new InvalidDataException("Não foi possível determinar as coordenadas da página.");
        var positions = fields.ToDictionary(f => f, f => toDisplay.TransformBounds(f.Bounds));
        var target = positions[anchor];
        var operation = selection.Arrangement;
        if (operation is FieldArrangement.HorizontalGaps or FieldArrangement.VerticalGaps)
        {
            if (fields.Length < 3) throw new ArgumentException("Selecione três ou mais campos para distribuir.");
            bool horizontal = operation == FieldArrangement.HorizontalGaps;
            var ordered = fields.OrderBy(f => horizontal ? positions[f].Left : -positions[f].Top).ToArray();
            var first = positions[ordered[0]];
            var last = positions[ordered[^1]];
            double span = horizontal ? last.Right - first.Left : first.Top - last.Bottom;
            double gap = (span - positions.Values.Sum(b => horizontal ? b.Width : b.Height)) / (ordered.Length - 1);
            double cursor = horizontal ? first.Right : first.Bottom;
            foreach (var field in ordered[1..^1])
            {
                var b = positions[field];
                positions[field] = horizontal ? b with { Left = cursor + gap } : b with { Bottom = cursor - gap - b.Height };
                cursor = horizontal ? positions[field].Right : positions[field].Bottom;
            }
        }
        else foreach (var field in fields.Where(f => f != anchor))
        {
            var b = positions[field];
            positions[field] = operation switch {
                FieldArrangement.Left => b with { Left = target.Left },
                FieldArrangement.Right => b with { Left = target.Right - b.Width },
                FieldArrangement.Top => b with { Bottom = target.Top - b.Height },
                FieldArrangement.Bottom => b with { Bottom = target.Bottom },
                FieldArrangement.CenterX => b with { Left = target.CenterX - b.Width / 2 },
                FieldArrangement.CenterY => b with { Bottom = target.CenterY - b.Height / 2 },
                FieldArrangement.Width => b with { Width = target.Width },
                FieldArrangement.Height => b with { Height = target.Height, Bottom = b.Top - target.Height },
                FieldArrangement.Size => b with { Width = target.Width, Height = target.Height, Bottom = b.Top - target.Height },
                _ => throw new ArgumentOutOfRangeException(nameof(selection))
            };
        }

        var update = new PdfCatalogUpdate(source, token);
        var listing = new QpdfTool().Run(["--json", "--json-key=pages", source], token);
        if (!listing.Success) throw new IOException(listing.StandardError);
        var pageReference = (string)JsonNode.Parse(listing.StandardOutput)!["pages"]![anchor.PageIndex]!["object"]!;
        var page = update.ReadDictionary(pageReference);
        var annots = page["/Annots"] is JsonValue indirect ? update.ReadValue((string)indirect!) : page["/Annots"];
        var references = annots!.AsArray().OfType<JsonValue>().Select(n => (string)n!).Distinct()
            .ToDictionary(r => int.Parse(r.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture));
        int changed = 0;
        foreach (var (field, box) in positions)
        {
            if (box == toDisplay.TransformBounds(field.Bounds)) continue;
            var reference = references[field.WidgetObjectNumber];
            var widget = update.ReadDictionary(reference);
            if ((string?)widget["/Subtype"] != "/Widget") throw new InvalidDataException("O campo selecionado mudou.");
            if (((int?)widget["/F"] & 128) == 128) throw new InvalidOperationException($"O campo «{field.DisplayName}» está bloqueado.");
            var rect = displayToPage.TransformBounds(box);
            widget["/Rect"] = new JsonArray(rect.Left, rect.Bottom, rect.Right, rect.Top);
            update.SetDictionary(reference, widget);
            changed++;
        }
        if (changed == 0) return 0;
        var work = Directory.CreateTempSubdirectory("pdfstudio-campos-");
        try { update.Write(work.FullName, destination, "1.3"); }
        finally { work.Delete(true); }
        return changed;
    }
}
