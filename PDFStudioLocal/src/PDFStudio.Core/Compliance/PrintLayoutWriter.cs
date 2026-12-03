using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Compliance;

public sealed record PrintLayoutOptions(string Layout = "fit", string Paper = "A4", string Pages = "", string Subset = "all",
    bool Reverse = false, string Orientation = "auto", double Scale = 100, int PerSheet = 2, bool Border = false,
    string Binding = "left", string BookletSubset = "both", double Overlap = 12, bool CutMarks = false,
    string Comments = "document-and-markups", bool AsImage = false, bool Grayscale = false, int Dpi = 150,
    int Copies = 1, bool Collate = true, string Duplex = "printer", bool PhysicalPageNumbers = false,
    PrintProductionMarks? Marks = null, string? SummaryTitle = null, bool PickTrayBySize = false)
{
    public static bool CanMatchPageSize(string layout) => layout is "fit" or "actual" or "shrink" or "custom";
    public bool MatchPageSize => PickTrayBySize && CanMatchPageSize(Layout);
}

public sealed record PrintProductionMarks(bool Trim, bool Bleed, bool Registration, bool ColorBars, bool PageInfo,
    double LineWeight, double Margin, string Label);

public static class PrintLayoutWriter
{
    public static Task CreatePreviewAsync(string source, PrintLayoutOptions options, string output, CancellationToken token) =>
        RunAsync(source, options, output, null, token);

    public static Task SendToPrinterAsync(string source, PrintLayoutOptions options, string printer, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printer);
        if (options.MatchPageSize)
            throw new ArgumentException("A impressão com papel por página exige a fila do Windows.", nameof(options));
        return RunAsync(source, options, null, printer, token);
    }

    private static async Task RunAsync(string source, PrintLayoutOptions options, string? output, string? printer, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-impressao-");
        try
        {
            if (options.PhysicalPageNumbers && !options.MatchPageSize && options.Comments != PrintCommentSummary.Mode && !string.IsNullOrWhiteSpace(options.Pages))
            {
                var normalized = Path.Combine(folder.FullName, "origem.pdf");
                var result = await Task.Run(() => new QpdfTool().Run(
                    ["--warning-exit-0", "--remove-page-labels", Path.GetFullPath(source), normalized], token), token).ConfigureAwait(false);
                if (!result.Success) throw new InvalidDataException(result.StandardError.Trim());
            }
            else await PdfCraftCommands.StageAsync(source, folder, "origem.pdf", token).ConfigureAwait(false);
            string printSource = "origem.pdf";
            if (options.Marks is { } marks)
            {
                if (options.Comments == "form-fields-only")
                {
                    printSource = await Task.Run(() => RemovePageContent(folder, token), token).ConfigureAwait(false);
                    // The document mode prints widgets and the new marks, and skips other annotations.
                    options = options with { Comments = "document" };
                }
                await PdfCraftCommands.RunAsync(folder, [
                    new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = printSource } },
                    new JsonObject { ["tool"] = "doc_printer_marks", ["args"] = new JsonObject {
                        ["doc"] = 1, ["trim"] = marks.Trim, ["bleed"] = marks.Bleed, ["registration"] = marks.Registration,
                        ["color_bars"] = marks.ColorBars, ["page_info"] = marks.PageInfo, ["label"] = marks.Label,
                        ["line_weight"] = marks.LineWeight, ["make_room"] = marks.Margin } },
                    new JsonObject { ["tool"] = "doc_save", ["args"] = new JsonObject { ["doc"] = 1, ["path"] = "marcas.pdf" } }
                ], token).ConfigureAwait(false);
                printSource = "marcas.pdf";
            }
            if (options.Comments == PrintCommentSummary.Mode)
            {
                printSource = await PrintCommentSummary.PrepareAsync(folder, printSource, options, token).ConfigureAwait(false);
                options = options with { Comments = "document-and-markups", Pages = "", Subset = "all", Reverse = false };
            }
            var args = new JsonObject
            {
                ["doc"] = 1, ["layout"] = options.Layout, ["paper"] = options.Paper, ["orientation"] = options.Orientation,
                ["subset"] = options.Subset, ["reverse"] = options.Reverse, ["comments_forms"] = options.Comments,
                ["as_image"] = options.AsImage, ["grayscale"] = options.Grayscale, ["dpi"] = options.Dpi,
            };
            if (!string.IsNullOrWhiteSpace(options.Pages)) args["pages"] = options.Pages.Trim();
            switch (options.Layout)
            {
                case "custom": args["scale"] = options.Scale; break;
                case "multiple": args["per_sheet"] = options.PerSheet; args["border"] = options.Border; break;
                case "booklet": args["binding"] = options.Binding; args["booklet_subset"] = options.BookletSubset; break;
                case "poster":
                    args["scale"] = options.Scale;
                    args["overlap"] = options.Overlap;
                    args["cut_marks"] = options.CutMarks;
                    break;
            }
            bool convertGray = options.Grayscale && !options.AsImage;
            bool repeatSheets = printer is not null && options.Copies > 1 && !options.Collate;
            if (printer is null || convertGray || repeatSheets) args["path"] = "folhas.pdf";
            else ConfigurePrinter(args, options, printer);
            if (options.MatchPageSize)
                await PrintPageSizesAsync(folder, printSource, args, options, token).ConfigureAwait(false);
            else await PrintAsync(folder, printSource, args, token).ConfigureAwait(false);
            var rendered = "folhas.pdf";
            if (convertGray)
            {
                rendered = "cinza.pdf";
                await GhostscriptRunner.RunAsync(folder.FullName,
                    ["-sDEVICE=pdfwrite", "-sColorConversionStrategy=Gray", "-dProcessColorModel=/DeviceGray",
                     "-dAutoRotatePages=/None", "-sOutputFile=cinza.pdf", "-f", "folhas.pdf"], token).ConfigureAwait(false);
            }
            if (repeatSheets)
            {
                await RepeatSheetsAsync(folder, rendered, options.Copies, token).ConfigureAwait(false);
                rendered = "copias.pdf";
            }
            if (printer is not null && (convertGray || repeatSheets))
            {
                var job = new JsonObject { ["doc"] = 1, ["layout"] = "actual", ["paper"] = options.Paper, ["orientation"] = "auto" };
                ConfigurePrinter(job, repeatSheets ? options with { Copies = 1, Collate = true } : options, printer);
                if (options.Layout == "booklet") job["duplex"] = options.BookletSubset == "both" ? "short-edge" : "off";
                await PrintAsync(folder, rendered, job, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            if (output is not null) File.Move(Path.Combine(folder.FullName, rendered), output);
        }
        finally { folder.Delete(true); }
    }

    private static async Task PrintPageSizesAsync(DirectoryInfo folder, string source, JsonObject args,
        PrintLayoutOptions options, CancellationToken token)
    {
        var info = await PdfCraftCommands.RunAsync(folder, [
            new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = source } },
            new JsonObject { ["tool"] = "doc_info", ["args"] = new JsonObject { ["doc"] = 1 } }], token).ConfigureAwait(false);
        var pages = info[1]!["result"]![0]!["pages"]!.AsArray();
        var labels = pages.Select(p => (string?)p!["label"] ?? ((int)p!["page"]!).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var selection = PrintCommentSummary.SelectPages(labels, options, token);
        string Paper(int page)
        {
            var item = pages[page - 1]!;
            return FormattableString.Invariant($"{(double)item["width"]!:0.######}x{(double)item["height"]!:0.######}pt");
        }
        string Local(string name) => Path.Combine(folder.FullName, name);
        var ordered = new (string File, int Sheet)[selection.Count];
        var commands = new JsonArray(new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = source } });
        int batch = 0;
        foreach (var group in selection.Select((page, position) => (page, position)).GroupBy(item => Paper(item.page)))
        {
            token.ThrowIfCancellationRequested();
            string sheets = $"folhas-{++batch}.pdf";
            var selected = group.ToArray();
            var perFormat = args.DeepClone().AsObject();
            // Parenthesized positions address physical pages even when printed page labels differ.
            perFormat["pages"] = string.Join(",", selected.Select(s => FormattableString.Invariant($"({s.page})")));
            perFormat["subset"] = "all";
            perFormat["reverse"] = false;
            perFormat["paper"] = group.Key;
            perFormat["path"] = sheets;
            commands.Add(new JsonObject { ["tool"] = "doc_print", ["args"] = perFormat });
            for (int i = 0; i < selected.Length; i++) ordered[selected[i].position] = (Local(sheets), i + 1);
        }
        await PdfCraftCommands.RunAsync(folder, commands, token).ConfigureAwait(false);
        if (batch == 1)
        {
            File.Move(ordered[0].File, Local("folhas.pdf"));
            return;
        }
        var parts = new List<string> { "--warning-exit-0", "--empty", "--pages" };
        for (int start = 0; start < ordered.Length;)
        {
            int end = start;
            while (end + 1 < ordered.Length && ordered[end + 1].File == ordered[start].File) end++;
            parts.Add(ordered[start].File);
            parts.Add(FormattableString.Invariant($"{ordered[start].Sheet}-{ordered[end].Sheet}"));
            start = end + 1;
        }
        parts.Add("--");
        parts.Add(Local("folhas.pdf"));
        string arguments = Local("folhas.args");
        await File.WriteAllLinesAsync(arguments, parts, token).ConfigureAwait(false);
        var result = await Task.Run(() => new QpdfTool().Run(["@" + arguments], token), token).ConfigureAwait(false);
        if (!result.Success) throw new InvalidDataException(result.StandardError.Trim());
    }

    private static async Task RepeatSheetsAsync(DirectoryInfo folder, string rendered, int copies, CancellationToken token)
    {
        // Interleaving identical sets repeats each imposed sheet before advancing to the next.
        // Some Windows print drivers always collate, even when the job requests the opposite.
        string arguments = Path.Combine(folder.FullName, "copias.args");
        var selection = new[] { Path.Combine(folder.FullName, rendered), "--collate", "--pages" }
            .Concat(Enumerable.Repeat(".", copies)).Concat(["--", Path.Combine(folder.FullName, "copias.pdf")]);
        await File.WriteAllLinesAsync(arguments, selection, token).ConfigureAwait(false);
        var result = await Task.Run(() => new QpdfTool().Run(["@" + arguments], token), token).ConfigureAwait(false);
        if (!result.Success) throw new InvalidDataException(result.StandardError.Trim());
    }

    private static string RemovePageContent(DirectoryInfo folder, CancellationToken token)
    {
        string source = Path.Combine(folder.FullName, "origem.pdf");
        var tool = new QpdfTool();
        var read = tool.Run(["--warning-exit-0", "--json", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", source], token);
        if (!read.Success) throw new InvalidDataException(read.StandardError);
        var json = JsonNode.Parse(read.StandardOutput)!;
        var objects = json["qpdf"]![1]!;
        var updates = new JsonObject();
        foreach (var page in json["pages"]!.AsArray())
        {
            token.ThrowIfCancellationRequested();
            string key = "obj:" + (string)page!["object"]!;
            var obj = objects[key]!;
            if (obj["value"]!.AsObject().Remove("/Contents")) updates[key] = obj.DeepClone();
        }
        if (updates.Count == 0) return "origem.pdf";
        var patch = Path.Combine(folder.FullName, "campos.json");
        File.WriteAllText(patch, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, updates) }.ToJsonString());
        var saved = tool.Run(["--warning-exit-0", source, "--update-from-json=" + patch, Path.Combine(folder.FullName, "campos.pdf")], token);
        if (!saved.Success) throw new InvalidDataException(saved.StandardError);
        return "campos.pdf";
    }

    private static Task<JsonArray> PrintAsync(DirectoryInfo folder, string source, JsonObject args, CancellationToken token) =>
        PdfCraftCommands.RunAsync(folder, [
            new JsonObject { ["tool"] = "doc_open", ["args"] = new JsonObject { ["path"] = source } },
            new JsonObject { ["tool"] = "doc_print", ["args"] = args }
        ], token);

    private static void ConfigurePrinter(JsonObject args, PrintLayoutOptions options, string printer)
    {
        args["printer"] = printer;
        args["copies"] = options.Copies;
        args["collate"] = options.Collate;
        if (options.Layout != "booklet") args["duplex"] = options.Duplex;
    }
}
