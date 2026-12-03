using System.Text.Json.Nodes;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.PageStamping;

public sealed record FileWatermark(string FilePath, int SourcePage = 1, string Pages = "", double Scale = 0.5,
    double Opacity = 0.35, double Rotation = 0, double OffsetX = 0, double OffsetY = 0, bool Behind = false,
    bool OnScreen = true, bool OnPaper = true)
{
    public async Task ApplyAsync(string source, int pageCount, string destination, CancellationToken token)
    {
        var range = PageRangeParser.Parse(string.IsNullOrWhiteSpace(Pages) ? $"1-{pageCount}" : Pages, pageCount);
        if (range.HasErrors) throw new ArgumentException(string.Join(Environment.NewLine, range.Errors));
        if (!OnScreen && !OnPaper) throw new ArgumentException("Escolha pelo menos uma forma de exibir a marca.");
        if (SourcePage < 1 || !double.IsFinite(Scale) || Scale is <= 0 or > 1 || !double.IsFinite(Opacity) || Opacity is < 0 or > 1 ||
            !double.IsFinite(Rotation) || !double.IsFinite(OffsetX) || !double.IsFinite(OffsetY))
            throw new ArgumentException("Verifique a página de origem, a escala, a opacidade e a posição da marca.");
        string extension = Path.GetExtension(FilePath).ToLowerInvariant();
        if (extension is not (".pdf" or ".png" or ".jpg" or ".jpeg"))
            throw new ArgumentException("Escolha uma imagem PNG, JPEG ou uma página de um PDF.");
        if (extension != ".pdf" && SourcePage != 1) throw new ArgumentException("Uma imagem tem apenas uma página.");
        var folder = Directory.CreateTempSubdirectory("pdfstudio-marca-");
        try
        {
            var file = "marca" + extension;
            await PdfCraftCommands.StageAsync(source, folder, "origem.pdf", token).ConfigureAwait(false);
            await PdfCraftCommands.StageAsync(FilePath, folder, file, token).ConfigureAwait(false);
            static JsonObject Step(string tool, JsonObject args) => new() { ["tool"] = tool, ["args"] = args };
            var options = new JsonObject
            {
                ["doc"] = 1, ["file"] = file, ["file_page"] = SourcePage, ["scale"] = Scale, ["opacity"] = Opacity,
                ["rotation"] = Rotation, ["offset_x"] = OffsetX, ["offset_y"] = OffsetY, ["behind"] = Behind,
                ["pages"] = new JsonArray(range.Pages.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray())
            };
            await PdfCraftCommands.RunAsync(folder, [
                Step("doc_open", new() { ["path"] = "origem.pdf" }), Step("doc_watermark", options),
                Step("doc_save", new() { ["doc"] = 1, ["path"] = "resultado.pdf" })], token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string result = Path.Combine(folder.FullName, "resultado.pdf");
            if (OnScreen && OnPaper) File.Move(result, destination);
            else await Task.Run(() => WatermarkVisibility.Apply(result, destination, range.Pages, this, folder, token), token).ConfigureAwait(false);
        }
        finally { folder.Delete(true); }
    }
}
