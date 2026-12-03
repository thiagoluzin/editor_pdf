using System.Globalization;
using System.Text;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Pdf;

public sealed record EmbeddedFontInfo(
    int FontObjectNumber,
    int DescriptorObjectNumber,
    int FontFileObjectNumber,
    string FontName,
    string Subtype,
    bool IsSubset,
    bool IsEmbedded,
    long EmbeddedBytes,
    string? EmbeddedKey)
{
    public string StatusLabel => !IsEmbedded
        ? "Não incorporada"
        : IsSubset ? "Subconjunto incorporado" : "Incorporada";

    public string SizeLabel => !IsEmbedded ? "—" :
        EmbeddedBytes >= 1024 ? $"{EmbeddedBytes / 1024.0:F1} KB" : $"{EmbeddedBytes} B";
}

public sealed record FontUnembedReport(
    int UnembeddedCount,
    long BytesBefore,
    long BytesAfter)
{
    public long BytesSaved => Math.Max(0, BytesBefore - BytesAfter);
}

public static class FontOptimizer
{
    private static readonly string[] FontFileKeys = ["FontFile", "FontFile2", "FontFile3"];

    public static IReadOnlyList<EmbeddedFontInfo> InspectFonts(string path, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();

        var bytes = File.ReadAllBytes(path);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(bytes);
        var fonts = new List<EmbeddedFontInfo>();
        var seenDescriptors = new HashSet<int>();

        for (int objNum = 1; objNum <= reader.HighestIndexedObject; objNum++)
        {
            token.ThrowIfCancellationRequested();
            var dict = reader.DictionaryOf(objNum);
            if (string.IsNullOrEmpty(dict))
                continue;

            var typeName = ReadNameEntry(dict, "Type");
            if (!string.Equals(typeName, "Font", StringComparison.Ordinal))
                continue;

            var subtype = ReadNameEntry(dict, "Subtype") ?? "Font";
            if (string.Equals(subtype, "Type0", StringComparison.Ordinal))
            {
                var descRef = ReadFirstArrayReference(dict, "DescendantFonts");
                if (descRef > 0 && reader.DictionaryOf(descRef) is { } cidDict)
                {
                    var info = BuildFontInfo(reader, objNum, dict, cidDict, seenDescriptors);
                    if (info is not null)
                        fonts.Add(info);
                }
                continue;
            }

            if (subtype is "CIDFontType0" or "CIDFontType2")
                continue;

            var simpleInfo = BuildFontInfo(reader, objNum, dict, dict, seenDescriptors);
            if (simpleInfo is not null)
                fonts.Add(simpleInfo);
        }

        // Fallback if a standalone CIDFont exists without a Type0 wrapper.
        for (int objNum = 1; objNum <= reader.HighestIndexedObject; objNum++)
        {
            token.ThrowIfCancellationRequested();
            var dict = reader.DictionaryOf(objNum);
            if (string.IsNullOrEmpty(dict))
                continue;
            var subtype = ReadNameEntry(dict, "Subtype");
            if (subtype is not ("CIDFontType0" or "CIDFontType2"))
                continue;
            var info = BuildFontInfo(reader, objNum, dict, dict, seenDescriptors);
            if (info is not null)
                fonts.Add(info);
        }

        return fonts;
    }

    public static FontUnembedReport UnembedFonts(
        string source,
        string destination,
        IReadOnlySet<string> fontNamesToUnembed,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(fontNamesToUnembed);

        var input = Path.GetFullPath(source);
        var output = Path.GetFullPath(destination);
        long bytesBefore = new FileInfo(input).Length;

        if (fontNamesToUnembed.Count == 0)
        {
            File.Copy(input, output, overwrite: true);
            return new FontUnembedReport(0, bytesBefore, new FileInfo(output).Length);
        }

        var rawBytes = File.ReadAllBytes(input);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(rawBytes);
        var inspected = InspectFonts(input, token);
        var targetDescriptors = new HashSet<int>();
        foreach (var font in inspected)
        {
            if (!font.IsEmbedded || font.DescriptorObjectNumber <= 0)
                continue;
            if (MatchesSelection(font.FontName, fontNamesToUnembed))
                targetDescriptors.Add(font.DescriptorObjectNumber);
        }

        if (targetDescriptors.Count == 0)
        {
            File.Copy(input, output, overwrite: true);
            return new FontUnembedReport(0, bytesBefore, new FileInfo(output).Length);
        }

        var updates = new List<(int ObjNum, byte[] BodyBytes)>(targetDescriptors.Count);
        foreach (int descObjNum in targetDescriptors)
        {
            token.ThrowIfCancellationRequested();
            var descDict = reader.DictionaryOf(descObjNum);
            if (string.IsNullOrEmpty(descDict))
                continue;
            var updated = descDict;
            foreach (var key in FontFileKeys)
                updated = PdfDictionaryText.RemoveEntry(updated, key);
            if (!string.Equals(updated, descDict, StringComparison.Ordinal))
            {
                int gen = reader.GenerationOf(descObjNum);
                updates.Add((descObjNum, Encoding.Latin1.GetBytes($"{descObjNum} {gen} obj\n{updated}\nendobj\n")));
            }
        }

        if (updates.Count == 0)
        {
            File.Copy(input, output, overwrite: true);
            return new FontUnembedReport(0, bytesBefore, new FileInfo(output).Length);
        }

        var staged = Path.Combine(Path.GetDirectoryName(output)!, $".pdfstudio-unembed-{Guid.NewGuid():N}.pdf");
        try
        {
            PdfAEngine.AppendIncrementalObjects(rawBytes, staged, updates, reader.HighestIndexedObject, reader.RootObjectNumber(), reader);
            var qpdf = new QpdfTool();
            var compacted = qpdf.Run([staged, output], token);
            if (!compacted.Success)
                throw new IOException(string.IsNullOrWhiteSpace(compacted.StandardError)
                    ? "Falha ao compactar o PDF após remover incorporação de fontes."
                    : compacted.StandardError);
            long bytesAfter = new FileInfo(output).Length;
            return new FontUnembedReport(updates.Count, bytesBefore, bytesAfter);
        }
        finally
        {
            if (File.Exists(staged))
                File.Delete(staged);
        }
    }

    private static EmbeddedFontInfo? BuildFontInfo(
        PdfTextObjectReader reader,
        int fontObjNum,
        string fontDict,
        string descriptorHostDict,
        HashSet<int> seenDescriptors)
    {
        var baseFont = ReadNameEntry(fontDict, "BaseFont") ?? ReadNameEntry(descriptorHostDict, "BaseFont") ?? $"Font-{fontObjNum}";
        var subtype = ReadNameEntry(fontDict, "Subtype") ?? "Font";
        bool isSubset = baseFont.Length > 7 && baseFont[6] == '+' && baseFont[..6].All(char.IsAsciiLetterUpper);

        int descriptorObjNum = ReadReferenceEntry(descriptorHostDict, "FontDescriptor");
        if (descriptorObjNum > 0 && !seenDescriptors.Add(descriptorObjNum))
            return null;

        int fontFileObjNum = 0;
        long embeddedBytes = 0;
        string? embeddedKey = null;
        if (descriptorObjNum > 0 && reader.DictionaryOf(descriptorObjNum) is { } descDict)
        {
            foreach (var key in FontFileKeys)
            {
                int refObj = ReadReferenceEntry(descDict, key);
                if (refObj > 0)
                {
                    fontFileObjNum = refObj;
                    embeddedKey = key;
                    if (reader.DictionaryOf(refObj) is { } streamDict)
                        embeddedBytes = ReadIntEntry(streamDict, "Length") ?? 0;
                    break;
                }
            }
        }

        return new EmbeddedFontInfo(
            fontObjNum,
            descriptorObjNum,
            fontFileObjNum,
            baseFont,
            subtype,
            isSubset,
            IsEmbedded: fontFileObjNum > 0,
            EmbeddedBytes: embeddedBytes,
            EmbeddedKey: embeddedKey);
    }

    private static bool MatchesSelection(string fontName, IReadOnlySet<string> selection)
    {
        if (selection.Contains(fontName))
            return true;
        int plus = fontName.IndexOf('+');
        return plus > 0 && selection.Contains(fontName[(plus + 1)..]);
    }

    private static string? ReadNameEntry(string dict, string key)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0)
            return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length || dict[i] != '/')
            return null;
        int start = i + 1;
        int end = start;
        while (end < dict.Length && !char.IsWhiteSpace(dict[end]) && dict[end] is not ('(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%'))
            end++;
        return end > start ? dict[start..end] : null;
    }

    private static int ReadReferenceEntry(string dict, string key)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0)
            return 0;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        var (objNum, _) = PdfDictionaryText.ReadReference(dict, i);
        return objNum;
    }

    private static int ReadFirstArrayReference(string dict, string key)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0)
            return 0;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length || dict[i] != '[')
            return 0;
        int elem = PdfDictionaryText.SkipWhitespace(dict, i + 1);
        var (objNum, _) = PdfDictionaryText.ReadReference(dict, elem);
        return objNum;
    }

    private static long? ReadIntEntry(string dict, string key)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0)
            return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        int start = i;
        while (i < dict.Length && char.IsAsciiDigit(dict[i]))
            i++;
        return i > start && long.TryParse(dict.AsSpan(start, i - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;
    }
}
