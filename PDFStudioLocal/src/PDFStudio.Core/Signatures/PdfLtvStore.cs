using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.Core.Split;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Core.Signatures;

public sealed record PdfLtvData(
    IReadOnlyList<byte[]> Certificates,
    IReadOnlyList<byte[]> Crls,
    IReadOnlyList<byte[]> Ocsps);

public sealed record PdfDssSnapshot(
    bool HasDss,
    IReadOnlyList<byte[]> Certificates,
    IReadOnlyList<byte[]> Crls,
    IReadOnlyList<byte[]> Ocsps,
    IReadOnlySet<string> VriKeys);

/// <summary>
/// Leitura e gravação incremental do dicionário PAdES LTV (/DSS e /VRI) segundo ETSI EN 319 142-1.
/// </summary>
public static class PdfLtvStore
{
    public static PdfDssSnapshot ReadDss(string pdfPath, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        token.ThrowIfCancellationRequested();

        try
        {
            using var doc = PdfDocument.Open(pdfPath);
            var catalog = doc.Structure.Catalog.CatalogDictionary;
            var dssDict = PdfTokenNavigator.GetDictionary(doc, catalog, "DSS");
            if (dssDict is null)
            {
                return new PdfDssSnapshot(false, [], [], [], new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }

            var certs = new List<byte[]>();
            var crls = new List<byte[]>();
            var ocsps = new List<byte[]>();
            var seenCertHashes = new HashSet<string>(StringComparer.Ordinal);
            var seenCrlHashes = new HashSet<string>(StringComparer.Ordinal);
            var seenOcspHashes = new HashSet<string>(StringComparer.Ordinal);

            CollectStreams(doc, dssDict, "Certs", certs, seenCertHashes);
            CollectStreams(doc, dssDict, "CRLs", crls, seenCrlHashes);
            CollectStreams(doc, dssDict, "OCSPs", ocsps, seenOcspHashes);

            var vriKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var vriDict = PdfTokenNavigator.GetDictionary(doc, dssDict, "VRI");
            if (vriDict is not null)
            {
                foreach (var pair in vriDict.Data)
                {
                    token.ThrowIfCancellationRequested();
                    vriKeys.Add(pair.Key);
                    var vriEntry = PdfTokenNavigator.ResolveDictionary(doc, pair.Value);
                    if (vriEntry is null) continue;
                    CollectStreams(doc, vriEntry, "Cert", certs, seenCertHashes);
                    CollectStreams(doc, vriEntry, "CRL", crls, seenCrlHashes);
                    CollectStreams(doc, vriEntry, "OCSP", ocsps, seenOcspHashes);
                }
            }

            return new PdfDssSnapshot(true, certs, crls, ocsps, vriKeys);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PdfDssSnapshot(false, [], [], [], new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }
    }

    public static void EmbedLtv(
        string sourcePath,
        string destinationPath,
        PdfLtvData ltvData,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(ltvData);
        token.ThrowIfCancellationRequested();

        var source = Path.GetFullPath(sourcePath);
        var destination = Path.GetFullPath(destinationPath);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Escolha um caminho de saída diferente do arquivo de origem para incorporar LTV.");

        var signatureHashes = CollectSignatureSha1Hexes(source, token);
        var existingDss = ReadDss(source, token);

        var allCerts = MergeDistinct(existingDss.Certificates, ltvData.Certificates);
        var allCrls = MergeDistinct(existingDss.Crls, ltvData.Crls);
        var allOcsps = MergeDistinct(existingDss.Ocsps, ltvData.Ocsps);

        var sourceBytes = File.ReadAllBytes(source);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        int rootObjNum = reader.RootObjectNumber();
        var catalogDict = reader.DictionaryOf(rootObjNum)
            ?? throw new NotSupportedException("Catálogo do PDF indisponível para incorporar LTV.");

        int nextObj = reader.HighestIndexedObject;
        var objects = new List<(int ObjNum, byte[] BodyBytes)>();

        List<string> WriteStreams(IEnumerable<byte[]> items)
        {
            var refs = new List<string>();
            foreach (var bytes in items)
            {
                token.ThrowIfCancellationRequested();
                if (bytes is null || bytes.Length == 0) continue;
                int objNum = ++nextObj;
                objects.Add((objNum, PdfAEngine.BuildStreamObjBytes(objNum, $"<< /Length {bytes.Length} >>", bytes)));
                refs.Add($"{objNum} 0 R");
            }
            return refs;
        }

        var certRefs = WriteStreams(allCerts);
        var crlRefs = WriteStreams(allCrls);
        var ocspRefs = WriteStreams(allOcsps);

        var vriEntries = new StringBuilder();
        var allVriKeys = new HashSet<string>(existingDss.VriKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var hash in signatureHashes)
            allVriKeys.Add(hash);

        foreach (var key in allVriKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            int vriObj = ++nextObj;
            var entryParts = new StringBuilder("<<");
            if (certRefs.Count > 0) entryParts.Append(" /Cert [").Append(string.Join(' ', certRefs)).Append(']');
            if (crlRefs.Count > 0) entryParts.Append(" /CRL [").Append(string.Join(' ', crlRefs)).Append(']');
            if (ocspRefs.Count > 0) entryParts.Append(" /OCSP [").Append(string.Join(' ', ocspRefs)).Append(']');
            entryParts.Append(" >>");
            objects.Add((vriObj, Encoding.Latin1.GetBytes($"{vriObj} 0 obj\n{entryParts}\nendobj\n")));
            vriEntries.Append(" /").Append(key.ToUpperInvariant()).Append(' ').Append(vriObj).Append(" 0 R");
        }

        int dssObjNum = ++nextObj;
        var dssDict = new StringBuilder("<< /Type /DSS");
        if (certRefs.Count > 0) dssDict.Append(" /Certs [").Append(string.Join(' ', certRefs)).Append(']');
        if (crlRefs.Count > 0) dssDict.Append(" /CRLs [").Append(string.Join(' ', crlRefs)).Append(']');
        if (ocspRefs.Count > 0) dssDict.Append(" /OCSPs [").Append(string.Join(' ', ocspRefs)).Append(']');
        if (vriEntries.Length > 0) dssDict.Append(" /VRI <<").Append(vriEntries).Append(" >>");
        dssDict.Append(" >>");

        var updatedCatalog = PdfAEngine.SetEntry(catalogDict, "DSS", $"{dssObjNum} 0 R");
        objects.Add((dssObjNum, Encoding.Latin1.GetBytes($"{dssObjNum} 0 obj\n{dssDict}\nendobj\n")));
        objects.Add((rootObjNum, Encoding.Latin1.GetBytes($"{rootObjNum} {reader.GenerationOf(rootObjNum)} obj\n{updatedCatalog}\nendobj\n")));

        PdfAEngine.AppendIncrementalObjects(sourceBytes, destination, objects, nextObj, rootObjNum, reader);
    }

    private static List<string> CollectSignatureSha1Hexes(string pdfPath, CancellationToken token)
    {
        var result = new List<string>();
        var qpdf = new QpdfTool();
        var fieldsRes = qpdf.Run(["--warning-exit-0", "--json", "--json-key=acroform", pdfPath], token);
        if (!fieldsRes.Success) return result;
        var fields = JsonNode.Parse(fieldsRes.StandardOutput)?["acroform"]?["fields"]?.AsArray()
            .OfType<JsonObject>().Where(f => (string?)f["fieldtype"] == "/Sig" && f["value"] is not null).ToArray() ?? [];
        if (fields.Length == 0) return result;

        var refs = fields.Select(f => f["value"]).OfType<JsonValue>().Select(v => v.ToString()).Distinct().ToArray();
        JsonObject? objects = null;
        if (refs.Length > 0)
        {
            var args = new List<string> { "--warning-exit-0", "--json-output", "--json-stream-data=none" };
            foreach (var r in refs)
            {
                if (r.EndsWith(" R", StringComparison.Ordinal))
                    args.Add("--json-object=" + r[..^2].Replace(' ', ','));
            }
            args.Add(pdfPath);
            var objRes = qpdf.Run(args, token);
            if (objRes.Success)
                objects = JsonNode.Parse(objRes.StandardOutput)?["qpdf"]?[1]?.AsObject();
        }

        foreach (var field in fields)
        {
            var val = field["value"];
            var dict = val as JsonObject ?? objects?["obj:" + val]?["value"] as JsonObject;
            var raw = (string?)dict?["/Contents"];
            if (raw?.StartsWith("b:", StringComparison.Ordinal) != true) continue;
            var padded = Convert.FromHexString(raw[2..]);
            var der = new AsnReader(padded, AsnEncodingRules.BER).ReadEncodedValue();
            result.Add(Convert.ToHexString(SHA1.HashData(der.Span)));
        }
        return result;
    }

    private static void CollectStreams(
        PdfDocument doc,
        DictionaryToken dict,
        string key,
        List<byte[]> target,
        HashSet<string> seenHashes)
    {
        if (PdfTokenNavigator.Resolve(doc, PdfTokenNavigator.Get(dict, key)) is not ArrayToken array)
            return;

        foreach (var item in array.Data)
        {
            var stream = PdfTokenNavigator.ResolveStream(doc, item);
            if (stream is null) continue;
            byte[] decoded = PdfStreamDecoder.TryDecode(doc, stream, out var data, out _)
                ? data
                : stream.Data.ToArray();
            if (decoded.Length == 0) continue;
            string hash = Convert.ToHexString(SHA256.HashData(decoded));
            if (seenHashes.Add(hash))
                target.Add(decoded);
        }
    }

    private static List<byte[]> MergeDistinct(IReadOnlyList<byte[]> existing, IReadOnlyList<byte[]> incoming)
    {
        var merged = new List<byte[]>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void AddRange(IReadOnlyList<byte[]> items)
        {
            foreach (var item in items)
            {
                if (item is null || item.Length == 0) continue;
                var hash = Convert.ToHexString(SHA256.HashData(item));
                if (seen.Add(hash)) merged.Add(item);
            }
        }
        AddRange(existing);
        AddRange(incoming);
        return merged;
    }
}
