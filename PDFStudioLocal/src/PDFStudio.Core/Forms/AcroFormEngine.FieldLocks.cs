using System.Globalization;
using PDFStudio.Core.Compliance;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Forms;

public static partial class AcroFormEngine
{
    private static SignatureFieldLock? ParseFieldLock(string? token, PdfTextObjectReader reader)
    {
        if (ResolveToken(token, reader) is not { } dict || !dict.StartsWith("<<")) return null;
        FieldLockAction? action = ResolveToken(RawEntry(dict, "Action"), reader) switch
        {
            "/All" => FieldLockAction.All, "/Include" => FieldLockAction.Include, "/Exclude" => FieldLockAction.Exclude, _ => null
        };
        if (action is null) return null;
        if (action == FieldLockAction.All) return new(action.Value, []);
        var names = ResolveToken(RawEntry(dict, "Fields"), reader);
        if (names?.StartsWith('[') != true) return null;
        var list = ArrayItems(names).Select(t => TextValue(t, reader)).ToArray();
        return list.Any(string.IsNullOrEmpty) ? null : new(action.Value, list);
    }

    private static IReadOnlyList<SignatureFieldLock> ReadSignedFieldLocks(string value, SignatureFieldLock? fallback, PdfTextObjectReader reader)
    {
        var rules = new List<SignatureFieldLock>();
        if (ResolveToken(value, reader) is { } signature && signature.StartsWith("<<"))
            foreach (var item in ArrayItems(ResolveToken(RawEntry(signature, "Reference"), reader)))
            {
                var reference = ResolveToken(item, reader);
                if (reference is not null && ReadName(reference, "TransformMethod") == "FieldMDP" &&
                    ParseFieldLock(RawEntry(reference, "TransformParams"), reader) is { } rule) rules.Add(rule);
            }
        if (rules.Count == 0 && fallback is not null) rules.Add(fallback);
        return rules;
    }

    internal static string FieldLockEntries(SignatureFieldLock rule) =>
        "/Action /" + rule.Action + (rule.Action == FieldLockAction.All ? "" :
        " /Fields [" + string.Join(" ", rule.Names.Select(PdfDictionaryText.TextString)) + "]");

    internal static string EnsureFieldLockVersion(string catalog, ReadOnlySpan<byte> header)
    {
        int start = header.IndexOf("%PDF-"u8);
        if (start < 0 || start + 7 >= header.Length || !header[(start + 5)..].StartsWith("1."u8) ||
            header[start + 7] is < (byte)'0' or >= (byte)'5') return catalog;
        var version = ReadName(catalog, "Version");
        return Version.TryParse(version, out var current) && current >= new Version(1, 5) ? catalog :
            PdfAEngine.SetEntry(catalog, "Version", "/1.5");
    }

    internal static void ApplySignedFieldLock(PdfTextObjectReader reader, string catalog, SignatureFieldLock rule,
        Dictionary<int, string> revised)
    {
        var form = reader.DictionaryEntry(catalog, "AcroForm") ?? throw new InvalidDataException("Formulário de assinatura ausente.");
        var roots = ResolveToken(RawEntry(form, "Fields"), reader);
        if (roots?.StartsWith('[') != true) throw new InvalidDataException("Árvore de campos ausente.");
        var visited = new HashSet<int>();
        foreach (var root in ArrayItems(roots)) Visit(root, "", 0, 0);

        void Visit(string reference, string parentName, int inheritedFlags, int depth)
        {
            var (number, generation) = PdfDictionaryText.ReadReference(reference, 0);
            if (depth > 128 || number <= 0 || reader.GenerationOf(number) != generation ||
                !visited.Add(number) || reader.DictionaryOf(number) is not { } dict)
                throw new InvalidDataException("Não foi possível percorrer todos os campos para aplicar o bloqueio.");
            var part = RawEntry(dict, "T") is { } nameToken ? TextValue(nameToken, reader) : "";
            string name = part.Length == 0 ? parentName : parentName.Length == 0 ? part : parentName + "." + part;
            int flags = inheritedFlags;
            if (RawEntry(dict, "Ff") is { } flagsToken &&
                !int.TryParse(ResolveToken(flagsToken, reader), NumberStyles.Integer, CultureInfo.InvariantCulture, out flags))
                throw new InvalidDataException("As permissões do campo não puderam ser lidas.");
            var kids = ResolveToken(RawEntry(dict, "Kids"), reader);
            if (kids is not null && !kids.StartsWith('[')) throw new InvalidDataException("Lista de campos inválida.");
            bool hasFieldChildren = false;
            foreach (var child in ArrayItems(kids))
            {
                var childDict = reader.DictionaryOf(PdfDictionaryText.ReadReference(child, 0).objNum);
                hasFieldChildren |= childDict is null || RawEntry(childDict, "T") is not null || ReadName(childDict, "Subtype") != "Widget";
                Visit(child, name, flags, depth + 1);
            }
            if (!hasFieldChildren && (flags & 1) == 0 && rule.Locks(name))
                revised[number] = PdfAEngine.SetEntry(revised.GetValueOrDefault(number) ?? dict, "Ff",
                    (flags | 1).ToString(CultureInfo.InvariantCulture));
        }
    }
}
