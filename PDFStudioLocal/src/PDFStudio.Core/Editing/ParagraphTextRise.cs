using PDFStudio.Security;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Editing;

internal static class ParagraphTextRise
{
    private sealed record PageContent(byte[] Bytes, string PageId, JsonObject Page, int MaximumId);
    private readonly record struct Operator(string Name, int From, int End, double Value);

    public static void Apply(DirectoryInfo folder, int page, bool above, string output, CancellationToken token)
    {
        string input = Path.Combine(folder.FullName, "formatado.pdf");
        var original = Read(input, page, token);
        var probe = Read(Path.Combine(folder.FullName, "medicao.pdf"), page, token);
        var operations = Operators(original.Bytes, token);
        var comparison = Operators(probe.Bytes, token);
        if (operations.Count != comparison.Count) throw new InvalidDataException("A posição do trecho mudou durante a medição.");
        using var updated = new MemoryStream();
        int copied = 0, changed = 0;
        double shift = 0, rise = 0;
        for (int i = 0; i < operations.Count; i++)
        {
            var op = operations[i];
            var other = comparison[i];
            if (op.Name != other.Name) throw new InvalidDataException("As operações de texto da página divergiram.");
            if (op.Name == "Tf")
            {
                // Only the selected spans have a slightly different font size in the measurement copy.
                shift = Math.Abs(other.Value - op.Value - .002) < .00012
                    ? op.Value / .7 * (above ? .36 : -.22) : 0;
            }
            else if (op.Name is "BT" or "ET") { shift = 0; rise = 0; }
            else if (op.Name == "Ts") rise = op.Value;
            else if (shift != 0)
            {
                updated.Write(original.Bytes.AsSpan(copied, op.From - copied));
                WriteRise(rise + shift);
                updated.Write(original.Bytes.AsSpan(op.From, op.End - op.From));
                WriteRise(rise);
                copied = op.End;
                changed++;
            }
        }
        if (changed == 0) throw new InvalidDataException("Não foi possível identificar o trecho para ajustar a linha de base.");
        updated.Write(original.Bytes.AsSpan(copied));
        var data = Path.Combine(folder.FullName, "pagina.bin");
        File.WriteAllBytes(data, updated.ToArray());
        string id = FormattableString.Invariant($"{original.MaximumId + 1} 0 R");
        original.Page["/Contents"] = id;
        var updates = new JsonObject
        {
            ["obj:" + original.PageId] = new JsonObject { ["value"] = original.Page },
            ["obj:" + id] = new JsonObject { ["stream"] = new JsonObject { ["dict"] = new JsonObject(), ["datafile"] = data } }
        };
        var patch = Path.Combine(folder.FullName, "ajuste.json");
        File.WriteAllText(patch, new JsonObject { ["qpdf"] = new JsonArray(new JsonObject { ["jsonversion"] = 2 }, updates) }.ToJsonString());
        string staged = Path.Combine(folder.FullName, "resultado.pdf");
        var save = new QpdfTool().Run([input, "--update-from-json=" + patch, staged], token);
        if (!save.Success) throw new InvalidDataException(save.StandardError);
        token.ThrowIfCancellationRequested();
        File.Move(staged, output);

        void WriteRise(double value) => updated.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"\n{value:0.######} Ts\n")));
    }

    private static PageContent Read(string file, int page, CancellationToken token)
    {
        var inventory = new QpdfTool().Run(["--json", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", file], token);
        if (!inventory.Success) throw new InvalidDataException(inventory.StandardError);
        var index = JsonNode.Parse(inventory.StandardOutput)!;
        var description = index["pages"]![page - 1]!;
        string id = (string)description["object"]!;
        using var pdf = PdfDocument.Open(file, PdfReadOptions.Create());
        using var body = new MemoryStream();
        foreach (var item in description["contents"]!.AsArray())
        {
            var parts = ((string)item!).Split(' ');
            if (PdfTokenNavigator.ResolveById(pdf, long.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture)) is not StreamToken stream)
                throw new InvalidDataException("Fluxo da página ausente.");
            if (!PdfStreamDecoder.TryDecode(pdf, stream, out var bytes, out var error)) throw new InvalidDataException(error);
            body.Write(bytes);
            body.WriteByte(10);
        }
        return new(body.ToArray(), id, index["qpdf"]![1]!["obj:" + id]!["value"]!.DeepClone().AsObject(), (int)index["qpdf"]![0]!["maxobjectid"]!);
    }

    private static List<Operator> Operators(byte[] bytes, CancellationToken token)
    {
        var scan = new CoreTokenScanner(new MemoryInputBytes(bytes), true, StackDepthGuard.Infinite, ScannerScope.None,
            new Dictionary<NameToken, IReadOnlyList<NameToken>>(), useLenientParsing: true, isStream: false, isCMapParser: false);
        var result = new List<Operator>();
        int start = -1;
        double numeric = 0;
        while (scan.MoveNext())
        {
            token.ThrowIfCancellationRequested();
            if (start < 0) start = checked((int)scan.CurrentTokenStart);
            if (scan.CurrentToken is NumericToken number) numeric = number.Data;
            if (scan.CurrentToken is OperatorToken op)
            {
                if (op.Data is "BT" or "ET" or "Tf" or "Ts" or "Tj" or "TJ" or "'" or "\"")
                    result.Add(new(op.Data, start, checked((int)scan.CurrentPosition), numeric));
                start = -1;
                numeric = 0;
            }
            else if (scan.CurrentToken is InlineImageDataToken) start = -1;
        }
        return result;
    }
}
