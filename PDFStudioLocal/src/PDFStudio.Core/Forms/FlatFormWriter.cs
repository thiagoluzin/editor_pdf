using System.Text.Json.Nodes;

namespace PDFStudio.Core.Forms;

public sealed record FlatFormMark(string Kind, double X, double Y, double Size, string? Text = null,
    byte[]? Picture = null, string? PictureExtension = null, bool Scanned = false, DateOnly? PlacedDate = null);

public static class FlatFormWriter
{
    public static async Task WriteAsync(string source, int pageNumber, IReadOnlyList<FlatFormMark> marks,
        bool flatten, string output, CancellationToken token)
    {
        if (pageNumber < 1 || marks.Count == 0) throw new ArgumentException("Escolha ao menos uma marca na página.");
        var folder = Directory.CreateTempSubdirectory("pdfstudio-preencher-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "origem.pdf", token).ConfigureAwait(false);
            static JsonObject Step(string name, JsonObject args) => new() { ["tool"] = name, ["args"] = args };
            var steps = new JsonArray(Step("doc_open", new() { ["path"] = "origem.pdf" }));
            foreach (var mark in marks)
            {
                var args = new JsonObject { ["doc"] = 1, ["page"] = pageNumber, ["type"] = mark.Kind, ["at"] = new JsonArray(mark.X, mark.Y) };
                if (mark.Kind is "text" or "date") args["font_size"] = mark.Size;
                if (mark.Kind == "date")
                {
                    if (mark.PlacedDate is { } date)
                    {
                        args["type"] = "text";
                        args["text"] = date.ToString("dd'/'MM'/'yyyy", System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else args["format"] = "dd/mm/yyyy";
                }
                if (mark.Text is not null) args["text"] = mark.Text;
                if (mark.Picture is { } picture)
                {
                    var name = $"{steps.Count}.{(mark.PictureExtension?.Equals(".png", StringComparison.OrdinalIgnoreCase) == true ? "png" : "jpg")}";
                    await File.WriteAllBytesAsync(Path.Combine(folder.FullName, name), picture, token).ConfigureAwait(false);
                    args["path"] = name;
                    args["scan"] = mark.Scanned;
                }
                steps.Add(Step("fill_sign_add", args));
            }
            steps.Add(Step("doc_save", new() { ["doc"] = 1, ["path"] = "preenchido.pdf", ["flatten_fill_sign"] = flatten }));
            var results = await PdfCraftCommands.RunAsync(folder, steps, token).ConfigureAwait(false);
            foreach (var result in results)
                if (result?["result"]?[0]?["warnings"] is JsonArray { Count: > 0 } warnings)
                    throw new InvalidDataException("O preenchimento não preservou todos os caracteres. " + string.Join(" ", warnings.Select(w => w?.ToString())));
            File.Move(Path.Combine(folder.FullName, "preenchido.pdf"), output);
        }
        finally { folder.Delete(true); }
    }
}
