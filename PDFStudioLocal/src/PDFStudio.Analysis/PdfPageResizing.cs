using PDFStudio.Security;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;

namespace PDFStudio.Analysis;

public sealed record PagePaper(double WidthMm, double HeightMm, double AnchorX, double AnchorY, IReadOnlyList<int> Pages);

public static class PdfPageResizing
{
    public static void Apply(string source, string destination, PagePaper paper, CancellationToken token)
    {
        if (!(paper.WidthMm > 0 && paper.HeightMm > 0 && double.IsFinite(paper.WidthMm + paper.HeightMm)) ||
            !(paper.AnchorX is >= 0 and <= 1 && paper.AnchorY is >= 0 and <= 1) || paper.Pages.Count == 0)
            throw new ArgumentException("Informe dimensões válidas e selecione pelo menos uma página.");
        var tool = new QpdfTool();
        var inventory = tool.Run(["--json", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", source], token);
        if (!inventory.Success) throw new InvalidDataException(inventory.StandardError);
        var index = JsonNode.Parse(inventory.StandardOutput)!;
        var updates = new JsonObject();
        using (var pdf = PdfDocument.Open(source, PdfReadOptions.Create()))
        {
            foreach (int number in paper.Pages.Distinct())
            {
                token.ThrowIfCancellationRequested();
                var page = pdf.GetPage(number);
                var frame = PdfPageDisplayFrame.Read(pdf, page);
                double unit = PdfTokenNavigator.GetNumber(page.Dictionary, "UserUnit", 1);
                if (!(unit > 0 && double.IsFinite(unit))) throw new InvalidDataException($"Escala inválida na página {number}.");
                double w = paper.WidthMm * 72 / (25.4 * unit), h = paper.HeightMm * 72 / (25.4 * unit);
                if (w > 14400 || h > 14400) throw new ArgumentException($"As dimensões ultrapassam o limite do espaço de coordenadas da página {number}.");
                bool sideways = frame.Rotation is 90 or 270;
                var size = new ModelBounds(0, 0, sideways ? h : w, sideways ? w : h);
                (double X, double Y) Anchor(ModelBounds box) => ModelMatrix.DisplayToPage(box, frame.Rotation).Transform(
                    paper.AnchorX * (sideways ? box.Height : box.Width), (1 - paper.AnchorY) * (sideways ? box.Width : box.Height));
                var original = Anchor(frame.Crop);
                var next = Anchor(size);
                var bounds = new ModelBounds(original.X - next.X, original.Y - next.Y, size.Width, size.Height);
                string key = "obj:" + (string)index["pages"]![number - 1]!["object"]!;
                var entry = index["qpdf"]![1]![key]!.DeepClone().AsObject();
                var dictionary = entry["value"]!.AsObject();
                JsonArray Rect(ModelBounds b) => new(b.Left, b.Bottom, b.Right, b.Top);
                dictionary["/MediaBox"] = Rect(bounds);
                dictionary["/CropBox"] = Rect(bounds);
                foreach (string name in new[] { "TrimBox", "BleedBox", "ArtBox" })
                {
                    if (PdfTokenNavigator.GetArray(pdf, page.Dictionary, name) is not { Count: 4 } values) continue;
                    var coordinates = values.Select(v => PdfTokenNavigator.Resolve(pdf, v)).OfType<UglyToad.PdfPig.Tokens.NumericToken>()
                        .Select(n => n.Double).ToArray();
                    if (coordinates.Length != 4) continue;
                    var old = ModelBounds.FromEdges(coordinates[0], coordinates[1], coordinates[2], coordinates[3]);
                    if (!old.IntersectsWith(bounds)) dictionary.Remove("/" + name);
                    else dictionary["/" + name] = Rect(ModelBounds.FromEdges(Math.Max(old.Left, bounds.Left), Math.Max(old.Bottom, bounds.Bottom),
                        Math.Min(old.Right, bounds.Right), Math.Min(old.Top, bounds.Top)));
                }
                updates[key] = entry;
            }
        }
        var folder = Directory.CreateTempSubdirectory("pdfstudio-papel-");
        try
        {
            var patch = Path.Combine(folder.FullName, "caixas.json");
            File.WriteAllText(patch, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, updates) }.ToJsonString());
            var output = Path.Combine(folder.FullName, "papel.pdf");
            var result = tool.Run(["--warning-exit-0", source, "--update-from-json=" + patch, output], token);
            if (!result.Success) throw new InvalidDataException(result.StandardError);
            token.ThrowIfCancellationRequested();
            File.Move(output, destination);
        }
        finally { folder.Delete(true); }
    }
}
