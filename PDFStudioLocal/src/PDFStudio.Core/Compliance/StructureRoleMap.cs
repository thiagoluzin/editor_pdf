using System.Text.Json.Nodes;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;

namespace PDFStudio.Core.Compliance;

public static class StructureRoleMap
{
    public static IReadOnlyList<string> StandardRoles { get; } = Array.AsReadOnly(
        "Document Part Art Sect Div BlockQuote Caption TOC TOCI Index NonStruct Private P H H1 H2 H3 H4 H5 H6 L LI Lbl LBody Table TR TH TD THead TBody TFoot Span Quote Note Reference BibEntry Code Link Annot Ruby RB RT RP Warichu WT WP Figure Formula Form".Split(' '));

    private static JsonObject? Child(PdfCatalogUpdate pdf, JsonObject owner, string key)
    {
        if (owner[key] is null) return null;
        if (owner[key] is JsonObject direct) return direct;
        if (QpdfInventory.Reference(owner[key]) is not { } id)
            throw new InvalidDataException($"Dicionário inválido em {key}.");
        var dictionary = pdf.ReadDictionary(id);
        pdf.SetDictionary(id, dictionary);
        return dictionary;
    }

    internal static Dictionary<string,string> Read(string path, CancellationToken token)
    {
        var pdf = new PdfCatalogUpdate(path, token);
        var root = Child(pdf,pdf.Catalog,"/StructTreeRoot");
        var roles = root is null ? null : Child(pdf,root,"/RoleMap");
        return ReadValues(pdf,roles);
    }

    private static Dictionary<string,string> ReadValues(PdfCatalogUpdate pdf, JsonObject? roles)
    {
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        if (roles is null) return result;
        foreach (var (key, value) in roles)
        {
            var target = QpdfInventory.Reference(value) is { } id ? pdf.ReadValue(id) : value;
            if (!key.StartsWith('/') || target is not JsonValue v || !v.TryGetValue<string>(out var name) || !name.StartsWith('/'))
                throw new InvalidDataException("O mapa contém uma função ilegível.");
            result.Add(key[1..], name[1..]);
        }
        return result;
    }

    internal static bool Write(string source, string destination, IReadOnlyDictionary<string,string> values, CancellationToken token)
    {
        var pdf = new PdfCatalogUpdate(source,token);
        var root = Child(pdf,pdf.Catalog,"/StructTreeRoot");
        var map = root is null ? null : Child(pdf,root,"/RoleMap");
        var before = ReadValues(pdf,map);
        if (before.Count == values.Count && before.All(p => values.TryGetValue(p.Key,out var v) && v == p.Value)) return false;
        Validate(values);
        var support = SuporteDeGravacao.AvaliarArquivo(source);
        if (support.Recusa is RecusaDeGravacao.Assinado or RecusaDeGravacao.Criptografado)
            throw new InvalidOperationException(support.Mensagem);
        if (root is null) throw new InvalidOperationException("Marque o documento antes de definir funções.");
        if (map is null) root["/RoleMap"] = map = new JsonObject();
        foreach (var alias in before.Keys.Except(values.Keys)) map.Remove("/" + alias);
        foreach (var (alias, role) in values)
            if (before.GetValueOrDefault(alias) != role) map["/" + alias] = "/" + role;
        pdf.Write(Path.GetDirectoryName(destination)!,destination,"1.4");
        return true;
    }

    public static void Validate(IReadOnlyDictionary<string,string> values)
    {
        var resolved = StandardRoles.ToHashSet(StringComparer.Ordinal);
        foreach (var (alias, role) in values)
        {
            if (string.IsNullOrWhiteSpace(alias) || alias.Contains('\0') || StandardRoles.Contains(alias))
                throw new InvalidDataException($"Informe um nome de tag personalizado para {alias}.");
            var seen = new HashSet<string>(StringComparer.Ordinal) { alias };
            var target = role;
            while (!resolved.Contains(target))
            {
                if (!seen.Add(target)) throw new InvalidDataException($"O mapeamento de {alias} forma um ciclo.");
                if (!values.TryGetValue(target,out var next))
                    throw new InvalidDataException($"A função de {alias} precisa levar a uma função padrão. Revise {target}.");
                target = next;
            }
            resolved.UnionWith(seen);
        }
    }
}
