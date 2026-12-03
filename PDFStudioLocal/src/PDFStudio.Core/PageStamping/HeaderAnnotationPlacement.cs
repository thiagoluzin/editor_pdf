using PDFStudio.Security;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.PageStamping;

internal static class HeaderAnnotationPlacement
{
    public static void Apply(string source, string marked, string output, DirectoryInfo folder, CancellationToken token)
    {
        var qpdf = new QpdfTool();
        var inventory = qpdf.Run(["--json", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", marked], token);
        if (!inventory.Success) throw new InvalidDataException(inventory.StandardError);
        var json = JsonNode.Parse(inventory.StandardOutput)!;
        var objects = json["qpdf"]![1]!;
        var updates = new JsonObject();
        var seen = new Dictionary<string, ModelMatrix>();
        JsonNode? Resolve(JsonNode? item) => item is JsonValue v && v.TryGetValue<string>(out var id) ? objects["obj:" + id]?["value"] : item;
        using (var original = PdfDocument.Open(source, PdfReadOptions.Create()))
        using (var stamped = PdfDocument.Open(marked, PdfReadOptions.Create()))
        {
            int number = 0;
            foreach (var page in json["pages"]!.AsArray())
            {
                number++;
                token.ThrowIfCancellationRequested();
                string pageKey = "obj:" + (string)page!["object"]!;
                var pageDict = objects[pageKey]!["value"]!;
                if (Resolve(pageDict["/Annots"]) is not JsonArray { Count: > 0 } annotations) continue;
                var before = LeadingScale(original, number);
                var after = LeadingScale(stamped, number);
                if (before == after) continue;
                if (!before.TryInvert(out var inverse)) throw new InvalidDataException("A transformação original da página é inválida.");
                var transform = inverse.Multiply(after);
                var revised = annotations.DeepClone().AsArray();
                for (int i = 0; i < revised.Count; i++) TransformAnnotation(revised[i], transform);
                if (revised.Any(item => item is JsonObject))
                {
                    pageDict["/Annots"] = revised;
                    updates[pageKey] = objects[pageKey]!.DeepClone();
                }
            }
        }
        if (updates.Count == 0) { File.Move(marked, output); return; }
        var patch = Path.Combine(folder.FullName, "anotacoes.json");
        File.WriteAllText(patch, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, updates) }.ToJsonString());
        var corrected = Path.Combine(folder.FullName, "alinhado.pdf");
        var saved = qpdf.Run([marked, "--update-from-json=" + patch, corrected], token);
        if (!saved.Success) throw new InvalidDataException(saved.StandardError);
        token.ThrowIfCancellationRequested();
        File.Move(corrected, output);

        void TransformAnnotation(JsonNode? entry, ModelMatrix matrix)
        {
            string? id = entry is JsonValue ? entry.ToString() : null;
            if (id is not null && seen.TryGetValue(id, out var previous))
            {
                if (previous != matrix) throw new InvalidDataException("Uma anotação compartilhada pertence a páginas com escalas diferentes.");
                return;
            }
            if (Resolve(entry) is not JsonObject annotation) return;
            if (id is not null) seen[id] = matrix;
            JsonArray TransformPoints(JsonArray points)
            {
                if (points.Count % 2 != 0) throw new InvalidDataException("A anotação contém um par de coordenadas incompleto.");
                var result = new JsonArray();
                for (int p = 0; p < points.Count; p += 2)
                {
                    var (x, y) = matrix.Transform((double)Resolve(points[p])!, (double)Resolve(points[p + 1])!);
                    result.Add(x); result.Add(y);
                }
                return result;
            }
            foreach (string key in new[] { "/Rect", "/QuadPoints", "/Vertices", "/L", "/CL" })
                if (Resolve(annotation[key]) is JsonArray points) annotation[key] = TransformPoints(points);
            if (Resolve(annotation["/InkList"]) is JsonArray lines)
                annotation["/InkList"] = new JsonArray(lines.Select(line => (JsonNode)TransformPoints(Resolve(line)!.AsArray())).ToArray());
            if (Resolve(annotation["/RD"]) is JsonArray margins)
                annotation["/RD"] = new JsonArray(margins.Select(n => (JsonNode)JsonValue.Create((double)Resolve(n)! * matrix.A)!).ToArray());
            if (annotation["/Popup"] is { } popup) TransformAnnotation(popup, matrix);
            if (id is not null) updates["obj:" + id] = objects["obj:" + id]!.DeepClone();
        }
    }

    // The bundled writer puts the scale in its own content stream immediately after its graphics-state marker.
    // Compare both revisions so adding another header cannot move an annotation by an earlier scale twice.
    private static ModelMatrix LeadingScale(PdfDocument pdf, int page)
    {
        var streams = PdfTokenNavigator.GetArray(pdf, pdf.GetPage(page).Dictionary, "Contents");
        var matrix = ModelMatrix.Identity;
        for (int i = 0; i + 1 < streams.Count; i += 2)
        {
            string Read(IToken item) => PdfTokenNavigator.ResolveStream(pdf, item) is { } stream && stream.Data.Length <= 512 &&
                PdfStreamDecoder.TryDecode(pdf, stream, out var bytes, out _, 512) ? Encoding.ASCII.GetString(bytes).Trim() : "";
            if (Read(streams[i]) != "q %PdfCraft") break;
            string[] parts = Read(streams[i + 1]).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 7 || parts[6] != "cm") break;
            var values = parts.Take(6).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            var next = new ModelMatrix(values[0], values[1], values[2], values[3], values[4], values[5]);
            if (next.B != 0 || next.C != 0 || next.A <= 0 || next.D <= 0) break;
            matrix = next.Multiply(matrix);
        }
        return matrix;
    }
}
