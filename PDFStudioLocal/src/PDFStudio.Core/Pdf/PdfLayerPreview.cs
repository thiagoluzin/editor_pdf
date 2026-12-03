using System.Text.Json.Nodes;

namespace PDFStudio.Core.Pdf;

public sealed class PdfLayerPreview : IDisposable
{
    public sealed record Layer(string Name, bool Initial, bool Visible);
    public sealed record Row(string Name, int? LayerNumber, int Depth);
    private readonly DirectoryInfo _folder;
    public IReadOnlyList<Layer> Layers { get; }
    public IReadOnlyList<Row> Order { get; }
    public IReadOnlyList<PdfSize> Pages { get; }

    private PdfLayerPreview(DirectoryInfo folder, JsonNode info)
    {
        _folder = folder;
        Layers = (info["layers"]?.AsArray() ?? []).Select(item =>
            new Layer((string)item!["name"]!, (bool)item["initial"]!, (bool)item["visible"]!)).ToArray();
        Order = (info["layer_order"]?.AsArray() ?? []).Select(item =>
            new Row((string?)item!["name"] ?? (string?)item["label"] ?? "", (int?)item["layer"], (int?)item["depth"] ?? 0)).ToArray();
        Pages = info["pages"]!.AsArray().Select(item => new PdfSize((double)item!["width"]!, (double)item["height"]!)).ToArray();
    }

    private static JsonObject Open() => new() { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = "documento.pdf" } };

    public static async Task<PdfLayerPreview> OpenAsync(string source, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-camadas-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "documento.pdf", token).ConfigureAwait(false);
            var info = await PdfCraftCommands.RunAsync(folder, [Open(), new JsonObject
                { ["tool"] = "doc_info", ["args"] = new JsonObject { ["doc"] = 1 } }], token).ConfigureAwait(false);
            return new PdfLayerPreview(folder, info[1]!["result"]![0]!);
        }
        catch { folder.Delete(true); throw; }
    }

    public async Task<byte[]> RenderAsync(int page, IReadOnlyList<bool> visible, CancellationToken token)
    {
        if (page < 1 || page > Pages.Count || visible.Count != Layers.Count) throw new ArgumentOutOfRangeException();
        JsonArray steps = [Open()];
        for (int i = 0; i < visible.Count; i++)
        {
            if (visible[i] == Layers[i].Visible) continue;
            steps.Add(new JsonObject { ["tool"] = "layer_set", ["args"] = new JsonObject
                { ["doc"] = 1, ["layer"] = i + 1, ["visible"] = visible[i] } });
        }
        var name = Guid.NewGuid().ToString("N") + ".png";
        var path = Path.Combine(_folder.FullName, name);
        var size = Pages[page - 1];
        double dpi = Math.Clamp(72 * 1500 / Math.Max(size.Width, size.Height), 1, 144);
        steps.Add(new JsonObject { ["tool"] = "page_render", ["out"] = name, ["args"] = new JsonObject
            { ["doc"] = 1, ["page"] = page, ["dpi"] = dpi } });
        try
        {
            await PdfCraftCommands.RunAsync(_folder, steps, token).ConfigureAwait(false);
            return await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        }
        finally { File.Delete(path); }
    }

    public void Dispose() => _folder.Delete(true);
}
