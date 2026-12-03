using System.Text.Json.Nodes;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

public static class ImagePaintOrder
{
    public static async Task ChangeAsync(string source, PageModel page, ModelBounds bounds, string action,
        string output, CancellationToken token)
    {
        if (action is not ("bring_to_front" or "send_to_back" or "bring_forward" or "send_backward"))
            throw new ArgumentOutOfRangeException(nameof(action));
        var objects = await PdfObjectClipboard.ReadPageAsync(source, page, token).ConfigureAwait(false);
        var matches = objects.Where(obj => obj.Kind == "image" &&
            Math.Abs(obj.Bounds.Left - bounds.Left) < .6 && Math.Abs(obj.Bounds.Right - bounds.Right) < .6 &&
            Math.Abs(obj.Bounds.Top - bounds.Top) < .6 && Math.Abs(obj.Bounds.Bottom - bounds.Bottom) < .6).ToList();
        if (matches.Count != 1) throw new InvalidOperationException(matches.Count > 1
            ? "Duas imagens ocupam exatamente a mesma área. No editor integrado, selecione a imagem pela lista de objetos."
            : "A imagem selecionada não foi localizada na revisão atual.");
        var folder = Directory.CreateTempSubdirectory("pdfstudio-ordem-imagem-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "original.pdf", token).ConfigureAwait(false);
            static JsonObject Step(string tool, JsonObject args) => new() { ["tool"] = tool, ["args"] = args };
            await PdfCraftCommands.RunAsync(folder, [
                Step("doc_open", new() { ["path"] = "original.pdf" }),
                Step("image_edit", new() { ["doc"] = 1, ["page"] = page.PageIndex + 1, ["image"] = matches[0].Index, ["action"] = action }),
                Step("doc_save", new() { ["doc"] = 1, ["path"] = "resultado.pdf" })], token).ConfigureAwait(false);
            File.Move(Path.Combine(folder.FullName, "resultado.pdf"), output);
        }
        finally { folder.Delete(true); }
    }
}
