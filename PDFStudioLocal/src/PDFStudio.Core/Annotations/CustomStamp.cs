using System.Text.Json.Nodes;
using System.Globalization;
using PDFStudio.Core.Editing;

namespace PDFStudio.Core.Annotations;

public sealed record CustomStamp(string Name, string Format, double AspectRatio, byte[] Content)
{
    public static void ExtractArtwork(string pdf, int page, string output)
    {
        // A stamp appearance paints page contents. Incorporate visible annotations and filled widgets first.
        var result = new QpdfTool().Run(["--warning-exit-0", "--generate-appearances", "--flatten-annotations=screen",
            "--empty", "--pages", Path.GetFullPath(pdf), page.ToString(CultureInfo.InvariantCulture), "--", Path.GetFullPath(output)], default);
        if (!result.Success) throw new InvalidDataException($"Não foi possível importar a página {page}. {result.StandardError.Trim()}");
    }

    public async Task PlaceAsync(string source, int page, double left, double top, double width, double height,
        string author, string output, CancellationToken token)
    {
        if (Format is not (".pdf" or ".png" or ".jpg") || !double.IsFinite(AspectRatio) || AspectRatio <= 0)
            throw new InvalidDataException("Arte de carimbo inválida.");
        double w = Math.Min(width, height * AspectRatio), h = w / AspectRatio;
        left += (width - w) / 2;
        top += (height - h) / 2;
        var folder = Directory.CreateTempSubdirectory("pdfstudio-carimbo-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "documento.pdf", token).ConfigureAwait(false);
            var asset = "arte" + Format;
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName, asset), Content, token).ConfigureAwait(false);
            await PdfCraftCommands.RunAsync(folder, [
                new JsonObject { ["tool"]="doc_open", ["args"]=new JsonObject { ["path"]="documento.pdf" } },
                new JsonObject { ["tool"]="stamp_custom", ["args"]=new JsonObject { ["doc"]=1, ["page"]=page,
                    ["path"]=asset, ["name"]=Name, ["author"]=author, ["rect"]=new JsonArray(left,top,left+w,top+h) } },
                new JsonObject { ["tool"]="doc_save", ["args"]=new JsonObject { ["doc"]=1, ["path"]="saida.pdf" } }
            ], token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(Path.Combine(folder.FullName,"saida.pdf"), output);
        }
        finally { folder.Delete(true); }
    }
}
