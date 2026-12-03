using System.Text.Json.Nodes;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

public static class ParagraphWidth
{
    // PdfCraft reports rectangles in display points, measured down from the top.
    private static ModelBounds Bounds(JsonNode rect, double pageHeight) => ModelBounds.FromEdges(
        (double)rect[0]!, pageHeight - (double)rect[3]!, (double)rect[2]!, pageHeight - (double)rect[1]!);

    private sealed record Run(string Text, string Font, double Size, ModelBounds Box);

    private static Run ReadRun(JsonNode node, double height) => new((string)node["text"]!, (string?)node["font"] ?? "",
        (double)node["size"]!, Bounds(node["rect"]!, height));

    private static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));

    private static IEnumerable<(char Value, string Font, double Size)> StyledLetters(IEnumerable<Run> lines) =>
        lines.SelectMany(line => Compact(line.Text).Select(c => (c, line.Font, line.Size)));

    public static async Task<ModelBounds> ApplyAsync(string source, PageModel page, string selectedText,
        ModelBounds selectedBounds, double width, string output, CancellationToken token)
    {
        if (!double.IsFinite(width) || width < TextInsertionPlanner.MinimumBoxWidthPt)
            throw new InvalidOperationException($"A largura mínima é {TextInsertionPlanner.MinimumBoxWidthPt} pt.");
        var folder = Directory.CreateTempSubdirectory("pdfstudio-largura-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "origem.pdf", token).ConfigureAwait(false);
            JsonObject Step(string tool, JsonObject args) => new() { ["tool"] = tool, ["args"] = args };
            JsonObject Open() => Step("doc_open", new() { ["path"] = "origem.pdf" });
            JsonObject PageArgs() => new() { ["doc"] = 1, ["page"] = page.PageIndex + 1 };
            var info = await PdfCraftCommands.RunAsync(folder, [Open(), Step("text_paragraphs", PageArgs()), Step("text_lines", PageArgs())], token).ConfigureAwait(false);
            var paragraphs = info[1]!["result"]![0]!["paragraphs"]!.AsArray();
            var lines = info[2]!["result"]![0]!["lines"]!.AsArray().ToDictionary(l => (int)l!["line"]!, l => ReadRun(l!, page.HeightPt));
            string needle = Compact(selectedText);
            bool Matches(JsonNode? paragraph) =>
                needle.Length > 0 && Compact((string)paragraph!["text"]!).Contains(needle, StringComparison.Ordinal) &&
                paragraph["lines"]!.AsArray().Select(id => lines[(int)id!]).Any(line =>
                    line.Box.IntersectsWith(selectedBounds) && !string.IsNullOrWhiteSpace(line.Text) &&
                    (Compact(line.Text).Contains(needle, StringComparison.Ordinal) || needle.Contains(Compact(line.Text), StringComparison.Ordinal)));
            var matches = paragraphs.Where(Matches).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("Não foi possível identificar um único parágrafo na posição selecionada.");
            var selected = matches[0]!;
            var args = PageArgs();
            args["paragraph"] = (int)selected["paragraph"]!;
            args["width"] = width;
            var layout = await PdfCraftCommands.RunAsync(folder, [Open(), Step("text_edit_layout", args.DeepClone().AsObject())], token).ConfigureAwait(false);
            var draft = Bounds(layout[1]!["result"]![0]!["draft_rect"]!, page.HeightPt);
            var original = Bounds(selected["rect"]!, page.HeightPt);
            double available = page.Rotation switch { 90 => original.Top, 180 => original.Right, 270 => page.HeightPt - original.Bottom, _ => page.WidthPt - original.Left };
            if (width > available + .01 || draft.Left < -.01 || draft.Bottom < -.01 || draft.Right > page.WidthPt + .01 || draft.Top > page.HeightPt + .01)
                throw new InvalidOperationException("O texto ultrapassaria a borda da página.");
            if ((page.Rotation is 90 or 270 ? draft.Height : draft.Width) > width + .1)
                throw new InvalidOperationException("Um trecho excede a largura informada.");
            var order = selected["lines"]!.AsArray().Select(id => (int)id!).ToArray();
            var members = order.ToHashSet();
            var neighbors = lines.Where(kv => !members.Contains(kv.Key)).Select(kv => kv.Value).ToArray();
            if (neighbors.Any(other => draft.IntersectsWith(other.Box) && !original.IntersectsWith(other.Box)))
                throw new InvalidOperationException("As novas linhas ocupariam o espaço de outro texto na página.");
            var result = await PdfCraftCommands.RunAsync(folder, [Open(), Step("text_edit", args),
                Step("doc_save", new() { ["doc"] = 1, ["path"] = "saida.pdf" }),
                Step("doc_open", new() { ["path"] = "saida.pdf" }),
                Step("text_lines", new() { ["doc"] = 2, ["page"] = page.PageIndex + 1 })], token).ConfigureAwait(false);
            // Reopen the staged PDF before replacing the session. Match untouched runs as a multiset
            // since a page can contain the same text or even coincident paint operators.
            var untouched = neighbors.CountBy(run => run).ToDictionary();
            var written = new List<Run>();
            foreach (var node in result[4]!["result"]![0]!["lines"]!.AsArray())
            {
                var run = ReadRun(node!, page.HeightPt);
                if (untouched.TryGetValue(run, out int count) && count > 0) untouched[run] = count - 1;
                else written.Add(run);
            }
            if (untouched.Values.Any(count => count != 0) || !StyledLetters(order.Select(id => lines[id])).SequenceEqual(StyledLetters(written)))
                throw new InvalidOperationException("A recomposição alteraria o conteúdo, a fonte ou a posição de um trecho vizinho.");
            token.ThrowIfCancellationRequested();
            File.Move(Path.Combine(folder.FullName, "saida.pdf"), output);
            return draft;
        }
        finally { folder.Delete(true); }
    }
}
