using PDFStudio.Security;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Editing;

public sealed record ParagraphTypeface(string Name, string Family, string Resource, bool Bold, bool Italic)
{
    public string Label => $"{Name} · /{Resource}";
}
public sealed record FormatTextRun(int Start, int End, string Font, double Size, ParagraphTypeface? Face);
public sealed record FormatParagraph(int Number, string Text, string Font, double Size, IReadOnlyList<FormatTextRun> Runs, IReadOnlyList<ParagraphTypeface> Fonts);
public sealed record ParagraphFormatSelection(FormatParagraph Paragraph, int Start, int Length, string Action,
    double Value = 0, string? Color = null, string? FontResource = null);

public static class ParagraphFormatting
{
    private static JsonObject Step(string name, JsonObject args) => new() { ["tool"] = name, ["args"] = args };
    private static JsonObject Open() => Step("doc_open", new() { ["path"] = "origem.pdf" });

    public static async Task<IReadOnlyList<FormatParagraph>> ReadAsync(string source, int page, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("pdfstudio-paragrafos-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "origem.pdf", token).ConfigureAwait(false);
            JsonObject PageArgs() => new() { ["doc"] = 1, ["page"] = page };
            var steps = await PdfCraftCommands.RunAsync(folder, [Open(), Step("text_paragraphs", PageArgs()),
                Step("text_lines", PageArgs())], token).ConfigureAwait(false);
            var paragraphs = steps[1]!["result"]![0]!["paragraphs"]!.AsArray();
            var lines = steps[2]!["result"]![0]!["lines"]!.AsArray().ToDictionary(l => (int)l!["line"]!);
            var fonts = ReadFonts(source, page);
            var result = new List<FormatParagraph>();
            foreach (var p in paragraphs)
            {
                string text = (string)p!["editor_text"]!;
                int position = 0;
                var runs = new List<FormatTextRun>();
                foreach (var line in p["lines"]!.AsArray())
                {
                    var fragment = lines[(int)line!]!;
                    string value = (string)fragment["text"]!, font = (string?)fragment["font"] ?? "";
                    int offset = text.IndexOf(value, position, StringComparison.Ordinal);
                    if (offset < 0 || value.Length == 0) continue;
                    var face = fonts.FirstOrDefault(f => f.Name == font) ?? fonts.FirstOrDefault(f => FaceName(f.Name) == FaceName(font));
                    position = offset + value.Length;
                    runs.Add(new(offset, position, font, (double?)fragment["size"] ?? 0, face));
                }
                result.Add(new((int)p["paragraph"]!, text, (string?)p["font"] ?? "", (double?)p["size"] ?? 0, runs, fonts));
            }
            return result;
        }
        finally { folder.Delete(true); }
    }

    public static async Task ApplyAsync(string source, int page, ParagraphFormatSelection selection, string output, CancellationToken token)
    {
        var paragraph = selection.Paragraph;
        string text = paragraph.Text;
        JsonObject args = new() { ["doc"] = 1, ["page"] = page, ["paragraph"] = paragraph.Number };
        if (selection.Action == "line_spacing")
        {
            if (!double.IsFinite(selection.Value) || selection.Value <= 0) throw new ArgumentException("Informe uma entrelinha maior que zero.");
            args["line_spacing"] = selection.Value / 100;
        }
        else if (selection.Action is "left" or "center" or "right" or "justify")
            args["align"] = selection.Action;
        else
        {
            args["text"] = text;
            args["ranges"] = BuildRangeStyles(selection);
        }
        var folder = Directory.CreateTempSubdirectory("pdfstudio-formatar-");
        try
        {
            await PdfCraftCommands.StageAsync(source, folder, "origem.pdf", token).ConfigureAwait(false);
            async Task WriteAsync(JsonObject edit, string name) => await PdfCraftCommands.RunAsync(folder,
                [Open(), Step("text_edit", edit), Step("doc_save", new() { ["doc"] = 1, ["path"] = name })], token).ConfigureAwait(false);
            await WriteAsync(args, "formatado.pdf").ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (selection.Action is "superscript" or "subscript")
            {
                var probe = args.DeepClone().AsObject();
                foreach (var item in probe["ranges"]!.AsArray()) item!["size"] = (double)item["size"]! + .002;
                await WriteAsync(probe, "medicao.pdf").ConfigureAwait(false);
                await Task.Run(() => ParagraphTextRise.Apply(folder, page, selection.Action == "superscript", output, token), token).ConfigureAwait(false);
            }
            else File.Move(Path.Combine(folder.FullName, "formatado.pdf"), output);
        }
        finally { folder.Delete(true); }
    }

    private static JsonArray BuildRangeStyles(ParagraphFormatSelection selection)
    {
        var paragraph = selection.Paragraph;
        string text = paragraph.Text;
        if (selection.Length < 1 || selection.Start < 0 || selection.Start > text.Length - selection.Length)
            throw new ArgumentException("Selecione o trecho que deseja formatar.");
        var encoding = new UTF8Encoding(false, true);
        var styles = new JsonArray();
        foreach (var run in paragraph.Runs)
        {
            int from = Math.Max(run.Start, selection.Start), to = Math.Min(run.End, selection.Start + selection.Length);
            if (to <= from) continue;
            JsonArray range = [encoding.GetByteCount(text.AsSpan(0, from)), encoding.GetByteCount(text.AsSpan(0, to))];
            var style = new JsonObject { ["range"] = range };
            var family = run.Font.Split('-')[0] switch { "Helvetica" => "helvetica", "Times" => "times", "Courier" => "courier", _ => null };
            bool weightOrSlant = selection.Action is "bold" or "unbold" or "italic" or "unitalic";
            if (selection.Action is "scale" or "char_spacing" && run.Face is { } original)
                style["font_resource"] = original.Resource;
            else if (family is not null && (weightOrSlant || selection.Action is "scale" or "char_spacing"))
            {
                style["font"] = family;
                style["bold"] = run.Font.Contains("Bold", StringComparison.OrdinalIgnoreCase);
                style["italic"] = run.Font.Contains("Italic", StringComparison.OrdinalIgnoreCase) || run.Font.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
            }
            else if (weightOrSlant)
            {
                var face = run.Face;
                bool bold = selection.Action switch { "bold" => true, "unbold" => false, _ => face?.Bold == true };
                bool italic = selection.Action switch { "italic" => true, "unitalic" => false, _ => face?.Italic == true };
                var variant = paragraph.Fonts.FirstOrDefault(f => face is not null && f.Family == face.Family && f.Bold == bold && f.Italic == italic);
                if (variant is null) throw new InvalidOperationException($"A página não contém a variante solicitada de {run.Font}.");
                style["font_resource"] = variant.Resource;
            }
            switch (selection.Action)
            {
                case "font_resource" when paragraph.Fonts.Any(f => f.Resource == selection.FontResource):
                    style["font_resource"] = selection.FontResource; break;
                case "superscript": case "subscript": style["size"] = run.Size * .7; break;
                case "bold": case "italic": case "underline": style[selection.Action] = true; break;
                case "unbold": style["bold"] = false; break;
                case "unitalic": style["italic"] = false; break;
                case "ununderline": style["underline"] = false; break;
                case "size" when double.IsFinite(selection.Value) && selection.Value > 0: style["size"] = selection.Value; break;
                case "color" when selection.Color is { Length: 7 } color && color[0] == '#' && color[1..].All(Uri.IsHexDigit):
                    style["color"] = color; break;
                case "char_spacing" when double.IsFinite(selection.Value): style["char_spacing"] = selection.Value; break;
                case "scale" when double.IsFinite(selection.Value) && selection.Value > 0: style["scale"] = selection.Value; break;
                default: throw new ArgumentException("Escolha uma formatação válida.");
            }
            styles.Add(style);
        }
        if (styles.Count == 0) throw new ArgumentException("A seleção não contém caracteres de um trecho de texto.");
        return styles;
    }

    private static string FaceName(string name) => name.Length > 7 && name[6] == '+' ? name[7..] : name;
    private static List<ParagraphTypeface> ReadFonts(string source, int page)
    {
        using var pdf = PdfDocument.Open(source, PdfReadOptions.Create());
        var result = new List<ParagraphTypeface>();
        var seen = new HashSet<DictionaryToken>();
        for (var owner = pdf.GetPage(page).Dictionary; owner is not null && seen.Count < 128 && seen.Add(owner);
            owner = PdfTokenNavigator.GetDictionary(pdf, owner, "Parent"))
        {
            if (PdfTokenNavigator.GetDictionary(pdf, owner, "Resources") is not { } resources) continue;
            var fonts = PdfTokenNavigator.GetDictionary(pdf, resources, "Font");
            if (fonts is null) break;
            foreach (var (resource, reference) in fonts.Data)
            {
                var dict = PdfTokenNavigator.ResolveDictionary(pdf, reference);
                if (PdfTokenNavigator.GetName(dict, "BaseFont") is not { } name) continue;
                string clean = FaceName(name);
                string family = clean.Split('-')[0];
                if (family.EndsWith("MT", StringComparison.Ordinal)) family = family[..^2];
                var face = dict;
                if (PdfTokenNavigator.Resolve(pdf, PdfTokenNavigator.Get(dict, "DescendantFonts")) is ArrayToken { Data.Count: > 0 } descendants)
                    face = PdfTokenNavigator.ResolveDictionary(pdf, descendants.Data[0]);
                if (PdfTokenNavigator.GetDictionary(pdf, face, "FontDescriptor") is { } descriptor &&
                    PdfTokenNavigator.Get(descriptor, "FontFamily") is StringToken label) family = label.Data;
                result.Add(new(name, family, resource, clean.Contains("Bold", StringComparison.OrdinalIgnoreCase),
                    clean.Contains("Italic", StringComparison.OrdinalIgnoreCase) || clean.Contains("Oblique", StringComparison.OrdinalIgnoreCase)));
            }
            break;
        }
        return result;
    }
}
