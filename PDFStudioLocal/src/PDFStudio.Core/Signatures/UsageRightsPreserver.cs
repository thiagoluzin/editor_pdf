using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Signatures;

public sealed record UsageRightsInfo(
    bool HasUsageRights,
    string? SignatureObjectRef,
    int[]? ByteRange,
    IReadOnlyList<string> Rights,
    bool ByteRangeIntact);

/// <summary>
/// Detecta assinaturas de direitos de uso do Acrobat/Reader (/Catalog /Perms /UR3)
/// e grava atualizações incrementais preservando integralmente o prefixo assinado original.
/// </summary>
public static partial class UsageRightsPreserver
{
    private static readonly string[] KnownTransformCategories = ["Document", "Annots", "Form", "Signature", "EF"];

    public static UsageRightsInfo Inspect(string pdfPath)
    {
        var full = Path.GetFullPath(pdfPath);
        if (!File.Exists(full)) throw new FileNotFoundException("PDF não encontrado.", full);

        var bytes = File.ReadAllBytes(full);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(bytes);
        int rootObj = reader.RootObjectNumber();
        var catalog = reader.DictionaryOf(rootObj);
        if (string.IsNullOrEmpty(catalog))
            return new UsageRightsInfo(false, null, null, [], false);

        var permsRaw = ResolveEntryDictionary(reader, catalog, "Perms");
        if (string.IsNullOrEmpty(permsRaw))
            return new UsageRightsInfo(false, null, null, [], false);

        string? urRef = null;
        if (PdfDictionaryText.FindTopLevelKey(permsRaw, "UR3") is int ur3At && ur3At >= 0)
            urRef = ExtractRef(permsRaw, "UR3");
        else if (PdfDictionaryText.FindTopLevelKey(permsRaw, "UR") is int urAt && urAt >= 0)
            urRef = ExtractRef(permsRaw, "UR");

        string? urDict = null;
        if (!string.IsNullOrWhiteSpace(urRef) && TryParseRefObjNum(urRef, out int urObjNum))
            urDict = reader.DictionaryOf(urObjNum);
        else
            urDict = ResolveEntryDictionary(reader, permsRaw, "UR3") ?? ResolveEntryDictionary(reader, permsRaw, "UR");

        if (string.IsNullOrEmpty(urDict))
            return new UsageRightsInfo(false, urRef, null, [], false);

        var byteRangeMatch = ByteRangeRegex().Match(urDict);
        int[]? byteRange = null;
        bool intact = false;
        if (byteRangeMatch.Success)
        {
            byteRange =
            [
                int.Parse(byteRangeMatch.Groups[1].Value),
                int.Parse(byteRangeMatch.Groups[2].Value),
                int.Parse(byteRangeMatch.Groups[3].Value),
                int.Parse(byteRangeMatch.Groups[4].Value)
            ];
            long end = (long)byteRange[2] + byteRange[3];
            intact = byteRange[0] == 0 && byteRange[1] > 0 && byteRange[2] > byteRange[1] && end <= bytes.Length;
        }

        var rights = new List<string>();
        foreach (var category in KnownTransformCategories)
        {
            var m = Regex.Match(urDict, $@"/{category}\s*\[(.*?)\]", RegexOptions.Singleline);
            if (!m.Success) continue;
            foreach (Match token in NameRegex().Matches(m.Groups[1].Value))
                rights.Add($"{category}:{token.Groups[1].Value}");
        }

        return new UsageRightsInfo(true, urRef, byteRange, rights, intact);
    }

    public static void SaveIncrementalPreservingUsageRights(
        string sourcePdf,
        string destinationPdf,
        IReadOnlyList<(int ObjNum, byte[] BodyBytes)> updatedObjects)
    {
        ArgumentNullException.ThrowIfNull(updatedObjects);
        var fullSource = Path.GetFullPath(sourcePdf);
        var fullDest = Path.GetFullPath(destinationPdf);
        if (!File.Exists(fullSource)) throw new FileNotFoundException("PDF não encontrado.", fullSource);

        var sourceBytes = File.ReadAllBytes(fullSource);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        int rootObjNum = reader.RootObjectNumber();
        int maxObj = Math.Max(reader.HighestIndexedObject, PdfAEngine.FindMaxObjectNumber(Encoding.Latin1.GetString(sourceBytes), reader.HighestIndexedObject));

        var framed = updatedObjects.Select(item =>
        {
            var text = Encoding.Latin1.GetString(item.BodyBytes);
            if (text.TrimStart().StartsWith($"{item.ObjNum} ", StringComparison.Ordinal))
                return item;
            var gen = reader.GenerationOf(item.ObjNum);
            return (item.ObjNum, Encoding.Latin1.GetBytes($"{item.ObjNum} {gen} obj\n{text}\nendobj\n"));
        }).ToArray();

        int finalMaxObj = Math.Max(maxObj, framed.Length > 0 ? framed.Max(x => x.ObjNum) : maxObj);
        var destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
        PdfAEngine.AppendIncrementalObjects(sourceBytes, fullDest, framed, finalMaxObj, rootObjNum, reader);
    }

    public static void SaveIncrementalPageEntry(
        string sourcePdf,
        string destinationPdf,
        int objectNumber,
        string entryKey,
        string entryValue)
    {
        var sourceBytes = File.ReadAllBytes(Path.GetFullPath(sourcePdf));
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(sourceBytes);
        var dict = reader.DictionaryOf(objectNumber)
            ?? throw new InvalidDataException($"Objeto {objectNumber} não encontrado.");
        var updated = PdfAEngine.SetEntry(dict, entryKey, entryValue);
        SaveIncrementalPreservingUsageRights(sourcePdf, destinationPdf, [(objectNumber, Encoding.Latin1.GetBytes(updated))]);
    }

    public static bool VerifySignedPrefixPreserved(string originalPdf, string updatedPdf)
    {
        var origBytes = File.ReadAllBytes(Path.GetFullPath(originalPdf));
        var newBytes = File.ReadAllBytes(Path.GetFullPath(updatedPdf));
        if (newBytes.Length < origBytes.Length) return false;
        return origBytes.AsSpan().SequenceEqual(newBytes.AsSpan(0, origBytes.Length));
    }

    private static string? ResolveEntryDictionary(PdfTextObjectReader reader, string dict, string key)
    {
        int keyPos = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyPos < 0) return null;
        var tail = dict[keyPos..].TrimStart();
        if (tail.StartsWith("<<", StringComparison.Ordinal))
            return ExtractBalancedDict(tail);
        var m = IndirectRefRegex().Match(tail);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int objNum))
            return reader.DictionaryOf(objNum);
        return null;
    }

    private static string? ExtractRef(string dict, string key)
    {
        int keyPos = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyPos < 0) return null;
        var tail = dict[keyPos..].TrimStart();
        var m = IndirectRefRegex().Match(tail);
        return m.Success ? $"{m.Groups[1].Value} {m.Groups[2].Value} R" : null;
    }

    private static bool TryParseRefObjNum(string reference, out int objNum)
    {
        var sp = reference.IndexOf(' ');
        return int.TryParse(sp > 0 ? reference[..sp] : reference, out objNum);
    }

    private static string? ExtractBalancedDict(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length - 1; i++)
        {
            if (text[i] == '<' && text[i + 1] == '<') { depth++; i++; }
            else if (text[i] == '>' && text[i + 1] == '>')
            {
                depth--;
                i++;
                if (depth == 0) return text[..(i + 1)];
            }
        }
        return null;
    }

    [GeneratedRegex(@"^(\d+)\s+(\d+)\s+R")]
    private static partial Regex IndirectRefRegex();

    [GeneratedRegex(@"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]")]
    private static partial Regex ByteRangeRegex();

    [GeneratedRegex(@"/([A-Za-z0-9_]+)")]
    private static partial Regex NameRegex();
}
