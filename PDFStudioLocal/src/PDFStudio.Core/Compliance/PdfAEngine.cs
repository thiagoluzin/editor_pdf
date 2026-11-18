using System.Globalization;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Compliance;

public sealed record PdfAIssue(string Rule, string Message, bool CanAutoFix);

public sealed record PdfAReport(bool IsCompliant, string Profile, IReadOnlyList<PdfAIssue> Issues);

/// <summary>
/// Validador estrutural e gravador de conformidade PDF/A-2b (XMP Metadata + OutputIntent sRGB).
/// </summary>
public static class PdfAEngine
{
    public static PdfAReport Validate(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        var issues = new List<PdfAIssue>();

        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(pdfPath));
        var reader = new PdfTextObjectReader(raw);
        var rootObj = reader.RootObjectNumber();
        var catalog = rootObj > 0 ? reader.DictionaryOf(rootObj) : null;

        if (catalog is null)
        {
            issues.Add(new PdfAIssue("PDF/A-Catalog", "Catálogo do documento inacessível ou comprimido (/ObjStm).", false));
            return new PdfAReport(false, "PDF/A-2b", issues);
        }

        if (raw.Contains("/Encrypt", StringComparison.Ordinal))
        {
            issues.Add(new PdfAIssue("ISO 19005-2 §6.1", "Criptografia (/Encrypt) é proibida em arquivos PDF/A.", false));
        }

        if (raw.Contains("/JavaScript", StringComparison.Ordinal) || raw.Contains("/JS ", StringComparison.Ordinal))
        {
            issues.Add(new PdfAIssue("ISO 19005-2 §6.5", "Ações JavaScript (/JS) não são permitidas em PDF/A.", false));
        }

        var hasMetadata = PdfDictionaryText.FindTopLevelKey(catalog, "Metadata") >= 0
            || raw.Contains("pdfaid:part", StringComparison.Ordinal);
        if (!hasMetadata)
        {
            issues.Add(new PdfAIssue("ISO 19005-2 §6.6", "Fluxo de metadados XMP com identificação pdfaid:part ausente.", true));
        }

        var hasOutputIntent = PdfDictionaryText.FindTopLevelKey(catalog, "OutputIntents") >= 0
            || raw.Contains("/GTS_PDFA1", StringComparison.Ordinal);
        if (!hasOutputIntent)
        {
            issues.Add(new PdfAIssue("ISO 19005-2 §6.2", "OutputIntent de perfil de cor sRGB (/GTS_PDFA1) ausente.", true));
        }

        return new PdfAReport(issues.Count == 0, "PDF/A-2b", issues);
    }

    /// <summary>
    /// Aplica carimbo XMP PDF/A-2b e OutputIntent sRGB no catálogo via atualização incremental limpa.
    /// </summary>
    public static void ApplyPdfA2bComplianceMetadata(
        string sourcePath,
        string outputPath,
        string? documentTitle = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var sourceBytes = File.ReadAllBytes(sourcePath);
        var text = Encoding.Latin1.GetString(sourceBytes);
        var reader = new PdfTextObjectReader(text);
        var rootObjNum = reader.RootObjectNumber();
        var catalogDict = rootObjNum > 0 ? reader.DictionaryOf(rootObjNum) : null;
        if (catalogDict is null)
        {
            throw new NotSupportedException("PDF sem catálogo legível para adicionar metadados PDF/A.");
        }

        var maxObj = FindMaxObjectNumber(text, rootObjNum);
        var xmpObjNum = maxObj + 1;
        var outIntentObjNum = maxObj + 2;

        var title = EscapeXml(string.IsNullOrWhiteSpace(documentTitle)
            ? Path.GetFileNameWithoutExtension(sourcePath)
            : documentTitle.Trim());
        var nowIso = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        var xmpXml = $"""
<?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
<x:xmpmeta xmlns:x="adobe:ns:meta/">
 <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
  <rdf:Description rdf:about=""
    xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/"
    xmlns:dc="http://purl.org/dc/elements/1.1/"
    xmlns:xmp="http://ns.adobe.com/xap/1.0/">
   <pdfaid:part>2</pdfaid:part>
   <pdfaid:conformance>B</pdfaid:conformance>
   <dc:title><rdf:Alt><rdf:li xml:lang="x-default">{title}</rdf:li></rdf:Alt></dc:title>
   <xmp:CreatorTool>PDF Studio Local 2.0</xmp:CreatorTool>
   <xmp:CreateDate>{nowIso}</xmp:CreateDate>
  </rdf:Description>
 </rdf:RDF>
</x:xmpmeta>
<?xpacket end="w"?>
""";
        var xmpBytes = Encoding.UTF8.GetBytes(xmpXml);

        var updatedCatalog = SetEntry(catalogDict, "Metadata", $"{xmpObjNum} 0 R");
        updatedCatalog = SetEntry(updatedCatalog, "OutputIntents", $"[{outIntentObjNum} 0 R]");

        var outIntentDict = "<< /Type /OutputIntent /S /GTS_PDFA1 /OutputConditionIdentifier (sRGB IEC61966-2.1) /Info (sRGB IEC61966-2.1) >>";

        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (xmpObjNum, BuildStreamObjBytes(xmpObjNum, $"<< /Type /Metadata /Subtype /XML /Length {xmpBytes.Length} >>", xmpBytes)),
            (outIntentObjNum, Encoding.Latin1.GetBytes($"{outIntentObjNum} 0 obj\n{outIntentDict}\nendobj\n")),
            (rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} 0 obj\n{updatedCatalog}\nendobj\n")),
        };

        AppendIncrementalObjects(sourceBytes, outputPath, objects, maxObj + 2, rootObjNum);
    }

    internal static void AppendIncrementalObjects(
        byte[] sourceBytes,
        string outputPath,
        IReadOnlyList<(int ObjNum, byte[] BodyBytes)> objects,
        int highestObjectNumber,
        int rootObjNum)
    {
        var prevXref = FindLastStartXref(sourceBytes);
        using var ms = new MemoryStream(sourceBytes.Length + 4096);
        ms.Write(sourceBytes, 0, sourceBytes.Length);
        if (sourceBytes.Length == 0 || sourceBytes[^1] != (byte)'\n')
        {
            ms.WriteByte((byte)'\n');
        }

        var offsets = new SortedDictionary<int, long>();
        foreach (var (objNum, body) in objects)
        {
            offsets[objNum] = ms.Position;
            ms.Write(body, 0, body.Length);
        }

        var xrefPos = ms.Position;
        var xrefSb = new StringBuilder();
        xrefSb.Append("xref\n");
        foreach (var kv in offsets)
        {
            xrefSb.Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append(" 1\n");
            xrefSb.Append(kv.Value.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        }

        var size = highestObjectNumber + 1;
        xrefSb.Append("trailer\n<< /Size ").Append(size.ToString(CultureInfo.InvariantCulture));
        xrefSb.Append(" /Root ").Append(rootObjNum.ToString(CultureInfo.InvariantCulture)).Append(" 0 R");
        if (prevXref > 0)
        {
            xrefSb.Append(" /Prev ").Append(prevXref.ToString(CultureInfo.InvariantCulture));
        }
        xrefSb.Append(" >>\nstartxref\n").Append(xrefPos.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");

        var trailerBytes = Encoding.ASCII.GetBytes(xrefSb.ToString());
        ms.Write(trailerBytes, 0, trailerBytes.Length);

        var tmp = outputPath + ".tmp";
        File.WriteAllBytes(tmp, ms.ToArray());
        File.Move(tmp, outputPath, overwrite: true);
    }

    internal static long FindLastStartXref(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        var idx = text.LastIndexOf("startxref", StringComparison.Ordinal);
        if (idx < 0) return -1;
        var pos = idx + "startxref".Length;
        while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
        var start = pos;
        while (pos < text.Length && char.IsAsciiDigit(text[pos])) pos++;
        return long.TryParse(text.AsSpan(start, pos - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) ? val : -1;
    }

    internal static int FindMaxObjectNumber(string latin1Text, int fallbackMin)
    {
        var max = fallbackMin;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(latin1Text, @"(?:^|\s)(\d+)\s+0\s+obj"))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > max)
            {
                max = n;
            }
        }
        return max;
    }

    private static byte[] BuildStreamObjBytes(int objNum, string dict, byte[] data)
    {
        var head = Encoding.ASCII.GetBytes($"{objNum} 0 obj\n{dict}\nstream\n");
        var foot = Encoding.ASCII.GetBytes("\nendstream\nendobj\n");
        var all = new byte[head.Length + data.Length + foot.Length];
        Array.Copy(head, 0, all, 0, head.Length);
        Array.Copy(data, 0, all, head.Length, data.Length);
        Array.Copy(foot, 0, all, head.Length + data.Length, foot.Length);
        return all;
    }

    private static string SetEntry(string dict, string key, string value)
    {
        var at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0)
        {
            return PdfDictionaryText.InsertEntry(dict, PdfDictionaryText.EndOfDictionary(dict, 0), key, value);
        }
        var vs = PdfDictionaryText.SkipWhitespace(dict, at);
        var ve = PdfDictionaryText.SkipValue(dict, vs);
        return dict[..vs] + value + dict[ve..];
    }

    private static string EscapeXml(string raw) => raw
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal);
}
