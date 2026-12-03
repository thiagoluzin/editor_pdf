using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;
using PDFStudio.Security;

namespace PDFStudio.Core.Security;

public sealed record SensitivityLabelInfo(
    string LabelId,
    string LabelName,
    string? SiteId,
    string? SetDateUtc,
    string? Method,
    bool IsMipProtected);

/// <summary>
/// Inspeciona e aplica metadados de rótulos de confidencialidade Microsoft Purview (MSIP_Label_*) em PDFs locais.
/// </summary>
public static partial class SensitivityLabelInspector
{
    private const string MsipNs = "http://schemas.microsoft.com/office/2020/mipLabelMetadata";

    public static SensitivityLabelInfo? Inspect(string pdfPath)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var rawBytes = File.ReadAllBytes(full);
        var latin1 = Encoding.Latin1.GetString(rawBytes);
        bool mipProtected = latin1.Contains("/Microsoft.DRM", StringComparison.OrdinalIgnoreCase) ||
                            latin1.Contains("/AIP", StringComparison.Ordinal) ||
                            latin1.Contains("/pfile", StringComparison.OrdinalIgnoreCase);

        string? xmp;
        try { xmp = PdfXmpPacket.Read(full); }
        catch { xmp = null; }
        if (string.IsNullOrWhiteSpace(xmp))
            xmp = ExtractLatestRawXmp(latin1);

        if (!string.IsNullOrWhiteSpace(xmp))
        {
            var match = MsipPrefixRegex().Match(xmp);
            if (match.Success)
            {
                var id = match.Groups[1].Value;
                var doc = PdfXmpPacket.Parse(xmp);
                string? FindVal(string suffix)
                {
                    var key = $"MSIP_Label_{id}_{suffix}";
                    return doc.Descendants().FirstOrDefault(e => e.Name.LocalName == key)?.Value.Trim()
                        ?? doc.Descendants().Attributes().FirstOrDefault(a => a.Name.LocalName == key)?.Value.Trim();
                }

                var name = FindVal("Name") ?? id;
                var site = FindVal("SiteId");
                var date = FindVal("SetDate");
                var method = FindVal("Method");
                return new SensitivityLabelInfo(id, name, site, date, method, mipProtected);
            }
        }

        if (mipProtected)
            return new SensitivityLabelInfo("DRM", "Documento protegido por Microsoft Purview RMS", null, null, "RMS", true);

        return null;
    }

    public static void ApplyLabelToCopy(
        string sourcePdf,
        string destinationPdf,
        string labelId,
        string labelName,
        string? siteId = null,
        string method = "Privileged")
    {
        if (string.IsNullOrWhiteSpace(labelId) || string.IsNullOrWhiteSpace(labelName))
            throw new ArgumentException("Informe identificador e nome do rótulo de confidencialidade.");

        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);
        if (string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um destino diferente da origem.");

        string? existingXml;
        try { existingXml = PdfXmpPacket.Read(fullSource); }
        catch { existingXml = null; }
        if (string.IsNullOrWhiteSpace(existingXml))
            existingXml = ExtractLatestRawXmp(Encoding.Latin1.GetString(File.ReadAllBytes(fullSource)));
        XNamespace rdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XNamespace xNs = "adobe:ns:meta/";
        XNamespace msipNs = MsipNs;

        XDocument doc = !string.IsNullOrWhiteSpace(existingXml)
            ? PdfXmpPacket.Parse(existingXml)
            : new XDocument(
                new XElement(xNs + "xmpmeta",
                    new XAttribute(XNamespace.Xmlns + "x", xNs.NamespaceName),
                    new XElement(rdfNs + "RDF",
                        new XAttribute(XNamespace.Xmlns + "rdf", rdfNs.NamespaceName))));

        var rdf = doc.Descendants(rdfNs + "RDF").FirstOrDefault()
            ?? throw new InvalidDataException("Elemento rdf:RDF ausente no XMP.");

        var cleanId = SanitizeXmlName(labelId);
        var setDate = DateTimeOffset.UtcNow.ToString("O");
        var desc = new XElement(rdfNs + "Description",
            new XAttribute(rdfNs + "about", ""),
            new XAttribute(XNamespace.Xmlns + "msip", msipNs.NamespaceName),
            new XElement(msipNs + $"MSIP_Label_{cleanId}_Enabled", "true"),
            new XElement(msipNs + $"MSIP_Label_{cleanId}_Name", labelName.Trim()),
            new XElement(msipNs + $"MSIP_Label_{cleanId}_SetDate", setDate),
            new XElement(msipNs + $"MSIP_Label_{cleanId}_Method", method.Trim()));
        if (!string.IsNullOrWhiteSpace(siteId))
            desc.Add(new XElement(msipNs + $"MSIP_Label_{cleanId}_SiteId", siteId.Trim()));

        rdf.Add(desc);

        var xmpText = "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"
            + doc.Root!.ToString(SaveOptions.DisableFormatting)
            + "\n<?xpacket end=\"w\"?>";
        var xmpBytes = Encoding.UTF8.GetBytes(xmpText);

        var status = new PdfProtectionInspector().Inspect(fullSource);
        if (status.IsEncrypted && !status.SomenteAnexosCriptografados)
            throw new InvalidOperationException("Remova a senha de abertura antes de gravar o rótulo de confidencialidade.");

        var destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

        var qpdf = new QpdfTool();
        if (status.SomenteAnexosCriptografados)
        {
            AppendXmpPreservingEncryptTrailer(qpdf, fullSource, File.ReadAllBytes(fullSource), fullDest, xmpBytes);
            return;
        }

        var stage = Directory.CreateTempSubdirectory("pdfstudio-mip-");
        try
        {
            var unpacked = Path.Combine(stage.FullName, "unpacked.pdf");
            var prep = qpdf.Run([fullSource, "--object-streams=disable", unpacked], CancellationToken.None);
            var patchBase = prep.Success ? unpacked : fullSource;

            var baseBytes = File.ReadAllBytes(patchBase);
            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(baseBytes);
            int rootObj = reader.RootObjectNumber();
            var catalogDict = reader.DictionaryOf(rootObj) ?? throw new InvalidDataException("Catálogo ausente.");
            int nextObj = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(baseBytes), reader.HighestIndexedObject)) + 1;
            var updatedCat = PdfAEngine.SetEntry(catalogDict, "Metadata", $"{nextObj} 0 R");

            PdfAEngine.AppendIncrementalObjects(
                baseBytes,
                fullDest,
                [
                    (nextObj, PdfAEngine.BuildStreamObjBytes(nextObj, $"<< /Type /Metadata /Subtype /XML /Length {xmpBytes.Length} >>", xmpBytes)),
                    (rootObj, Encoding.Latin1.GetBytes($"{rootObj} {reader.GenerationOf(rootObj)} obj\n{updatedCat}\nendobj\n"))
                ],
                nextObj,
                rootObj,
                reader);
        }
        finally
        {
            try { stage.Delete(recursive: true); } catch { }
        }
    }

    private static string? ExtractLatestRawXmp(string latin1)
    {
        int start = latin1.LastIndexOf("<x:xmpmeta", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        int end = latin1.IndexOf("</x:xmpmeta>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        return latin1[start..(end + "</x:xmpmeta>".Length)];
    }

    private static void AppendXmpPreservingEncryptTrailer(
        QpdfTool qpdf,
        string sourcePdf,
        byte[] sourceBytes,
        string outputPdf,
        byte[] xmpBytes)
    {
        var jsonRes = qpdf.Run(["--json", "--json-key=qpdf", "--json-stream-data=none", sourcePdf], CancellationToken.None);
        var qpdfObj = (!string.IsNullOrWhiteSpace(jsonRes.StandardOutput)
            ? JsonNode.Parse(jsonRes.StandardOutput)?["qpdf"]?[1]?.AsObject()
            : null) ?? throw new InvalidDataException("Não foi possível ler metadados JSON do envelope PDF.");

        var trailerObj = qpdfObj["trailer"]?["value"]?.AsObject()
            ?? throw new InvalidDataException("Trailer ausente no PDF.");

        var rootToken = trailerObj["/Root"]?.ToString()
            ?? throw new InvalidDataException("/Root ausente no trailer.");
        var (rootObj, rootGen) = PdfDictionaryText.ReadReference(rootToken, 0);
        if (rootObj <= 0) throw new InvalidDataException("Referência /Root inválida.");

        var latin1 = Encoding.Latin1.GetString(sourceBytes);
        var textReader = new PdfTextObjectReader(latin1);
        var catalogDict = textReader.DictionaryOf(rootObj)
            ?? SerializeQpdfDict(qpdfObj["obj:" + rootToken]?["value"]?.AsObject())
            ?? throw new InvalidDataException("Catálogo ausente no PDF.");

        int nextObj = PdfAEngine.FindMaxObjectNumber(latin1, rootObj) + 1;
        var updatedCat = PdfAEngine.SetEntry(catalogDict, "Metadata", $"{nextObj} 0 R");

        string? encryptRef = trailerObj["/Encrypt"]?.ToString();
        string? infoRef = trailerObj["/Info"]?.ToString();
        string? rawIdEntry = TryExtractRawTrailerEntry(latin1, "ID");

        var streamBytes = PdfAEngine.BuildStreamObjBytes(
            nextObj,
            $"<< /Type /Metadata /Subtype /XML /Length {xmpBytes.Length} >>",
            xmpBytes);
        var catBytes = Encoding.Latin1.GetBytes($"{rootObj} {Math.Max(0, rootGen)} obj\n{updatedCat}\nendobj\n");

        long prevXref = PdfAEngine.FindLastStartXref(sourceBytes);
        var tmp = outputPdf + ".tmp";
        try
        {
            using (var ms = File.Create(tmp))
            {
                ms.Write(sourceBytes);
                if (sourceBytes.Length == 0 || sourceBytes[^1] != (byte)'\n')
                    ms.WriteByte((byte)'\n');

                var offsets = new SortedDictionary<int, long>();
                offsets[nextObj] = ms.Position;
                ms.Write(streamBytes, 0, streamBytes.Length);
                offsets[rootObj] = ms.Position;
                ms.Write(catBytes, 0, catBytes.Length);

                long xrefPos = ms.Position;
                var sb = new StringBuilder();
                sb.Append("xref\n");
                foreach (var kv in offsets)
                {
                    int gen = kv.Key == rootObj ? Math.Max(0, rootGen) : 0;
                    sb.Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append(" 1\n");
                    sb.Append(kv.Value.ToString("D10", CultureInfo.InvariantCulture)).Append(' ')
                      .Append(gen.ToString("D5", CultureInfo.InvariantCulture)).Append(" n \n");
                }

                sb.Append("trailer\n<< /Size ").Append((nextObj + 1).ToString(CultureInfo.InvariantCulture));
                sb.Append(" /Root ").Append(rootObj.ToString(CultureInfo.InvariantCulture)).Append(' ')
                  .Append(Math.Max(0, rootGen).ToString(CultureInfo.InvariantCulture)).Append(" R");
                if (!string.IsNullOrWhiteSpace(encryptRef)) sb.Append(" /Encrypt ").Append(encryptRef);
                if (!string.IsNullOrWhiteSpace(infoRef)) sb.Append(" /Info ").Append(infoRef);
                if (!string.IsNullOrWhiteSpace(rawIdEntry)) sb.Append(" /ID ").Append(rawIdEntry);
                if (prevXref > 0) sb.Append(" /Prev ").Append(prevXref.ToString(CultureInfo.InvariantCulture));
                sb.Append(" >>\nstartxref\n").Append(xrefPos.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");

                var trailerBytes = Encoding.Latin1.GetBytes(sb.ToString());
                ms.Write(trailerBytes, 0, trailerBytes.Length);
                ms.Flush(flushToDisk: true);
            }
            File.Move(tmp, outputPdf, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static string? TryExtractRawTrailerEntry(string latin1, string key)
    {
        int trailerPos = latin1.LastIndexOf("trailer", StringComparison.Ordinal);
        if (trailerPos < 0) return null;
        int dictOpen = latin1.IndexOf("<<", trailerPos, StringComparison.Ordinal);
        if (dictOpen < 0) return null;
        var dict = PdfDictionaryText.ReadBalancedDictionary(latin1, dictOpen);
        if (dict is null) return null;
        int at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        int vs = PdfDictionaryText.SkipWhitespace(dict, at);
        int ve = PdfDictionaryText.SkipValue(dict, vs);
        return ve > vs ? dict[vs..ve].Trim() : null;
    }

    private static string? SerializeQpdfDict(JsonObject? dictObj)
    {
        if (dictObj is null) return null;
        var sb = new StringBuilder("<<");
        foreach (var kv in dictObj)
            sb.Append(' ').Append(kv.Key).Append(' ').Append(SerializeQpdfNode(kv.Value));
        sb.Append(" >>");
        return sb.ToString();
    }

    private static string SerializeQpdfNode(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject o => SerializeQpdfDict(o) ?? "<< >>",
        JsonArray a => "[" + string.Join(" ", a.Select(SerializeQpdfNode)) + "]",
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue v when v.TryGetValue<long>(out var l) => l.ToString(CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<double>(out var d) => d.ToString(CultureInfo.InvariantCulture),
        _ => SerializeQpdfString(node.ToString())
    };

    private static string SerializeQpdfString(string raw)
    {
        if (raw.StartsWith('/') || raw.EndsWith(" R", StringComparison.Ordinal))
            return raw;
        if (raw.StartsWith("u:", StringComparison.Ordinal))
            raw = raw[2..];
        return "(" + raw.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";
    }

    private static string SanitizeXmlName(string id) =>
        InvalidXmlNameCharsRegex().Replace(id.Trim(), "_");

    [GeneratedRegex(@"MSIP_Label_([A-Za-z0-9_\-]+)_Enabled")]
    private static partial Regex MsipPrefixRegex();

    [GeneratedRegex(@"[^A-Za-z0-9_\-]")]
    private static partial Regex InvalidXmlNameCharsRegex();
}
