using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Editing;

public sealed record PdfPageExportOptions(string Format, string Pages = "", int Dpi = 150, int Quality = 85, int MinimumImageSize = 0);

public static class PdfPageExport
{
    public static bool IsTextFormat(string format) => format is "txt" or "html" or "rtf" or "md";

    public static async Task<string> ExportAsync(string source, string documentName, int pageCount, string directory,
        PdfPageExportOptions options, CancellationToken token, Action<string>? reportWarning = null)
    {
        if (!IsTextFormat(options.Format) && options.Format is not ("png" or "jpeg" or "jp2" or "tiff" or "images" or "ps" or "eps" or "svg")) throw new ArgumentException("Escolha um formato de exportação.");
        if (options.Format == "images" && options.MinimumImageSize < 0) throw new ArgumentException("Informe um tamanho mínimo de imagem igual ou superior a zero.");
        if (options.Format is ("png" or "jpeg" or "jp2" or "tiff") && (options.Dpi is < 18 or > 1200 || options.Quality is < 1 or > 100))
            throw new ArgumentException("A resolução aceita 18 a 1200 dpi e a qualidade JPEG, 1 a 100.");
        var range = PageRangeParser.Parse(string.IsNullOrWhiteSpace(options.Pages) ? $"1-{pageCount}" : options.Pages, pageCount);
        if (range.HasErrors) throw new ArgumentException(string.Join(Environment.NewLine, range.Errors));
        DirectoryInfo root = new(Path.GetFullPath(directory));
        if (!root.Exists) throw new DirectoryNotFoundException(root.FullName);
        var work = Directory.CreateTempSubdirectory("pdfstudio-exportar-");
        var pending = new DirectoryInfo(Path.Combine(root.FullName, ".pdfstudio-" + Guid.NewGuid().ToString("N")));
        try
        {
            pending.Create();
            await PdfCraftCommands.StageAsync(source, work, "documento.pdf", token).ConfigureAwait(false);
            var output = work.CreateSubdirectory("resultado");
            int? imageCount = null;
            string? warning = null;
            if (options.Format == "svg") await WriteSvgAsync(work, output, range, token).ConfigureAwait(false);
            else if (options.Format == "images")
            {
                // A replaced picture can still have an entry in /Resources even though no page draws it.
                var prepared = await Task.Run(() => new QpdfTool().Run([Path.Combine(work.FullName, "documento.pdf"),
                    "--remove-unreferenced-resources=yes", "--pages", ".", "1-z", "--", Path.Combine(work.FullName, "imagens.pdf")], token), token).ConfigureAwait(false);
                if (!prepared.Success) throw new InvalidDataException(prepared.StandardError);
                var steps = await PdfCraftCommands.RunAsync(work, [
                    new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = "imagens.pdf" } },
                    new JsonObject { ["tool"] = "doc_export_all_images", ["args"] = new JsonObject {
                        ["doc"] = 1, ["folder"] = output.Name, ["pages"] = JsonSerializer.SerializeToNode(range.Pages),
                        ["min_size"] = options.MinimumImageSize } }
                ], token).ConfigureAwait(false);
                var result = steps[1]!["result"]![0]!;
                imageCount = (int)result["count"]!;
                if (result["skipped"] is JsonArray { Count: > 0 } skipped)
                    warning = "Imagens omitidas: " + string.Join(" · ", skipped.Select(item => $"página {item?["page"]}: {item?["reason"]}").Distinct());
                if (imageCount == 0) throw new InvalidOperationException(warning ?? "Nenhuma imagem corresponde à seleção de páginas e ao tamanho mínimo.");
            }
            else if (IsTextFormat(options.Format) && options.Format != "txt") await WriteFormattedTextAsync(work, options.Format, range, pageCount, token).ConfigureAwait(false);
            else if (options.Format == "ps")
                await GhostscriptRunner.RunAsync(work.FullName, ["-sDEVICE=ps2write", "-dUseCropBox", "-dAutoRotatePages=/None",
                    "-sPageList=" + range.Normalized, "-sOutputFile=resultado/documento.ps", "-f", "documento.pdf"], token);
            else if (options.Format == "eps")
            {
                foreach (int page in range.Pages)
                    await GhostscriptRunner.RunAsync(work.FullName, ["-sDEVICE=eps2write", "-dUseCropBox", "-dAutoRotatePages=/None",
                        $"-dFirstPage={page}", $"-dLastPage={page}", $"-sOutputFile=resultado/pagina-{page:D4}.eps", "-f", "documento.pdf"], token);
            }
            else await WriteImagesOrTextAsync(work, output, options, range.Pages, token).ConfigureAwait(false);
            var files = output.GetFiles();
            if (files.Length != (imageCount ?? (IsTextFormat(options.Format) || options.Format == "ps" ? 1 : range.Pages.Count)))
                throw new InvalidDataException("O total de arquivos exportados divergiu do intervalo solicitado.");
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                await using var input = file.OpenRead();
                await using var copy = File.Open(Path.Combine(pending.FullName, file.Name), FileMode.CreateNew);
                await input.CopyToAsync(copy, token).ConfigureAwait(false);
            }
            var stem = Path.GetFileNameWithoutExtension(documentName) + " - " + (options.Format == "images" ? "Imagens incorporadas" : options.Format.ToUpperInvariant());
            for (int attempt = 1; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var dest = Path.Combine(root.FullName, attempt == 1 ? stem : $"{stem} ({attempt})");
                try { Directory.Move(pending.FullName, dest); }
                catch (IOException) when (Directory.Exists(dest) || File.Exists(dest)) { continue; }
                if (warning != null) reportWarning?.Invoke(warning);
                return dest;
            }
        }
        finally
        {
            try { if (Directory.Exists(pending.FullName)) Directory.Delete(pending.FullName, true); }
            finally { work.Delete(true); }
        }
    }

    private static async Task WriteFormattedTextAsync(DirectoryInfo work, string format, PageRangeParseResult range, int pageCount, CancellationToken token)
    {
        string input = "documento.pdf";
        if (range.Pages.Count != pageCount)
        {
            input = "selecionadas.pdf";
            var selected = await Task.Run(() => new QpdfTool().Run([Path.Combine(work.FullName, "documento.pdf"), "--pages", ".",
                range.Normalized, "--", Path.Combine(work.FullName, input)], token), token).ConfigureAwait(false);
            if (!selected.Success) throw new InvalidDataException(selected.StandardError);
        }
        var steps = await PdfCraftCommands.RunAsync(work, [
            new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = input } },
            new JsonObject { ["tool"] = "doc_export_office", ["args"] = new JsonObject { ["doc"] = 1, ["path"] = "resultado/documento." + format } }
        ], token).ConfigureAwait(false);
        if (steps[1]?["result"]?[0]?["truncated_pages"] is JsonArray { Count: > 0 } partialPages)
            throw new InvalidDataException($"O conteúdo excedeu o limite de exportação em {partialPages.Count} página(s). Tente um intervalo menor.");
    }

    private static async Task WriteSvgAsync(DirectoryInfo work, DirectoryInfo output, PageRangeParseResult range, CancellationToken token)
    {
        var parts = work.CreateSubdirectory("paginas");
        var split = await Task.Run(() => new QpdfTool().Run([Path.Combine(work.FullName, "documento.pdf"), "--pages", ".",
            range.Normalized, "--", "--split-pages=1", Path.Combine(parts.FullName, "folha-%d.pdf")], token), token).ConfigureAwait(false);
        if (!split.Success) throw new InvalidDataException(split.StandardError.Trim());
        var inputs = parts.GetFiles("folha-*.pdf").OrderBy(f => int.Parse(Path.GetFileNameWithoutExtension(f.Name)[6..],
            System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if (inputs.Length != range.Pages.Count) throw new InvalidDataException("Falha ao preparar as páginas do SVG.");
        for (int i = 0; i < inputs.Length; i++) inputs[i].MoveTo(Path.Combine(parts.FullName, $"pagina-{range.Pages[i]:D4}.pdf"));
        var profile = new Uri(work.CreateSubdirectory("perfil").FullName).AbsoluteUri;
        foreach (var group in inputs.Chunk(40))
        {
            var info = new ProcessStartInfo(BundledComponent.PathFor("libreoffice/program/soffice.com")) { WorkingDirectory = parts.FullName };
            foreach (var arg in new[] { "-env:UserInstallation=" + profile, "--headless", "--norestore", "--nodefault",
                         "--convert-to", "svg:draw_svg_Export", "--outdir", output.FullName }) info.ArgumentList.Add(arg);
            foreach (var page in group) info.ArgumentList.Add(page.Name);
            await BundledComponent.RunAsync(info, token).ConfigureAwait(false);
        }
    }

    private static async Task WriteImagesOrTextAsync(DirectoryInfo work, DirectoryInfo output, PdfPageExportOptions options,
        IReadOnlyList<int> pages, CancellationToken token)
    {
        var args = new JsonObject { ["doc"] = 1, ["pages"] = JsonSerializer.SerializeToNode(pages) };
        if (options.Format == "txt") args["path"] = "resultado/texto.txt";
        else
        {
            args["format"] = options.Format == "jp2" ? "png" : options.Format;
            args["dpi"] = options.Dpi;
            args["quality"] = options.Quality;
            args["folder"] = "resultado";
        }
        await PdfCraftCommands.RunAsync(work, [
            new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = "documento.pdf" } },
            new JsonObject { ["tool"] = options.Format == "txt" ? "doc_export_text" : "doc_export_images", ["args"] = args }
        ], token).ConfigureAwait(false);
        if (options.Format != "jp2") return;
        foreach (var png in output.GetFiles("*.png"))
        {
            await GeospatialMap.Run("gdal_translate", ["-q", "-of", "JP2OpenJPEG", "-co", "REVERSIBLE=YES", "-co", "QUALITY=100",
                png.FullName, Path.ChangeExtension(png.FullName, ".jp2")], null, token).ConfigureAwait(false);
            png.Delete();
        }
    }
}
