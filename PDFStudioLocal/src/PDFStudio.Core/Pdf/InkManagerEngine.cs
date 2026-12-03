using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Pdf;

public sealed record InkEntry(
    string Name,
    bool IsSpot,
    bool ConvertToProcess = false,
    string? AliasTo = null)
{
    public string KindLabel => IsSpot ? "Especial (Spot)" : "Escala (CMYK)";
}

public sealed record InkManagerOptions(
    bool ConvertAllSpotsToProcess,
    IReadOnlyDictionary<string, string>? Aliases = null,
    IReadOnlySet<string>? ConvertedSpotInks = null);

public static class InkManagerEngine
{
    private static readonly string[] ProcessInks = ["Cyan", "Magenta", "Yellow", "Black"];

    public static IReadOnlyList<InkEntry> ReadInks(string path, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();

        var spotNames = new HashSet<string>(StringComparer.Ordinal);
        var bytes = File.ReadAllBytes(path);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(bytes);
        for (int objNum = 1; objNum <= reader.HighestIndexedObject; objNum++)
        {
            token.ThrowIfCancellationRequested();
            var body = reader.ObjectBodyOf(objNum);
            if (string.IsNullOrEmpty(body))
                continue;
            CollectColorSpaceSpots(body, spotNames);
        }

        var entries = new List<InkEntry>(ProcessInks.Length + spotNames.Count);
        foreach (var process in ProcessInks)
            entries.Add(new InkEntry(process, IsSpot: false));
        foreach (var spot in spotNames.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            entries.Add(new InkEntry(spot, IsSpot: true));
        return entries;
    }

    public static async Task ApplyAsync(
        string source,
        string destination,
        InkManagerOptions options,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(options);

        var input = Path.GetFullPath(source);
        var output = Path.GetFullPath(destination);
        var aliases = options.Aliases is { Count: > 0 }
            ? options.Aliases.Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)
                    && !string.Equals(kv.Key, kv.Value, StringComparison.Ordinal))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        var stage = new DirectoryInfo(Path.GetDirectoryName(output)!)
            .CreateSubdirectory(".pdfstudio-inks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var current = input;
            if (aliases.Count > 0)
            {
                var aliasedPath = Path.Combine(stage.FullName, "aliased.pdf");
                ApplySpotAliases(current, aliasedPath, aliases, token);
                current = aliasedPath;
            }

            var remainingSpots = ReadInks(current, token).Where(i => i.IsSpot).Select(i => i.Name).ToArray();
            var convertedSet = options.ConvertedSpotInks ?? new HashSet<string>(StringComparer.Ordinal);
            var spotsToConvert = options.ConvertAllSpotsToProcess
                ? new HashSet<string>(remainingSpots, StringComparer.Ordinal)
                : remainingSpots.Where(convertedSet.Contains).ToHashSet(StringComparer.Ordinal);

            if (spotsToConvert.Count > 0)
            {
                var convertedPath = Path.Combine(stage.FullName, "converted.pdf");
                await Task.Run(() => ConvertSpotsToProcess(current, convertedPath, spotsToConvert, token), token)
                    .ConfigureAwait(false);
                current = convertedPath;
            }

            token.ThrowIfCancellationRequested();
            if (string.Equals(current, input, StringComparison.OrdinalIgnoreCase))
                File.Copy(input, output, overwrite: true);
            else
                File.Move(current, output, overwrite: true);
        }
        finally
        {
            if (Directory.Exists(stage.FullName))
                Directory.Delete(stage.FullName, true);
        }
    }

    private sealed record SpotDefinition(string SpotName, string AlternateSpace, double[] C0, double[] C1, double Exponent);

    private static void ConvertSpotsToProcess(
        string source,
        string destination,
        HashSet<string> spotsToConvert,
        CancellationToken token)
    {
        var qpdf = new QpdfTool();
        var dir = Path.GetDirectoryName(destination)!;
        var unpacked = Path.Combine(dir, $".pdfstudio-unpacked-{Guid.NewGuid():N}.pdf");
        var patched = Path.Combine(dir, $".pdfstudio-patched-{Guid.NewGuid():N}.pdf");
        try
        {
            var unpack = qpdf.Run(["--stream-data=uncompress", "--object-streams=disable", source, unpacked], token);
            if (!unpack.Success)
                throw new IOException(string.IsNullOrWhiteSpace(unpack.StandardError) ? "Falha ao abrir fluxos do PDF." : unpack.StandardError);

            var rawBytes = File.ReadAllBytes(unpacked);
            var text = Encoding.Latin1.GetString(rawBytes);
            using var reader = PdfTextObjectReader.OpenSignatureSnapshot(rawBytes);

            var spotObjects = new Dictionary<int, SpotDefinition>();
            for (int objNum = 1; objNum <= reader.HighestIndexedObject; objNum++)
            {
                var body = reader.ObjectBodyOf(objNum);
                if (!string.IsNullOrEmpty(body) && body.TrimStart().StartsWith("[", StringComparison.Ordinal)
                    && TryParseSeparationArray(body.Trim(), reader, out var spotDef) && spotsToConvert.Contains(spotDef.SpotName))
                {
                    spotObjects[objNum] = spotDef;
                }
            }

            var updates = new List<(int ObjNum, byte[] BodyBytes)>();
            for (int objNum = 1; objNum <= reader.HighestIndexedObject; objNum++)
            {
                token.ThrowIfCancellationRequested();
                var dict = reader.DictionaryOf(objNum);
                if (string.IsNullOrEmpty(dict))
                    continue;

                var resources = ReadResourcesDict(dict, reader);
                if (string.IsNullOrEmpty(resources))
                    continue;

                var colorSpaceDict = ReadSubDictionary(resources, "ColorSpace", reader, out int csHostObjNum);
                if (string.IsNullOrEmpty(colorSpaceDict))
                    continue;

                var keyToSpot = CollectConvertedColorSpaceKeys(colorSpaceDict, reader, spotObjects, spotsToConvert);
                if (keyToSpot.Count == 0)
                    continue;

                foreach (int contentObj in EnumerateContentStreams(dict, reader))
                {
                    var streamText = ReadStreamObjectText(text, contentObj);
                    if (streamText is null)
                        continue;

                    var (streamDict, payload) = streamText.Value;
                    var rewrittenPayload = RewriteContentStreamSpots(payload, keyToSpot);
                    if (!string.Equals(rewrittenPayload, payload, StringComparison.Ordinal))
                    {
                        var payloadBytes = Encoding.Latin1.GetBytes(rewrittenPayload);
                        var updatedStreamDict = PdfAEngine.SetEntry(
                            PdfDictionaryText.RemoveEntry(PdfDictionaryText.RemoveEntry(streamDict, "Filter"), "DecodeParms"),
                            "Length",
                            payloadBytes.Length.ToString(CultureInfo.InvariantCulture));
                        int gen = reader.GenerationOf(contentObj);
                        var head = Encoding.Latin1.GetBytes($"{contentObj} {gen} obj\n{updatedStreamDict}\nstream\n");
                        var foot = Encoding.Latin1.GetBytes("\nendstream\nendobj\n");
                        var combined = new byte[head.Length + payloadBytes.Length + foot.Length];
                        Array.Copy(head, 0, combined, 0, head.Length);
                        Array.Copy(payloadBytes, 0, combined, head.Length, payloadBytes.Length);
                        Array.Copy(foot, 0, combined, head.Length + payloadBytes.Length, foot.Length);
                        updates.Add((contentObj, combined));
                    }
                }

                // Remove converted spot color space keys from their ColorSpace dictionary
                var updatedCs = colorSpaceDict;
                foreach (var key in keyToSpot.Keys)
                    updatedCs = PdfDictionaryText.RemoveEntry(updatedCs, key);

                if (csHostObjNum > 0)
                {
                    updates.Add((csHostObjNum, Encoding.Latin1.GetBytes($"{csHostObjNum} {reader.GenerationOf(csHostObjNum)} obj\n{updatedCs}\nendobj\n")));
                }
                else
                {
                    var updatedResources = PdfAEngine.SetEntry(resources, "ColorSpace", updatedCs);
                    int resObjNum = ReadRef(dict, "Resources");
                    if (resObjNum > 0)
                    {
                        updates.Add((resObjNum, Encoding.Latin1.GetBytes($"{resObjNum} {reader.GenerationOf(resObjNum)} obj\n{updatedResources}\nendobj\n")));
                    }
                    else
                    {
                        var updatedOwner = PdfAEngine.SetEntry(dict, "Resources", updatedResources);
                        updates.Add((objNum, Encoding.Latin1.GetBytes($"{objNum} {reader.GenerationOf(objNum)} obj\n{updatedOwner}\nendobj\n")));
                    }
                }
            }

            if (updates.Count == 0)
            {
                File.Copy(source, destination, overwrite: true);
                return;
            }

            PdfAEngine.AppendIncrementalObjects(rawBytes, patched, updates, reader.HighestIndexedObject, reader.RootObjectNumber(), reader);
            var repack = qpdf.Run(["--stream-data=compress", patched, destination], token);
            if (!repack.Success)
                throw new IOException(string.IsNullOrWhiteSpace(repack.StandardError) ? "Falha ao gravar PDF com tintas convertidas." : repack.StandardError);
        }
        finally
        {
            if (File.Exists(unpacked)) File.Delete(unpacked);
            if (File.Exists(patched)) File.Delete(patched);
        }
    }

    private static string? ReadResourcesDict(string ownerDict, PdfTextObjectReader reader)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(ownerDict, "Resources");
        if (keyEnd < 0) return null;
        int at = PdfDictionaryText.SkipWhitespace(ownerDict, keyEnd);
        if (ownerDict.AsSpan(at).StartsWith("<<", StringComparison.Ordinal))
            return PdfDictionaryText.ReadBalancedDictionary(ownerDict, at);
        var (objNum, _) = PdfDictionaryText.ReadReference(ownerDict, at);
        return objNum > 0 ? reader.DictionaryOf(objNum) : null;
    }

    private static int ReadRef(string dict, string key)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0) return 0;
        var (objNum, _) = PdfDictionaryText.ReadReference(dict, PdfDictionaryText.SkipWhitespace(dict, keyEnd));
        return objNum;
    }

    private static string? ReadSubDictionary(string parentDict, string key, PdfTextObjectReader reader, out int indirectObjNum)
    {
        indirectObjNum = 0;
        var keyEnd = PdfDictionaryText.FindTopLevelKey(parentDict, key);
        if (keyEnd < 0) return null;
        int at = PdfDictionaryText.SkipWhitespace(parentDict, keyEnd);
        if (parentDict.AsSpan(at).StartsWith("<<", StringComparison.Ordinal))
            return PdfDictionaryText.ReadBalancedDictionary(parentDict, at);
        var (objNum, _) = PdfDictionaryText.ReadReference(parentDict, at);
        if (objNum <= 0) return null;
        indirectObjNum = objNum;
        return reader.DictionaryOf(objNum);
    }

    private static Dictionary<string, SpotDefinition> CollectConvertedColorSpaceKeys(
        string colorSpaceDict,
        PdfTextObjectReader reader,
        Dictionary<int, SpotDefinition> spotObjects,
        HashSet<string> spotsToConvert)
    {
        var result = new Dictionary<string, SpotDefinition>(StringComparer.Ordinal);
        int i = 0;
        int depth = 0;
        while (i < colorSpaceDict.Length)
        {
            char c = colorSpaceDict[i];
            if (c == '<' && i + 1 < colorSpaceDict.Length && colorSpaceDict[i + 1] == '<') { depth++; i += 2; continue; }
            if (c == '>' && i + 1 < colorSpaceDict.Length && colorSpaceDict[i + 1] == '>') { depth--; i += 2; continue; }
            if (c == '/' && depth == 1)
            {
                if (!TryReadPdfName(colorSpaceDict, ref i, out var csKey))
                {
                    i++;
                    continue;
                }
                int valStart = PdfDictionaryText.SkipWhitespace(colorSpaceDict, i);
                int valEnd = PdfDictionaryText.SkipValue(colorSpaceDict, valStart);
                var valSlice = colorSpaceDict[valStart..valEnd].Trim();
                if (valSlice.StartsWith("[", StringComparison.Ordinal))
                {
                    if (TryParseSeparationArray(valSlice, reader, out var def) && spotsToConvert.Contains(def.SpotName))
                        result[csKey] = def;
                }
                else
                {
                    var (refObj, _) = PdfDictionaryText.ReadReference(colorSpaceDict, valStart);
                    if (refObj > 0 && spotObjects.TryGetValue(refObj, out var def))
                        result[csKey] = def;
                }
                i = valEnd;
                continue;
            }
            i++;
        }
        return result;
    }

    private static bool TryParseSeparationArray(string arrayText, PdfTextObjectReader reader, out SpotDefinition def)
    {
        def = null!;
        if (!arrayText.StartsWith("[", StringComparison.Ordinal))
            return false;

        int i = PdfDictionaryText.SkipWhitespace(arrayText, 1);
        if (!TryReadPdfName(arrayText, ref i, out var kind) || !string.Equals(kind, "Separation", StringComparison.Ordinal))
            return false;

        i = PdfDictionaryText.SkipWhitespace(arrayText, i);
        if (!TryReadPdfName(arrayText, ref i, out var spotName) || IsSpecialSeparationName(spotName))
            return false;

        i = PdfDictionaryText.SkipWhitespace(arrayText, i);
        if (!TryReadPdfName(arrayText, ref i, out var altSpace))
            return false;

        i = PdfDictionaryText.SkipWhitespace(arrayText, i);
        string? fnDict = null;
        if (arrayText.AsSpan(i).StartsWith("<<", StringComparison.Ordinal))
            fnDict = PdfDictionaryText.ReadBalancedDictionary(arrayText, i);
        else
        {
            var (fnObj, _) = PdfDictionaryText.ReadReference(arrayText, i);
            if (fnObj > 0) fnDict = reader.DictionaryOf(fnObj);
        }

        double[] c0 = altSpace == "DeviceCMYK" ? [0, 0, 0, 0] : altSpace == "DeviceGray" ? [1] : [1, 1, 1];
        double[] c1 = altSpace == "DeviceCMYK" ? [0, 0, 0, 1] : altSpace == "DeviceGray" ? [0] : [0, 0, 0];
        double exponent = 1.0;

        if (!string.IsNullOrEmpty(fnDict))
        {
            if (TryReadNumberArray(fnDict, "C0", out var readC0)) c0 = readC0;
            if (TryReadNumberArray(fnDict, "C1", out var readC1)) c1 = readC1;
            if (TryReadNumber(fnDict, "N", out var nVal) && nVal > 0) exponent = nVal;
        }

        def = new SpotDefinition(spotName, altSpace, c0, c1, exponent);
        return true;
    }

    private static bool TryReadNumberArray(string dict, string key, out double[] values)
    {
        values = [];
        int end = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (end < 0) return false;
        int start = PdfDictionaryText.SkipWhitespace(dict, end);
        if (start >= dict.Length || dict[start] != '[') return false;
        int close = dict.IndexOf(']', start);
        if (close < 0) return false;
        var parts = dict[(start + 1)..close].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<double>(parts.Length);
        foreach (var p in parts)
        {
            if (double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                list.Add(d);
        }
        if (list.Count == 0) return false;
        values = [.. list];
        return true;
    }

    private static bool TryReadNumber(string dict, string key, out double value)
    {
        value = 0;
        int end = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (end < 0) return false;
        int start = PdfDictionaryText.SkipWhitespace(dict, end);
        int stop = start;
        while (stop < dict.Length && !char.IsWhiteSpace(dict[stop]) && dict[stop] is not ('/' or '>' or ']'))
            stop++;
        return stop > start && double.TryParse(dict.AsSpan(start, stop - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static IEnumerable<int> EnumerateContentStreams(string pageDict, PdfTextObjectReader reader)
    {
        int end = PdfDictionaryText.FindTopLevelKey(pageDict, "Contents");
        if (end < 0) yield break;
        int i = PdfDictionaryText.SkipWhitespace(pageDict, end);
        if (i < pageDict.Length && pageDict[i] == '[')
        {
            int close = pageDict.IndexOf(']', i);
            var slice = close > i ? pageDict[(i + 1)..close] : "";
            foreach (Match m in Regex.Matches(slice, @"(\d+)\s+\d+\s+R"))
                yield return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            yield break;
        }
        var (objNum, _) = PdfDictionaryText.ReadReference(pageDict, i);
        if (objNum > 0) yield return objNum;
    }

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
        if (payloadEnd > payloadStart && fullPdfText[payloadEnd - 1] == '\n') payloadEnd--;
        if (payloadEnd > payloadStart && fullPdfText[payloadEnd - 1] == '\r') payloadEnd--;

        return (dict, fullPdfText[payloadStart..payloadEnd]);
    }

    private static string RewriteContentStreamSpots(string payload, Dictionary<string, SpotDefinition> spots)
    {
        SpotDefinition? activeFill = null;
        SpotDefinition? activeStroke = null;
        var sb = new StringBuilder(payload.Length + 64);
        var prevTokens = new List<string>(4);
        int i = 0;
        int copied = 0;

        while (i < payload.Length)
        {
            while (i < payload.Length && char.IsWhiteSpace(payload[i])) i++;
            if (i >= payload.Length) break;

            int tokStart = i;
            string? tokenStr = ReadContentToken(payload, ref i);
            if (tokenStr is null) break;

            if (tokenStr is "cs" or "CS" && prevTokens.Count >= 1)
            {
                bool fill = tokenStr == "cs";
                string csToken = prevTokens[^1];
                string csName = csToken.TrimStart('/');
                if (spots.TryGetValue(csName, out var spotDef))
                {
                    if (fill) activeFill = spotDef;
                    else activeStroke = spotDef;
                    // Replace `/SpotKey cs` with `/DeviceCMYK cs`
                    int replaceStart = payload.LastIndexOf(csToken, tokStart, StringComparison.Ordinal);
                    if (replaceStart >= copied)
                    {
                        sb.Append(payload, copied, replaceStart - copied);
                        sb.Append("/DeviceCMYK ").Append(tokenStr);
                        copied = i;
                    }
                }
                else
                {
                    if (fill) activeFill = null;
                    else activeStroke = null;
                }
                prevTokens.Clear();
                continue;
            }

            if (tokenStr is "scn" or "sc" or "SCN" or "SC")
            {
                bool fill = tokenStr is "scn" or "sc";
                var activeSpot = fill ? activeFill : activeStroke;
                if (activeSpot is not null && prevTokens.Count >= 1
                    && double.TryParse(prevTokens[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double tint))
                {
                    var (c, m, y, k) = EvaluateCmyk(activeSpot, Math.Clamp(tint, 0.0, 1.0));
                    int replaceStart = payload.LastIndexOf(prevTokens[^1], tokStart, StringComparison.Ordinal);
                    if (replaceStart >= copied)
                    {
                        sb.Append(payload, copied, replaceStart - copied);
                        sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0.####} {1:0.####} {2:0.####} {3:0.####} {4}", c, m, y, k, tokenStr);
                        copied = i;
                    }
                }
                prevTokens.Clear();
                continue;
            }

            if (char.IsAsciiLetter(tokenStr[0]) && tokenStr[0] != 'R')
            {
                prevTokens.Clear();
                continue;
            }

            prevTokens.Add(tokenStr);
            if (prevTokens.Count > 6) prevTokens.RemoveAt(0);
        }

        if (copied == 0) return payload;
        sb.Append(payload, copied, payload.Length - copied);
        return sb.ToString();
    }

    private static (double C, double M, double Y, double K) EvaluateCmyk(SpotDefinition spot, double tint)
    {
        double pow = Math.Pow(tint, spot.Exponent);
        double[] val = new double[Math.Min(spot.C0.Length, spot.C1.Length)];
        for (int idx = 0; idx < val.Length; idx++)
            val[idx] = Math.Clamp(spot.C0[idx] + pow * (spot.C1[idx] - spot.C0[idx]), 0.0, 1.0);

        if (spot.AlternateSpace == "DeviceCMYK" && val.Length >= 4)
            return (val[0], val[1], val[2], val[3]);
        if (spot.AlternateSpace == "DeviceGray" && val.Length >= 1)
            return (0, 0, 0, 1.0 - val[0]);
        if (spot.AlternateSpace == "DeviceRGB" && val.Length >= 3)
        {
            double r = val[0], g = val[1], b = val[2];
            double k = 1.0 - Math.Max(r, Math.Max(g, b));
            if (k >= 0.9999) return (0, 0, 0, 1);
            return ((1.0 - r - k) / (1.0 - k), (1.0 - g - k) / (1.0 - k), (1.0 - b - k) / (1.0 - k), k);
        }
        return (0, 0, 0, tint);
    }

    private static string? ReadContentToken(string text, ref int i)
    {
        if (i >= text.Length) return null;
        if (text[i] == '%')
        {
            while (i < text.Length && text[i] is not ('\r' or '\n')) i++;
            return "%comment";
        }
        if (text[i] == '(')
        {
            int start = i;
            i = PdfDictionaryText.SkipValue(text, i);
            return text[start..i];
        }
        if (text[i] == '<')
        {
            int start = i;
            i = PdfDictionaryText.SkipValue(text, i);
            return text[start..i];
        }
        if (text[i] == '[' || text[i] == ']')
        {
            char bracket = text[i++];
            return bracket.ToString();
        }
        if (text[i] == '/')
        {
            int start = i++;
            while (i < text.Length && !IsNameDelimiter(text[i])) i++;
            return text[start..i];
        }
        int s = i;
        while (i < text.Length && !char.IsWhiteSpace(text[i]) && !IsNameDelimiter(text[i])) i++;
        if (i == s) i++;
        return text[s..i];
    }

    private static void ApplySpotAliases(
        string source,
        string destination,
        IReadOnlyDictionary<string, string> aliases,
        CancellationToken token)
    {
        var bytes = File.ReadAllBytes(source);
        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(bytes);
        var updates = new List<(int ObjNum, byte[] BodyBytes)>();

        for (int objNum = 1; objNum <= reader.HighestIndexedObject; objNum++)
        {
            token.ThrowIfCancellationRequested();
            var body = reader.ObjectBodyOf(objNum);
            if (string.IsNullOrEmpty(body) || !ContainsColorSpaceKeyword(body))
                continue;

            var rewritten = RewriteColorSpaceSpotNames(body, aliases);
            if (!string.Equals(rewritten, body, StringComparison.Ordinal))
            {
                int gen = reader.GenerationOf(objNum);
                updates.Add((objNum, Encoding.Latin1.GetBytes($"{objNum} {gen} obj\n{rewritten}\nendobj\n")));
            }
        }

        if (updates.Count == 0)
        {
            File.Copy(source, destination, overwrite: true);
            return;
        }

        PdfAEngine.AppendIncrementalObjects(bytes, destination, updates, reader.HighestIndexedObject, reader.RootObjectNumber(), reader);
    }

    private static bool ContainsColorSpaceKeyword(string body) =>
        body.Contains("/Separation", StringComparison.Ordinal) || body.Contains("/DeviceN", StringComparison.Ordinal);

    private static void CollectColorSpaceSpots(string text, HashSet<string> spotNames)
    {
        if (!ContainsColorSpaceKeyword(text))
            return;

        int i = 0;
        while (i < text.Length)
        {
            if (TryMatchColorSpaceKeyword(text, ref i, out bool isDeviceN))
            {
                i = PdfDictionaryText.SkipWhitespace(text, i);
                if (isDeviceN)
                {
                    if (i < text.Length && text[i] == '[')
                    {
                        i++;
                        while (i < text.Length)
                        {
                            i = PdfDictionaryText.SkipWhitespace(text, i);
                            if (i >= text.Length || text[i] == ']')
                            {
                                if (i < text.Length) i++;
                                break;
                            }
                            if (TryReadPdfName(text, ref i, out var colorant))
                            {
                                if (!IsSpecialSeparationName(colorant))
                                    spotNames.Add(colorant);
                            }
                            else
                            {
                                i++;
                            }
                        }
                    }
                }
                else
                {
                    if (TryReadPdfName(text, ref i, out var spot) && !IsSpecialSeparationName(spot))
                        spotNames.Add(spot);
                }
                continue;
            }

            if (text[i] == '(')
            {
                i = PdfDictionaryText.SkipValue(text, i);
                continue;
            }
            i++;
        }
    }

    private static string RewriteColorSpaceSpotNames(string text, IReadOnlyDictionary<string, string> aliases)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        int copiedUntil = 0;

        while (i < text.Length)
        {
            int tokenStart = i;
            if (TryMatchColorSpaceKeyword(text, ref i, out bool isDeviceN))
            {
                i = PdfDictionaryText.SkipWhitespace(text, i);
                if (isDeviceN)
                {
                    if (i < text.Length && text[i] == '[')
                    {
                        i++;
                        while (i < text.Length)
                        {
                            i = PdfDictionaryText.SkipWhitespace(text, i);
                            if (i >= text.Length || text[i] == ']')
                            {
                                if (i < text.Length) i++;
                                break;
                            }
                            int nameStart = i;
                            if (TryReadPdfName(text, ref i, out var colorant) && aliases.TryGetValue(colorant, out var mapped))
                            {
                                sb.Append(text, copiedUntil, nameStart - copiedUntil);
                                sb.Append(EncodePdfName(mapped));
                                copiedUntil = i;
                            }
                            else if (i == nameStart)
                            {
                                i++;
                            }
                        }
                    }
                }
                else
                {
                    int nameStart = i;
                    if (TryReadPdfName(text, ref i, out var spot) && aliases.TryGetValue(spot, out var mapped))
                    {
                        sb.Append(text, copiedUntil, nameStart - copiedUntil);
                        sb.Append(EncodePdfName(mapped));
                        copiedUntil = i;
                    }
                }
                continue;
            }

            if (text[tokenStart] == '(')
            {
                i = PdfDictionaryText.SkipValue(text, tokenStart);
                continue;
            }
            i = tokenStart + 1;
        }

        if (copiedUntil == 0)
            return text;

        sb.Append(text, copiedUntil, text.Length - copiedUntil);
        return sb.ToString();
    }

    private static bool TryMatchColorSpaceKeyword(string text, ref int index, out bool isDeviceN)
    {
        isDeviceN = false;
        if (index >= text.Length || text[index] != '/')
            return false;

        int end = index + 1;
        while (end < text.Length && !IsNameDelimiter(text[end]))
            end++;

        var name = text.AsSpan(index + 1, end - (index + 1));
        if (name.Equals("Separation", StringComparison.Ordinal))
        {
            index = end;
            return true;
        }
        if (name.Equals("DeviceN", StringComparison.Ordinal))
        {
            isDeviceN = true;
            index = end;
            return true;
        }
        return false;
    }

    private static bool TryReadPdfName(string text, ref int index, out string decoded)
    {
        decoded = string.Empty;
        if (index >= text.Length || text[index] != '/')
            return false;

        int start = index + 1;
        int end = start;
        while (end < text.Length && !IsNameDelimiter(text[end]))
            end++;

        decoded = DecodePdfName(text.AsSpan(start, end - start));
        index = end;
        return decoded.Length > 0;
    }

    private static string DecodePdfName(ReadOnlySpan<char> raw)
    {
        if (!raw.Contains('#'))
            return raw.ToString();

        var bytes = new List<byte>(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '#' && i + 2 < raw.Length &&
                byte.TryParse(raw.Slice(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
            {
                bytes.Add(value);
                i += 2;
            }
            else
            {
                bytes.Add((byte)raw[i]);
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string EncodePdfName(string name)
    {
        var utf8 = Encoding.UTF8.GetBytes(name);
        var sb = new StringBuilder(utf8.Length + 4);
        sb.Append('/');
        foreach (byte b in utf8)
        {
            char c = (char)b;
            if (b is <= 32 or >= 127 or (byte)'#' || IsNameDelimiter(c))
                sb.Append('#').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsSpecialSeparationName(string name) =>
        name is "All" or "None" or "Cyan" or "Magenta" or "Yellow" or "Black";

    private static bool IsNameDelimiter(char c) =>
        char.IsWhiteSpace(c) || c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';
}
