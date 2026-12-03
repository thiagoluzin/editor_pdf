using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;

namespace PDFStudio.Core.Compliance;

public sealed record ArlingtonFinding(
    string RuleId,
    string ObjectPath,
    string Severity,
    string Message);

public sealed record ArlingtonValidationReport(
    string PdfVersion,
    int CheckedObjects,
    IReadOnlyList<ArlingtonFinding> Findings)
{
    public bool IsValid => Findings.All(f => !string.Equals(f.Severity, "Error", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Validador estrutural baseado nas restrições do modelo Arlington PDF (ISO 32000-1 / 2.0):
/// cabeçalho, Catalog, Pages/Count/Kids, páginas (MediaBox, Rotate, Tabs), Anotações e Fontes.
/// </summary>
public static class ArlingtonPdfValidator
{
    private static readonly HashSet<string> ValidPageTabs = new(["R", "C", "S", "A", "W"], StringComparer.Ordinal);

    public static ArlingtonValidationReport Validate(string pdfPath, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        token.ThrowIfCancellationRequested();

        var findings = new List<ArlingtonFinding>();
        var rawBytes = File.ReadAllBytes(pdfPath);
        string head = Encoding.ASCII.GetString(rawBytes, 0, Math.Min(32, rawBytes.Length));
        var verMatch = Regex.Match(head, @"^%PDF-(\d\.\d)");
        string version = verMatch.Success ? verMatch.Groups[1].Value : "Desconhecida";
        if (!verMatch.Success)
        {
            findings.Add(new ArlingtonFinding("ARL-HDR-001", "Header", "Error", "Cabeçalho %PDF-x.y ausente ou inválido."));
        }

        using var reader = PdfTextObjectReader.OpenSignatureSnapshot(rawBytes);
        int checkedObjects = 0;

        int rootObj = reader.RootObjectNumber();
        var catalog = rootObj > 0 ? reader.DictionaryOf(rootObj) : null;
        if (catalog is null)
        {
            findings.Add(new ArlingtonFinding("ARL-TRL-001", "Trailer/Root", "Error", "Catálogo (/Root) ausente ou inacessível."));
            return new ArlingtonValidationReport(version, checkedObjects, findings);
        }

        checkedObjects++;
        var catType = ReadName(catalog, "Type");
        if (!string.Equals(catType, "Catalog", StringComparison.Ordinal))
            findings.Add(new ArlingtonFinding("ARL-CAT-001", $"Catalog ({rootObj} 0 R)/Type", "Error", $"Esperado /Type /Catalog, encontrado '{catType ?? "(ausente)"}'."));

        int pagesObjNum = ReadReference(catalog, "Pages");
        if (pagesObjNum <= 0)
        {
            findings.Add(new ArlingtonFinding("ARL-CAT-002", $"Catalog ({rootObj} 0 R)/Pages", "Error", "Entrada obrigatória /Pages ausente ou inválida no catálogo."));
        }
        else
        {
            int actualPages = 0;
            int? declaredRootCount = null;
            var visited = new HashSet<int>();
            ValidatePagesNode(reader, pagesObjNum, inheritedMediaBox: null, visited, ref checkedObjects, ref actualPages, ref declaredRootCount, findings, token);
            if (declaredRootCount.HasValue && declaredRootCount.Value != actualPages)
                findings.Add(new ArlingtonFinding("ARL-PGS-002", $"Pages ({pagesObjNum} 0 R)/Count", "Error", $"/Count declara {declaredRootCount.Value} página(s), mas a árvore contém {actualPages}."));
        }

        // Font checks across indirect objects
        for (int objNum = 1; objNum <= reader.HighestIndexedObject; objNum++)
        {
            token.ThrowIfCancellationRequested();
            var dict = reader.DictionaryOf(objNum);
            if (dict is null || !string.Equals(ReadName(dict, "Type"), "Font", StringComparison.Ordinal))
                continue;

            checkedObjects++;
            string? subtype = ReadName(dict, "Subtype");
            if (string.IsNullOrEmpty(subtype))
            {
                findings.Add(new ArlingtonFinding("ARL-FNT-001", $"Font ({objNum} 0 R)/Subtype", "Error", "Dicionário de fonte sem /Subtype obrigatório."));
                continue;
            }
            if (subtype != "Type3" && string.IsNullOrEmpty(ReadName(dict, "BaseFont")))
                findings.Add(new ArlingtonFinding("ARL-FNT-002", $"Font ({objNum} 0 R)/BaseFont", "Error", $"Fonte /{subtype} sem entrada obrigatória /BaseFont."));
            if (subtype == "Type0" && PdfDictionaryText.FindTopLevelKey(dict, "DescendantFonts") < 0)
                findings.Add(new ArlingtonFinding("ARL-FNT-003", $"Font ({objNum} 0 R)/DescendantFonts", "Error", "Fonte composta Type0 sem array obrigatório /DescendantFonts."));
        }

        return new ArlingtonValidationReport(version, checkedObjects, findings);
    }

    private static void ValidatePagesNode(
        PdfTextObjectReader reader,
        int objNum,
        bool? inheritedMediaBox,
        HashSet<int> visited,
        ref int checkedObjects,
        ref int actualPages,
        ref int? declaredRootCount,
        List<ArlingtonFinding> findings,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!visited.Add(objNum))
        {
            findings.Add(new ArlingtonFinding("ARL-PGS-003", $"Node ({objNum} 0 R)", "Error", "Ciclo detectado na árvore de páginas (/Pages)."));
            return;
        }

        var dict = reader.DictionaryOf(objNum);
        if (dict is null)
        {
            findings.Add(new ArlingtonFinding("ARL-PGS-001", $"Node ({objNum} 0 R)", "Error", "Nó da árvore de páginas ausente."));
            return;
        }

        checkedObjects++;
        string? type = ReadName(dict, "Type");
        bool hasMediaBox = HasValidFourNumberArray(reader, dict, "MediaBox", out string? mediaErr);
        if (mediaErr is not null)
            findings.Add(new ArlingtonFinding("ARL-PGE-003", $"PageNode ({objNum} 0 R)/MediaBox", "Error", mediaErr));

        bool effectiveMediaBox = hasMediaBox || (inheritedMediaBox == true);

        if (string.Equals(type, "Pages", StringComparison.Ordinal))
        {
            declaredRootCount ??= ReadInt(dict, "Count");
            if (declaredRootCount is null || declaredRootCount < 0)
                findings.Add(new ArlingtonFinding("ARL-PGS-004", $"Pages ({objNum} 0 R)/Count", "Error", "Nó /Pages sem /Count inteiro válido."));

            var kids = ReadArrayRefs(reader, dict, "Kids");
            if (kids.Count == 0)
                findings.Add(new ArlingtonFinding("ARL-PGS-005", $"Pages ({objNum} 0 R)/Kids", "Warning", "Nó /Pages sem referências em /Kids."));
            foreach (int kid in kids)
                ValidatePagesNode(reader, kid, effectiveMediaBox, visited, ref checkedObjects, ref actualPages, ref declaredRootCount, findings, token);
            return;
        }

        if (!string.Equals(type, "Page", StringComparison.Ordinal))
        {
            findings.Add(new ArlingtonFinding("ARL-PGE-001", $"Page ({objNum} 0 R)/Type", "Error", $"Esperado /Type /Page, encontrado '{type ?? "(ausente)"}'."));
            return;
        }

        actualPages++;
        if (ReadReference(dict, "Parent") <= 0)
            findings.Add(new ArlingtonFinding("ARL-PGE-002", $"Page ({objNum} 0 R)/Parent", "Error", "Página sem referência obrigatória /Parent."));

        if (!effectiveMediaBox)
            findings.Add(new ArlingtonFinding("ARL-PGE-003", $"Page ({objNum} 0 R)/MediaBox", "Error", "Página sem /MediaBox direto ou herdado válido."));

        if (PdfDictionaryText.FindTopLevelKey(dict, "Rotate") >= 0)
        {
            int? rotate = ReadInt(dict, "Rotate");
            if (!rotate.HasValue || rotate.Value % 90 != 0)
                findings.Add(new ArlingtonFinding("ARL-PGE-004", $"Page ({objNum} 0 R)/Rotate", "Error", $"/Rotate inválido ({rotate?.ToString(CultureInfo.InvariantCulture) ?? "não numérico"}): deve ser múltiplo de 90."));
        }

        if (PdfDictionaryText.FindTopLevelKey(dict, "Tabs") >= 0)
        {
            string? tabs = ReadName(dict, "Tabs");
            if (tabs is null || !ValidPageTabs.Contains(tabs))
                findings.Add(new ArlingtonFinding("ARL-PGE-005", $"Page ({objNum} 0 R)/Tabs", "Error", $"/Tabs inválido '/{tabs ?? ""}'; valores Arlington: R, C, S, A ou W."));
        }

        foreach (int annotObj in ReadArrayRefs(reader, dict, "Annots"))
        {
            checkedObjects++;
            var annotDict = reader.DictionaryOf(annotObj);
            if (annotDict is null)
            {
                findings.Add(new ArlingtonFinding("ARL-ANN-001", $"Annot ({annotObj} 0 R)", "Error", "Objeto de anotação referenciado ausente."));
                continue;
            }
            if (string.IsNullOrEmpty(ReadName(annotDict, "Subtype")))
                findings.Add(new ArlingtonFinding("ARL-ANN-002", $"Annot ({annotObj} 0 R)/Subtype", "Error", "Anotação sem entrada obrigatória /Subtype."));
            if (!HasValidFourNumberArray(reader, annotDict, "Rect", out _))
                findings.Add(new ArlingtonFinding("ARL-ANN-003", $"Annot ({annotObj} 0 R)/Rect", "Error", "Anotação sem retângulo válido de 4 números (/Rect)."));
        }
    }

    private static bool HasValidFourNumberArray(PdfTextObjectReader reader, string dict, string key, out string? error)
    {
        error = null;
        int at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return false;
        int i = PdfDictionaryText.SkipWhitespace(dict, at);
        string slice;
        if (i < dict.Length && dict[i] == '[')
        {
            slice = dict[i..PdfDictionaryText.SkipValue(dict, i)];
        }
        else
        {
            int refObj = PdfDictionaryText.ReadReference(dict, i).objNum;
            slice = refObj > 0 ? reader.ObjectBodyOf(refObj) ?? "" : "";
        }
        if (!slice.StartsWith("[", StringComparison.Ordinal) || !slice.EndsWith("]", StringComparison.Ordinal))
        {
            error = $"/{key} não é um array PDF válido.";
            return false;
        }
        var parts = slice[1..^1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || !parts.All(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
        {
            error = $"/{key} precisa conter exatamente 4 coordenadas numéricas.";
            return false;
        }
        return true;
    }

    private static List<int> ReadArrayRefs(PdfTextObjectReader reader, string dict, string key)
    {
        var list = new List<int>();
        int at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return list;
        int i = PdfDictionaryText.SkipWhitespace(dict, at);
        string slice = i < dict.Length && dict[i] == '['
            ? dict[i..PdfDictionaryText.SkipValue(dict, i)]
            : (PdfDictionaryText.ReadReference(dict, i).objNum is > 0 and var r ? reader.ObjectBodyOf(r) ?? "" : "");
        foreach (Match m in Regex.Matches(slice, @"(\d+)\s+\d+\s+R"))
            list.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        return list;
    }

    private static string? ReadName(string dict, string key)
    {
        int at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, at);
        if (i >= dict.Length || dict[i] != '/') return null;
        int s = i + 1;
        int e = s;
        while (e < dict.Length && !char.IsWhiteSpace(dict[e]) && dict[e] is not ('/' or '<' or '>' or '[' or ']')) e++;
        return e > s ? dict[s..e] : null;
    }

    private static int ReadReference(string dict, string key)
    {
        int at = PdfDictionaryText.FindTopLevelKey(dict, key);
        return at < 0 ? 0 : PdfDictionaryText.ReadReference(dict, PdfDictionaryText.SkipWhitespace(dict, at)).objNum;
    }

    private static int? ReadInt(string dict, string key)
    {
        int at = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (at < 0) return null;
        int i = PdfDictionaryText.SkipWhitespace(dict, at);
        int s = i;
        while (i < dict.Length && (char.IsAsciiDigit(dict[i]) || dict[i] == '-')) i++;
        return i > s && int.TryParse(dict.AsSpan(s, i - s), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
    }
}
