using PDFStudio.Security;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Editing;

public sealed record PdfPageObjectRef(string Kind, int Index, string Label, ModelBounds Bounds);

public sealed class PdfObjectClipboard : IDisposable
{
    private readonly DirectoryInfo _folder;
    private readonly ModelMatrix _fromSourcePage;
    public ModelBounds Bounds { get; }
    private PdfObjectClipboard(DirectoryInfo folder, ModelBounds bounds, ModelMatrix fromSourcePage) =>
        (_folder, Bounds, _fromSourcePage) = (folder, bounds, fromSourcePage);
    public void Dispose()
    {
        if (Directory.Exists(_folder.FullName)) _folder.Delete(true);
    }

    private static JsonObject Step(string tool, JsonObject args) => new() { ["tool"] = tool, ["args"] = args };
    private static JsonObject Open(string path) => Step("doc_open", new() { ["path"] = path });
    private static JsonObject List(int doc, int page) => Step("object_list", new() { ["doc"] = doc, ["page"] = page });
    private static JsonObject Save(int doc, string name) => Step("doc_save", new() { ["doc"] = doc, ["path"] = name });
    private static JsonObject Result(JsonArray results, int index) => results[index]!["result"]![0]!.AsObject();
    private static IEnumerable<PdfPageObjectRef> Objects(JsonObject list, double height)
    {
        foreach (var obj in list["objects"]!.AsArray())
        {
            var rect = obj!["rect"]!.AsArray();
            string kind = (string)obj["kind"]!;
            int index = (int)obj["index"]!;
            var label = ((string?)obj["text"])?.ReplaceLineEndings(" ").Trim();
            if (string.IsNullOrEmpty(label)) label = (string?)obj["type"] == "form" ? $"Grupo gráfico {index}" : $"Imagem {index}";
            yield return new(kind, index, label, ModelBounds.FromEdges((double)rect[0]!, height - (double)rect[3]!,
                (double)rect[2]!, height - (double)rect[1]!));
        }
    }

    public static async Task<IReadOnlyList<PdfPageObjectRef>> ReadPageAsync(string source, PageModel page, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-selecao-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "pagina.pdf", token).ConfigureAwait(false);
            var result = await RunWithPageContentsAsync(folder, "pagina.pdf", page.PageIndex,
                file => PdfCraftCommands.RunAsync(folder, [Open(file), List(1,page.PageIndex + 1)], token), token).ConfigureAwait(false);
            return Objects(Result(result, 1), page.HeightPt).ToArray();
        }
        finally { folder.Delete(true); }
    }

    public static async Task<PdfObjectClipboard> CopyAsync(string source, PageModel page,
        IReadOnlyList<PdfPageObjectRef> chosen, string? cutOutput, CancellationToken token)
    {
        if (chosen.Count is < 1 or > 1000) throw new InvalidOperationException("Selecione de 1 a 1000 objetos.");
        if (!page.DisplayToPage.TryInvert(out var fromSourcePage))
            throw new InvalidDataException("A página não informa uma transformação de coordenadas válida.");
        var folder = Directory.CreateTempSubdirectory("pdfstudio-objetos-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "origem.pdf", token).ConfigureAwait(false);
            await Task.Run(() => WriteEmptyPage(folder, page, token), token).ConfigureAwait(false);
            var selection = new JsonArray();
            foreach (var obj in chosen) selection.Add(new JsonObject { ["kind"] = obj.Kind, ["index"] = obj.Index });
            Task<JsonArray> Copy(string file)
            {
                var steps = new JsonArray(Open(file), Step("object_copy", new() { ["doc"] = 1, ["page"] = page.PageIndex + 1,
                    ["objects"] = selection.DeepClone(), ["cut"] = cutOutput != null }), Open("branco.pdf"), Step("object_paste", new() { ["doc"] = 2, ["page"] = 1 }),
                    Save(2, "objetos.pdf"), Open("objetos.pdf"), List(3,1));
                if (cutOutput != null) steps.Add(Save(1, "recortado.pdf"));
                return PdfCraftCommands.RunAsync(folder, steps, token);
            }
            var result = await RunWithPageContentsAsync(folder, "origem.pdf", page.PageIndex, Copy, token).ConfigureAwait(false);
            if ((int?)Result(result,1)["copied"] != chosen.Count || (int?)Result(result,3)["pasted"] != chosen.Count)
                throw new InvalidDataException("Não foi possível copiar a seleção inteira.");
            var objects = Objects(Result(result,6), page.HeightPt).ToArray();
            if (objects.Length == 0) throw new InvalidDataException("Nenhum objeto foi encontrado na cópia.");
            var bounds = ModelBounds.FromEdges(objects.Min(o => o.Bounds.Left), objects.Min(o => o.Bounds.Bottom),
                objects.Max(o => o.Bounds.Right), objects.Max(o => o.Bounds.Top));
            if (bounds.IsEmpty) throw new InvalidDataException("A seleção tem uma caixa de tamanho zero.");
            if (cutOutput != null) File.Move(Path.Combine(folder.FullName, "recortado.pdf"), cutOutput);
            File.Delete(Path.Combine(folder.FullName, "origem.pdf"));
            return new(folder, bounds, fromSourcePage);
        }
        catch { folder.Delete(true); throw; }
    }

    public Task PasteAsync(string target, PageModel page, ModelPoint center, bool shrinkToFit, string output, CancellationToken token)
    {
        if (!double.IsFinite(center.X) || !double.IsFinite(center.Y)) throw new ArgumentOutOfRangeException(nameof(center));
        var roomX = 2 * Math.Min(center.X, page.WidthPt - center.X);
        var roomY = 2 * Math.Min(center.Y, page.HeightPt - center.Y);
        var scale = Math.Min(1, Math.Min(roomX / Bounds.Width, roomY / Bounds.Height));
        if (!(scale > 0) || !shrinkToFit && scale < .99999)
            throw new InvalidOperationException("A seleção ultrapassa a página. Mude o centro ou permita reduzir o tamanho.");
        var matrix = _fromSourcePage.Multiply(ModelMatrix.Translation(-Bounds.CenterX, -Bounds.CenterY)).Multiply(ModelMatrix.Scaling(scale,scale))
            .Multiply(ModelMatrix.Translation(center.X,center.Y)).Multiply(page.DisplayToPage);
        return PastePlacedAsync(target, page, matrix, output, token);
    }

    public Task PasteTranslatedTextAsync(string target, PageModel page, ModelBounds selection, ModelPoint center, string output, CancellationToken token)
    {
        // The reader snaps the selected glyphs to the edge. The clipboard's box can also include font advance and leading.
        var dx = center.X - selection.CenterX;
        var dy = center.Y - selection.CenterY;
        var placed = selection.Offset(dx, dy);
        if (selection.IsEmpty || !double.IsFinite(dx) || !double.IsFinite(dy) || placed.Left < -.00001 || placed.Bottom < -.00001 ||
            placed.Right > page.WidthPt + .00001 || placed.Top > page.HeightPt + .00001)
            throw new InvalidOperationException("O texto selecionado ultrapassa a página de destino.");
        var matrix = _fromSourcePage.Multiply(ModelMatrix.Translation(dx, dy)).Multiply(page.DisplayToPage);
        return PastePlacedAsync(target, page, matrix, output, token);
    }

    private async Task PastePlacedAsync(string target, PageModel page, ModelMatrix matrix, string output, CancellationToken token)
    {
        var work = Directory.CreateTempSubdirectory("pdfstudio-colagem-");
        try
        {
            await PdfCraftCommands.StageAsync(target, work, "destino.pdf", token).ConfigureAwait(false);
            await Task.Run(() => Position(Path.Combine(_folder.FullName,"objetos.pdf"), work, page.MediaBox, page.CropBox, page.Rotation, matrix, token), token).ConfigureAwait(false);
            Task<JsonArray> Paste(string file) => PdfCraftCommands.RunAsync(work, [Open("posicionados.pdf"),
                Step("object_copy", new() { ["doc"] = 1, ["page"] = 1, ["all"] = true }), Open(file),
                Step("object_paste", new() { ["doc"] = 2, ["page"] = page.PageIndex + 1 }), Save(2,"resultado.pdf")], token);
            var result = await RunWithPageContentsAsync(work, "destino.pdf", page.PageIndex, Paste, token).ConfigureAwait(false);
            if ((int?)Result(result,1)["copied"] is not > 0 || (int?)Result(result,3)["pasted"] != (int?)Result(result,1)["copied"])
                throw new InvalidDataException("O motor não conseguiu colar todos os objetos selecionados.");
            File.Move(Path.Combine(work.FullName,"resultado.pdf"), output);
        }
        finally { work.Delete(true); }
    }

    private static async Task<JsonArray> RunWithPageContentsAsync(DirectoryInfo work, string file, int pageIndex,
        Func<string,Task<JsonArray>> run, CancellationToken token)
    {
        try { return await run(file).ConfigureAwait(false); }
        catch (InvalidDataException ex) when (ex.Message.Contains("page content stream is damaged", StringComparison.OrdinalIgnoreCase))
        {
            const string prepared = "pagina-sem-fluxo-vazio.pdf";
            if (!await Task.Run(() => RemoveMalformedEmptyStream(work, file, prepared, pageIndex, token), token).ConfigureAwait(false)) throw;
            try { return await run(prepared).ConfigureAwait(false); }
            finally { File.Delete(Path.Combine(work.FullName, prepared)); }
        }
    }

    private static bool RemoveMalformedEmptyStream(DirectoryInfo work, string file, string prepared, int pageIndex, CancellationToken token)
    {
        string source = Path.Combine(work.FullName, file);
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        var dict = PdfTokenNavigator.FindPage(pdf, pageIndex, token, out string? reference);
        var contents = PdfTokenNavigator.Get(dict, "Contents");
        if (contents == null || reference == null) return false;
        IEnumerable<IToken> entries = PdfTokenNavigator.Resolve(pdf, contents) is ArrayToken array ? array.Data : [contents];
        var remaining = new JsonArray();
        bool foundEmpty = false;
        foreach (var entry in entries)
        {
            if (entry is not IndirectReferenceToken referenceToken || PdfTokenNavigator.Resolve(pdf, entry) is not StreamToken stream) return false;
            var filter = PdfTokenNavigator.Resolve(pdf, PdfTokenNavigator.Get(stream.StreamDictionary, "Filter"));
            if (filter is ArrayToken { Data.Count: 1 } filters) filter = PdfTokenNavigator.Resolve(pdf, filters.Data[0]);
            // Some blank pages have a zlib header and the empty Adler-32 checksum, with no deflate block.
            // Only this exact empty payload may be omitted. A partially readable page must stay intact.
            if (filter is NameToken { Data: "FlateDecode" } &&
                stream.Data.Span.SequenceEqual((ReadOnlySpan<byte>)[0x78, 0x01, 0, 0, 0, 1]))
                foundEmpty = true;
            else remaining.Add(PdfTokenNavigator.ReferenceOf(referenceToken));
        }
        if (!foundEmpty) return false;
        var update = new PdfCatalogUpdate(source, token);
        var page = update.ReadDictionary(reference);
        if (remaining.Count == 0) page.Remove("/Contents"); else page["/Contents"] = remaining;
        update.SetDictionary(reference, page);
        update.Write(work.FullName, Path.Combine(work.FullName, prepared), "1.3", preserveStreamData: true);
        return true;
    }

    private static JsonArray Box(ModelBounds b) => [b.Left,b.Bottom,b.Right,b.Top];

    private static void WriteEmptyPage(DirectoryInfo folder, PageModel page, CancellationToken token)
    {
        static JsonObject Value(JsonObject dictionary) => new() { ["value"] = dictionary };
        var objects = new JsonObject
        {
            ["obj:1 0 R"] = Value(new() { ["/Type"] = "/Catalog", ["/Pages"] = "2 0 R" }),
            ["obj:2 0 R"] = Value(new() { ["/Type"] = "/Pages", ["/Count"] = 1, ["/Kids"] = new JsonArray("3 0 R") }),
            ["obj:3 0 R"] = Value(new() { ["/Type"] = "/Page", ["/Parent"] = "2 0 R", ["/Resources"] = new JsonObject(),
                ["/MediaBox"] = Box(page.MediaBox), ["/CropBox"] = Box(page.CropBox), ["/Rotate"] = page.Rotation }),
            ["trailer"] = Value(new() { ["/Root"] = "1 0 R", ["/Size"] = 4 })
        };
        var json = Path.Combine(folder.FullName,"branco.json");
        File.WriteAllText(json, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2,
            ["pdfversion"] = "1.7" }, objects) }.ToJsonString());
        var saved = new QpdfTool().Run(["--json-input", json, Path.Combine(folder.FullName,"branco.pdf")], token);
        if (!saved.Success) throw new InvalidDataException(saved.StandardError);
    }

    public string CreatePreviewPage(CancellationToken token)
    {
        var box = new ModelBounds(0, 0, Bounds.Width, Bounds.Height);
        Position(Path.Combine(_folder.FullName,"objetos.pdf"), _folder, box, box, 0,
            _fromSourcePage.Multiply(ModelMatrix.Translation(-Bounds.Left, -Bounds.Bottom)), token);
        return Path.Combine(_folder.FullName,"posicionados.pdf");
    }

    private static void Position(string card, DirectoryInfo work, ModelBounds media, ModelBounds crop, int rotation, ModelMatrix m, CancellationToken token)
    {
        var qpdf = new QpdfTool();
        var info = qpdf.Run(["--json=2","--json-key=pages","--json-key=qpdf","--json-stream-data=none",card],token);
        if (!info.Success) throw new InvalidDataException(info.StandardError);
        var index = JsonNode.Parse(info.StandardOutput)!;
        var root = index["pages"]![0]!;
        var key = "obj:" + (string)root["object"]!;
        var dictionary = index["qpdf"]![1]![key]!["value"]!.DeepClone();
        int first = checked((int)index["qpdf"]![0]!["maxobjectid"]! + 1);
        int last = checked(first + 1);
        dictionary["/MediaBox"] = Box(media);
        dictionary["/CropBox"] = Box(crop);
        dictionary["/Rotate"] = rotation;
        var contents = root["contents"]!.DeepClone().AsArray();
        contents.Insert(0, JsonValue.Create($"{first} 0 R"));
        contents.Add($"{last} 0 R");
        dictionary["/Contents"] = contents;
        static JsonObject StreamOf(string operators) => new() { ["stream"] = new JsonObject { ["dict"] = new JsonObject(),
            ["data"] = Convert.ToBase64String(Encoding.ASCII.GetBytes(operators)) } };
        var transform = FormattableString.Invariant($"q {m.A:0.########} {m.B:0.########} {m.C:0.########} {m.D:0.########} {m.E:0.########} {m.F:0.########} cm\n");
        var changes = new JsonObject { [key] = new JsonObject { ["value"] = dictionary },
            [$"obj:{first} 0 R"] = StreamOf(transform), [$"obj:{last} 0 R"] = StreamOf("\nQ\n") };
        var patch = Path.Combine(work.FullName,"posicao.json");
        QpdfTool.WriteObjectPatch(patch, changes);
        var save = qpdf.Run([card,"--update-from-json=" + patch,Path.Combine(work.FullName,"posicionados.pdf")],token);
        if (!save.Success) throw new InvalidDataException(save.StandardError);
    }
}
