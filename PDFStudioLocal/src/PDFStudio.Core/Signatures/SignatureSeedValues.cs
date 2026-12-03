using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Forms;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Signatures;

public sealed record SignatureSeedValue(
    string? Filter = null,
    IReadOnlyList<string>? SubFilters = null,
    IReadOnlyList<string>? Reasons = null,
    string? TimestampUrl = null,
    bool TimestampRequired = false,
    int Flags = 0)
{
    public bool FilterRequired => (Flags & 1) != 0;
    public bool SubFilterRequired => (Flags & 2) != 0;
    public bool ReasonsRequired => (Flags & 16) != 0;
    public bool AddRevInfo => (Flags & 128) != 0;
}

/// <summary>
/// Leitura, gravação e imposição de valores semente de assinatura (/SV em campos /FT /Sig).
/// </summary>
public static class SignatureSeedValues
{
    public static SignatureSeedValue? ReadFromField(string pdfPath, string fieldName, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);

        var qpdf = new QpdfTool();
        var fieldsRes = qpdf.Run(["--warning-exit-0", "--json", "--json-key=acroform", Path.GetFullPath(pdfPath)], token);
        if (!fieldsRes.Success) return null;

        var fields = JsonNode.Parse(fieldsRes.StandardOutput)?["acroform"]?["fields"]?.AsArray().OfType<JsonObject>() ?? [];
        foreach (var field in fields)
        {
            var fullName = (string?)field["fullname"];
            if (!string.Equals(fullName, fieldName, StringComparison.Ordinal))
                continue;

            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(File.ReadAllBytes(pdfPath));
            var catalog = reader.DictionaryOf(reader.RootObjectNumber());
            if (catalog is null) return null;

            foreach (var candidate in FindMatchingSigFieldObjects(reader, fieldName))
            {
                var svDict = reader.DictionaryEntry(candidate.Dict, "SV");
                if (!string.IsNullOrEmpty(svDict))
                    return ParseSeedDictionary(reader, svDict);
            }
        }
        return null;
    }

    public static void WriteToField(
        string sourcePath,
        string destinationPath,
        string fieldName,
        SignatureSeedValue seed,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        ArgumentNullException.ThrowIfNull(seed);
        token.ThrowIfCancellationRequested();

        var sourceBytes = File.ReadAllBytes(sourcePath);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        var targets = FindMatchingSigFieldObjects(reader, fieldName);
        if (targets.Count == 0)
            throw new InvalidOperationException($"Campo de assinatura '{fieldName}' não encontrado.");

        int rootObjNum = reader.RootObjectNumber();
        int nextObj = reader.HighestIndexedObject;
        int svObjNum = ++nextObj;

        var svParts = new StringBuilder("<< /Type /SV");
        if (!string.IsNullOrWhiteSpace(seed.Filter))
            svParts.Append(" /Filter /").Append(seed.Filter.TrimStart('/'));
        if (seed.SubFilters is { Count: > 0 })
        {
            var sf = string.Join(' ', seed.SubFilters.Select(s => "/" + s.TrimStart('/')));
            svParts.Append(" /SubFilter [").Append(sf).Append(']');
        }
        if (seed.Reasons is { Count: > 0 })
        {
            var reasons = string.Join(' ', seed.Reasons.Select(PdfDictionaryText.TextString));
            svParts.Append(" /Reasons [").Append(reasons).Append(']');
        }
        if (!string.IsNullOrWhiteSpace(seed.TimestampUrl))
        {
            int tspObj = ++nextObj;
            var tspDict = $"<< /URL ({seed.TimestampUrl}) /F {(seed.TimestampRequired ? 1 : 0)} >>";
            // Create TimeStamp dictionary object and reference it
            var updatedFields = new List<(int ObjNum, byte[] BodyBytes)>();
            svParts.Append(" /TimeStamp ").Append(tspObj).Append(" 0 R");
            int effectiveFlags = seed.Flags | (seed.AddRevInfo ? 128 : 0);
            svParts.Append(" /Ff ").Append(effectiveFlags.ToString(CultureInfo.InvariantCulture)).Append(" >>");

            updatedFields.Add((tspObj, Encoding.Latin1.GetBytes($"{tspObj} 0 obj\n{tspDict}\nendobj\n")));
            updatedFields.Add((svObjNum, Encoding.Latin1.GetBytes($"{svObjNum} 0 obj\n{svParts}\nendobj\n")));
            foreach (var target in targets)
            {
                var updated = PdfAEngine.SetEntry(target.Dict, "SV", $"{svObjNum} 0 R");
                updatedFields.Add((target.ObjNum, Encoding.Latin1.GetBytes($"{target.ObjNum} {reader.GenerationOf(target.ObjNum)} obj\n{updated}\nendobj\n")));
            }
            PdfAEngine.AppendIncrementalObjects(sourceBytes, destinationPath, updatedFields, nextObj, rootObjNum, reader);
            return;
        }

        svParts.Append(" /Ff ").Append(seed.Flags.ToString(CultureInfo.InvariantCulture)).Append(" >>");
        var objects = new List<(int ObjNum, byte[] BodyBytes)>
        {
            (svObjNum, Encoding.Latin1.GetBytes($"{svObjNum} 0 obj\n{svParts}\nendobj\n"))
        };
        foreach (var target in targets)
        {
            var updated = PdfAEngine.SetEntry(target.Dict, "SV", $"{svObjNum} 0 R");
            objects.Add((target.ObjNum, Encoding.Latin1.GetBytes($"{target.ObjNum} {reader.GenerationOf(target.ObjNum)} obj\n{updated}\nendobj\n")));
        }
        PdfAEngine.AppendIncrementalObjects(sourceBytes, destinationPath, objects, nextObj, rootObjNum, reader);
    }

    public static string? Validate(SignatureSeedValue? seed, bool usePades, string? reason, bool hasTimestamp)
    {
        if (seed is null) return reason;

        if (seed.FilterRequired && !string.IsNullOrWhiteSpace(seed.Filter)
            && !string.Equals(seed.Filter.TrimStart('/'), "Adobe.PPKLite", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"O campo exige o filtro de assinatura '{seed.Filter}', não compatível com Adobe.PPKLite.");
        }

        if (seed.SubFilterRequired && seed.SubFilters is { Count: > 0 })
        {
            string chosenSubFilter = usePades ? "ETSI.CAdES.detached" : "adbe.pkcs7.detached";
            if (!seed.SubFilters.Any(s => string.Equals(s.TrimStart('/'), chosenSubFilter, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"O campo exige SubFilter compatível com [{string.Join(", ", seed.SubFilters)}], mas a assinatura usaria '{chosenSubFilter}'.");
            }
        }

        if (seed.TimestampRequired && !hasTimestamp)
        {
            throw new InvalidOperationException("As restrições do campo (/SV) exigem inclusão de carimbo do tempo RFC 3161.");
        }

        if (seed.ReasonsRequired && seed.Reasons is { Count: > 0 })
        {
            if (string.IsNullOrWhiteSpace(reason))
                return seed.Reasons[0];
            if (!seed.Reasons.Contains(reason.Trim(), StringComparer.Ordinal))
                throw new InvalidOperationException(
                    $"Motivo '{reason}' não permitido pelo campo (/SV). Permitidos: {string.Join("; ", seed.Reasons)}.");
        }

        return reason;
    }

    internal static SignatureSeedValue? ReadFromReader(PdfTextObjectReader reader, string fieldName)
    {
        foreach (var candidate in FindMatchingSigFieldObjects(reader, fieldName))
        {
            var svDict = reader.DictionaryEntry(candidate.Dict, "SV");
            if (!string.IsNullOrEmpty(svDict))
                return ParseSeedDictionary(reader, svDict);
        }
        return null;
    }

    private static List<(int ObjNum, string Dict)> FindMatchingSigFieldObjects(PdfTextObjectReader reader, string fieldName)
    {
        var list = new List<(int ObjNum, string Dict)>();
        var formFields = AcroFormEngine.ReadFields(reader);
        var seen = new HashSet<int>();
        foreach (var f in formFields)
        {
            if (f.Kind != PdfFormFieldKind.SignatureField || !string.Equals(f.Name, fieldName, StringComparison.Ordinal))
                continue;
            int owner = f.ParentFieldObjectNumber > 0 ? f.ParentFieldObjectNumber : f.WidgetObjectNumber;
            if (owner > 0 && seen.Add(owner) && reader.DictionaryOf(owner) is { } dict)
                list.Add((owner, dict));
        }
        return list;
    }

    private static SignatureSeedValue ParseSeedDictionary(PdfTextObjectReader reader, string svDict)
    {
        string? filter = ReadName(svDict, "Filter");
        var subFilters = ReadNameArray(svDict, "SubFilter");
        var reasons = ReadStringArray(svDict, "Reasons");
        int flags = ReadInt(svDict, "Ff") ?? 0;

        string? tspUrl = null;
        bool tspRequired = false;
        var tspDict = reader.DictionaryEntry(svDict, "TimeStamp");
        if (!string.IsNullOrEmpty(tspDict))
        {
            tspUrl = ReadLiteralOrHexString(tspDict, "URL");
            tspRequired = (ReadInt(tspDict, "F") ?? 0) != 0;
        }

        return new SignatureSeedValue(filter, subFilters, reasons, tspUrl, tspRequired, flags);
    }

    private static string? ReadName(string dict, string key)
    {
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length || dict[i] != '/') return null;
        int s = i + 1;
        int e = s;
        while (e < dict.Length && !char.IsWhiteSpace(dict[e]) && dict[e] is not ('/' or '<' or '>' or '[' or ']')) e++;
        return e > s ? dict[s..e] : null;
    }

    private static List<string> ReadNameArray(string dict, string key)
    {
        var items = new List<string>();
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return items;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length || dict[i] != '[') return items;
        int close = dict.IndexOf(']', i);
        if (close < 0) return items;
        int p = i + 1;
        while (p < close)
        {
            if (dict[p] == '/')
            {
                int s = p + 1;
                p++;
                while (p < close && !char.IsWhiteSpace(dict[p]) && dict[p] != '/') p++;
                if (p > s) items.Add(dict[s..p]);
            }
            else p++;
        }
        return items;
    }

    private static List<string> ReadStringArray(string dict, string key)
    {
        var items = new List<string>();
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return items;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length || dict[i] != '[') return items;
        int close = dict.IndexOf(']', i);
        if (close < 0) return items;
        int p = i + 1;
        while (p < close)
        {
            p = PdfDictionaryText.SkipWhitespace(dict, p);
            if (p >= close) break;
            if (dict[p] == '(' || dict[p] == '<')
            {
                int end = PdfDictionaryText.SkipValue(dict, p);
                var decoded = DecodePdfText(dict[p..end]);
                if (!string.IsNullOrEmpty(decoded)) items.Add(decoded);
                p = end;
            }
            else p++;
        }
        return items;
    }

    private static string? ReadLiteralOrHexString(string dict, string key)
    {
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length || (dict[i] != '(' && dict[i] != '<')) return null;
        int end = PdfDictionaryText.SkipValue(dict, i);
        return DecodePdfText(dict[i..end]);
    }

    private static int? ReadInt(string dict, string key)
    {
        int keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        int s = i;
        while (i < dict.Length && (char.IsAsciiDigit(dict[i]) || dict[i] == '-')) i++;
        return i > s && int.TryParse(dict.AsSpan(s, i - s), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
    }

    private static string DecodePdfText(string token)
    {
        if (token.StartsWith("(", StringComparison.Ordinal) && token.EndsWith(")", StringComparison.Ordinal))
            return token[1..^1].Replace("\\(", "(").Replace("\\)", ")").Replace("\\\\", "\\");
        if (token.StartsWith("<FEFF", StringComparison.OrdinalIgnoreCase) && token.EndsWith(">", StringComparison.Ordinal))
            return Encoding.BigEndianUnicode.GetString(Convert.FromHexString(token[5..^1]));
        if (token.StartsWith("<", StringComparison.Ordinal) && token.EndsWith(">", StringComparison.Ordinal))
            return Encoding.Latin1.GetString(Convert.FromHexString(token[1..^1]));
        return token;
    }
}
