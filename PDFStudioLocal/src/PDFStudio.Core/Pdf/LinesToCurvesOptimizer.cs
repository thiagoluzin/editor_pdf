using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Pdf;

public sealed record LinesToCurvesResult(
    string OutputPath,
    int PagesProcessed,
    int PolylinesConverted,
    int LineSegmentsReplaced);

/// <summary>
/// Converte sequências suaves de segmentos retos (m ... l ... l ...) em curvas cúbicas de Bézier (c)
/// nos fluxos de conteúdo de página do PDF.
/// </summary>
public static class LinesToCurvesOptimizer
{
    private readonly record struct PdfPt(double X, double Y);
    private sealed record TokenSpan(string Text, int StartIndex, int EndIndex);

    public static async Task<LinesToCurvesResult> ConvertAsync(
        string sourcePdf,
        string destinationPdf,
        double tension = 0.5,
        int minConsecutiveLines = 2,
        CancellationToken ct = default)
    {
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        var stage = Directory.CreateTempSubdirectory("pdfstudio-l2c-");
        try
        {
            var unpackedPdf = Path.Combine(stage.FullName, "unpacked.pdf");
            var qpdf = new QpdfTool();
            var unpack = qpdf.Run([fullSource, "--stream-data=uncompress", "--object-streams=disable", unpackedPdf], ct);
            if (!unpack.Success)
                throw new IOException(string.IsNullOrWhiteSpace(unpack.StandardError) ? "Falha ao expandir fluxos do PDF." : unpack.StandardError.Trim());

            var unpackedBytes = await File.ReadAllBytesAsync(unpackedPdf, ct).ConfigureAwait(false);
            var fullText = Encoding.Latin1.GetString(unpackedBytes);
            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(unpackedBytes);
            int rootObjNum = reader.RootObjectNumber();
            int maxObj = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(fullText, reader.HighestIndexedObject));

            var updates = new List<(int ObjNum, byte[] BodyBytes)>();
            int pagesTouched = 0;
            int totalPolylines = 0;
            int totalSegments = 0;

            for (int objNum = 1; objNum <= reader.HighestIndexedObject; objNum++)
            {
                ct.ThrowIfCancellationRequested();
                var dict = reader.DictionaryOf(objNum);
                if (dict is null) continue;
                if (dict.Contains("/Subtype /Image", StringComparison.Ordinal) ||
                    dict.Contains("/Subtype /XML", StringComparison.Ordinal))
                    continue;

                var streamInfo = ReadStreamObjectText(fullText, objNum);
                if (streamInfo is null || string.IsNullOrEmpty(streamInfo.Value.Payload)) continue;

                var content = streamInfo.Value.Payload;
                var (rewritten, polyCount, segCount) = ConvertStreamContent(content, tension, minConsecutiveLines);
                if (polyCount <= 0) continue;

                pagesTouched++;
                totalPolylines += polyCount;
                totalSegments += segCount;

                var newBytes = Encoding.Latin1.GetBytes(rewritten);
                var cleanedDict = PdfDictionaryText.RemoveEntry(PdfDictionaryText.RemoveEntry(streamInfo.Value.Dict, "Filter"), "DecodeParms");
                var updatedDict = PdfAEngine.SetEntry(cleanedDict, "Length", newBytes.Length.ToString(CultureInfo.InvariantCulture));
                updates.Add((objNum, PdfAEngine.BuildStreamObjBytes(objNum, updatedDict, newBytes)));
            }

            var finalSource = unpackedPdf;
            if (updates.Count > 0)
            {
                var updatedPdf = Path.Combine(stage.FullName, "updated.pdf");
                PdfAEngine.AppendIncrementalObjects(unpackedBytes, updatedPdf, updates, maxObj, rootObjNum, reader);
                finalSource = updatedPdf;
            }

            var compressedPdf = Path.Combine(stage.FullName, "compressed.pdf");
            var pack = qpdf.Run([finalSource, "--stream-data=compress", "--object-streams=generate", compressedPdf], ct);
            if (!pack.Success)
                throw new IOException(pack.StandardError.Trim());

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(compressedPdf, fullDest, overwrite: true);

            return new LinesToCurvesResult(fullDest, pagesTouched, totalPolylines, totalSegments);
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    internal static (string Content, int PolylinesConverted, int SegmentsReplaced) ConvertStreamContent(
        string content,
        double tension = 0.5,
        int minConsecutiveLines = 2)
    {
        var tokens = TokenizeContent(content);
        if (tokens.Count < 6)
            return (content, 0, 0);

        var replacements = new List<(int StartChar, int EndChar, string Replacement)>();
        int polylines = 0;
        int segments = 0;
        int idx = 0;

        while (idx < tokens.Count)
        {
            // Procura "x0 y0 m" seguido por 2 ou mais "xi yi l"
            if (idx + 2 < tokens.Count &&
                tokens[idx + 2].Text == "m" &&
                TryNum(tokens[idx].Text, out double x0) &&
                TryNum(tokens[idx + 1].Text, out double y0))
            {
                var pts = new List<PdfPt> { new(x0, y0) };
                int scan = idx + 3;
                while (scan + 2 < tokens.Count &&
                       tokens[scan + 2].Text == "l" &&
                       TryNum(tokens[scan].Text, out double xi) &&
                       TryNum(tokens[scan + 1].Text, out double yi))
                {
                    pts.Add(new PdfPt(xi, yi));
                    scan += 3;
                }

                int lineCount = pts.Count - 1;
                if (lineCount >= minConsecutiveLines)
                {
                    var bezier = BuildSmoothBezierPath(pts, Math.Clamp(tension, 0.1, 1.0));
                    int startChar = tokens[idx].StartIndex;
                    int endChar = tokens[scan - 1].EndIndex;
                    replacements.Add((startChar, endChar, bezier));
                    polylines++;
                    segments += lineCount;
                    idx = scan;
                    continue;
                }
            }

            idx++;
        }

        if (replacements.Count == 0)
            return (content, 0, 0);

        var sb = new StringBuilder(content.Length + 64);
        int copied = 0;
        foreach (var (start, end, rep) in replacements)
        {
            sb.Append(content, copied, start - copied);
            sb.Append(rep);
            copied = end;
        }
        sb.Append(content, copied, content.Length - copied);

        return (sb.ToString(), polylines, segments);
    }

    private static string BuildSmoothBezierPath(List<PdfPt> pts, double tension)
    {
        var sb = new StringBuilder();
        sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.###} {1:0.###} m", pts[0].X, pts[0].Y);

        for (int i = 0; i < pts.Count - 1; i++)
        {
            var p0 = i > 0 ? pts[i - 1] : pts[i];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = i + 2 < pts.Count ? pts[i + 2] : pts[i + 1];

            double cp1x = p1.X + (p2.X - p0.X) * (tension / 3.0);
            double cp1y = p1.Y + (p2.Y - p0.Y) * (tension / 3.0);
            double cp2x = p2.X - (p3.X - p1.X) * (tension / 3.0);
            double cp2y = p2.Y - (p3.Y - p1.Y) * (tension / 3.0);

            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                " {0:0.###} {1:0.###} {2:0.###} {3:0.###} {4:0.###} {5:0.###} c",
                cp1x, cp1y, cp2x, cp2y, p2.X, p2.Y);
        }

        return sb.ToString();
    }

    private static List<TokenSpan> TokenizeContent(string text)
    {
        var list = new List<TokenSpan>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;

            int start = i;
            if (text[i] == '%')
            {
                while (i < text.Length && text[i] is not ('\r' or '\n')) i++;
                continue;
            }
            if (text[i] == '(')
            {
                i = PdfDictionaryText.SkipValue(text, i);
                list.Add(new TokenSpan(text[start..i], start, i));
                continue;
            }
            if (text[i] == '<')
            {
                i = PdfDictionaryText.SkipValue(text, i);
                list.Add(new TokenSpan(text[start..i], start, i));
                continue;
            }
            if (text[i] is '[' or ']')
            {
                i++;
                list.Add(new TokenSpan(text[start..i], start, i));
                continue;
            }
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('[' or ']' or '(' or '<' or '%'))
                i++;
            list.Add(new TokenSpan(text[start..i], start, i));
        }
        return list;
    }

    private static bool TryNum(string s, out double val) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val);

    private static (string Dict, string Payload)? ReadStreamObjectText(string fullPdfText, int objNum)
    {
        var regex = new Regex($@"(?m)^(?:\s*){objNum}\s+\d+\s+obj\b");
        Match? last = null;
        foreach (Match m in regex.Matches(fullPdfText)) last = m;
        if (last is null) return null;

        int dictOpen = fullPdfText.IndexOf("<<", last.Index + last.Length, StringComparison.Ordinal);
        if (dictOpen < 0) return null;
        var dict = PdfDictionaryText.ReadBalancedDictionary(fullPdfText, dictOpen);
        if (dict is null) return null;

        int streamKw = fullPdfText.IndexOf("stream", dictOpen + dict.Length, StringComparison.Ordinal);
        int endObj = fullPdfText.IndexOf("endobj", dictOpen + dict.Length, StringComparison.Ordinal);
        if (streamKw < 0 || (endObj >= 0 && streamKw > endObj)) return null;

        int payloadStart = streamKw + "stream".Length;
        if (payloadStart < fullPdfText.Length && fullPdfText[payloadStart] == '\r') payloadStart++;
        if (payloadStart < fullPdfText.Length && fullPdfText[payloadStart] == '\n') payloadStart++;

        int endStream = fullPdfText.IndexOf("endstream", payloadStart, StringComparison.Ordinal);
        if (endStream < 0) return null;
        int payloadEnd = endStream;
        while (payloadEnd > payloadStart && fullPdfText[payloadEnd - 1] is '\n' or '\r') payloadEnd--;

        return (dict, fullPdfText[payloadStart..payloadEnd]);
    }
}
