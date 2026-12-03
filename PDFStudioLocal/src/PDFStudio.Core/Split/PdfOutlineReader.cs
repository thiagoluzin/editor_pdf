using System.Globalization;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Split;

/// <summary>Um item da árvore de marcadores (outline).</summary>
/// <param name="Level">1 para o primeiro nível, 2 para o filho, e assim por diante.</param>
/// <param name="Title">Título como está no arquivo (pode ter caractere inválido para nome).</param>
/// <param name="PageIndex">
/// Índice <b>zero-based</b> da página de destino, ou nulo quando o destino não
/// resolve (marcador sem <c>/Dest</c>, destino nomeado órfão, ação externa).
/// </param>
public sealed record PdfBookmark(int Level, string Title, int? PageIndex)
{
    public int ObjectNumber { get; init; }
    public string? Dictionary { get; init; }
    public string? DestinationView { get; init; }
    public string? UriAction { get; init; }
    public string? ActionName { get; init; }
    public BookmarkFileDestination? FileDestination { get; init; }
    public bool Resolves => PageIndex.HasValue;

    /// <summary>Página em numeração de usuário (1-based), ou nulo.</summary>
    public int? OneBasedPage => PageIndex is null ? null : PageIndex + 1;
}

/// <summary>Marcadores lidos e os motivos de cada um que ficou de fora.</summary>
public sealed record PdfOutline(
    IReadOnlyList<PdfBookmark> Items,
    IReadOnlyList<string> Warnings)
{
    public bool IsEmpty => Items.Count == 0;

    /// <summary>Marcadores do nível pedido, na ordem do documento.</summary>
    public IReadOnlyList<PdfBookmark> OfLevel(int level) =>
        Items.Where(b => b.Level == level).ToList();
}

/// <summary>
/// Leitura da árvore de marcadores, com resolução de <b>destinos nomeados</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 2 da S17.</b> O <c>/Dest</c> de um marcador é uma referência
/// direta à página <b>ou</b> um nome. O nome mora em <c>/Dests</c> no catálogo
/// (PDF 1.1) ou numa <b>árvore de nomes</b> em <c>/Names /Dests</c> (PDF 1.2+).
/// Sem resolver os nomeados, o split por marcador não funciona em boa parte dos
/// PDFs reais — e falha em silêncio, devolvendo "documento sem marcadores".
/// </para>
/// <para>
/// A árvore de nomes tem dois formatos: nó intermediário (<c>/Kids</c> com
/// <c>/Limits</c>) ou folha (<c>/Names [ nome dest nome dest ... ]</c>). Os dois
/// são percorridos aqui.
/// </para>
/// <para>
/// Título vazio, destino que não resolve e ação externa (<c>/GoToR</c>)
/// <b>não</b> derrubam a leitura: o item entra na lista com
/// <see cref="PdfBookmark.PageIndex"/> nulo e um aviso diz o motivo, para que
/// quem planeja o split decida (armadilha nº 2: "registrar e pular, não gerar
/// arquivo vazio").
/// </para>
/// </remarks>
public static class PdfOutlineReader
{
    public sealed record OpeningView(string? Layout, int? PageIndex = null, string? DestinationView = null);

    public static OpeningView ReadOpeningView(PdfTextObjectReader reader)
    {
        var catalog = reader.DictionaryOf(reader.RootObjectNumber());
        if (catalog is null) return new(null);
        string? layout = EntryValue(catalog, "PageLayout", reader);
        var result = new OpeningView(layout?.TrimStart('/'));
        string? action = EntryValue(catalog, "OpenAction", reader);
        if (string.IsNullOrWhiteSpace(action)) return result;
        var target = new DestinationResolver(reader).ResolveOpeningAction(action);
        int pagesRoot = Reference(catalog, "Pages");
        if (target is null || pagesRoot <= 0) return result;
        var pages = PdfPageTree.Read(pagesRoot, reader);
        for (int i = 0; i < pages.PageCount; i++)
            if (pages.PageOrder[i] == target.Page) return result with { PageIndex = i, DestinationView = target.View };
        return result;
    }

    /// <summary>Lê os marcadores de um arquivo.</summary>
    public static PdfOutline ReadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var reader = PdfTextObjectReader.OpenForNavigation(path);
        return Read(reader);
    }

    /// <summary>Lê os marcadores de um documento já aberto como texto.</summary>
    public static PdfOutline Read(PdfTextObjectReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var warnings = new List<string>();
        var items = new List<PdfBookmark>();

        var resolver = new DestinationResolver(reader);
        var root = reader.RootObjectNumber();
        var catalog = root > 0 ? reader.DictionaryOf(root) : null;

        if (catalog is null)
        {
            warnings.Add("não foi possível ler o catálogo do documento.");
            return new PdfOutline(items, warnings);
        }

        var pagesRoot = Reference(catalog, "Pages");
        if (pagesRoot <= 0)
        {
            warnings.Add("o documento não declara /Pages.");
            return new PdfOutline(items, warnings);
        }

        var outlines = Reference(catalog, "Outlines");
        if (outlines <= 0)
        {
            return new PdfOutline(items, warnings);
        }

        var outlineRoot = reader.DictionaryOf(outlines);
        var first = outlineRoot is null ? 0 : Reference(outlineRoot, "First");
        if (first <= 0)
        {
            return new PdfOutline(items, warnings);
        }
        var pageIndexByObject = BuildPageIndex(PdfPageTree.Read(pagesRoot, reader));
        var baseAddress = reader.DictionaryEntry(catalog, "URI") is { } addresses ? EntryValue(addresses, "Base", reader) : null;
        Uri.TryCreate(baseAddress is null ? null : ReadTextStringAt(baseAddress, 0), UriKind.Absolute, out var baseUri);

        // Pilha em vez de recursão: a árvore de marcadores de um documento
        // gerado puede ser funda, e estourar a pilha aqui derruba o processo.
        var pending = new Stack<(int Number, int Level)>();
        pending.Push((first, 1));

        var visited = new HashSet<int>();
        var guard = 0;

        while (pending.Count > 0)
        {
            if (guard++ > 1 << 16)
            {
                warnings.Add("árvore de marcadores cíclica ou grande demais; a leitura parou.");
                break;
            }

            var (number, level) = pending.Pop();
            if (number <= 0 || !visited.Add(number))
            {
                continue;
            }

            var dict = reader.DictionaryOf(number);
            if (dict is null)
            {
                continue;
            }

            var title = ReadTitle(dict);
            var destination = resolver.ResolveDestination(dict, out var reason);
            var pageObject = destination?.Page;
            int? pageIndex = null;

            if (pageObject is null)
            {
                warnings.Add(reason is null
                    ? $"marcador '{Truncate(title)}' não tem destino utilizável; ignorado."
                    : $"marcador '{Truncate(title)}': {reason}");
            }
            else if (pageIndexByObject.TryGetValue(pageObject.Value, out var index))
            {
                pageIndex = index;
            }
            else
            {
                warnings.Add(
                    $"marcador '{Truncate(title)}' aponta para um objeto que não é página do documento; ignorado.");
            }

            string? uri = null;
            string? actionName = null;
            BookmarkFileDestination? file = null;
            if (pageIndex is null && reader.DictionaryEntry(dict, "A") is { } action)
            {
                if (EntryValue(action, "S", reader) is { } name && name.StartsWith('/')) actionName = ReadName(name, 0);
                if (actionName == "URI" && EntryValue(action, "URI", reader) is { } value)
                {
                    uri = ReadTextStringAt(value, 0);
                    if (uri is not null && baseUri is not null && Uri.TryCreate(baseUri, uri, out var absolute)) uri = absolute.AbsoluteUri;
                }
                if (actionName is "GoToR" or "Launch") file = ReadFileDestination(reader, action, actionName);
            }
            items.Add(new PdfBookmark(level, title, pageIndex)
            {
                ObjectNumber = number, Dictionary = dict, DestinationView = destination?.View, UriAction = uri,
                ActionName = actionName, FileDestination = file,
            });

            // O irmão entra antes do filho na pilha: como a pilha é LIFO, o
            // filho sai primeiro e a lista fica na ordem do documento.
            var next = Reference(dict, "Next");
            if (next > 0)
            {
                pending.Push((next, level));
            }

            var child = Reference(dict, "First");
            if (child > 0)
            {
                pending.Push((child, level + 1));
            }
        }

        return new PdfOutline(items, warnings);
    }

    private static string? EntryValue(string dictionary, string key, PdfTextObjectReader reader)
    {
        int end = PdfDictionaryText.FindTopLevelKey(dictionary, key);
        if (end < 0) return null;
        int start = PdfDictionaryText.SkipWhitespace(dictionary, end);
        var (number, _) = PdfDictionaryText.ReadReference(dictionary, start);
        return number > 0 ? reader.ObjectBodyOf(number)?.Trim()
            : dictionary[start..PdfDictionaryText.SkipValue(dictionary, start)];
    }

    private static BookmarkFileDestination? ReadFileDestination(PdfTextObjectReader reader, string action, string kind)
    {
        string? spec = EntryValue(action, "F", reader);
        if (spec is null && kind == "Launch" && reader.DictionaryEntry(action, "Win") is { } win)
            spec = EntryValue(win, "F", reader);
        if (spec?.StartsWith("<<", StringComparison.Ordinal) == true)
            spec = EntryValue(spec, "UF", reader) ?? EntryValue(spec, "F", reader);
        if (spec is null || ReadTextStringAt(spec, 0) is not { Length: > 0 } file) return null;
        if (kind == "Launch") return new(file, 0, null, null);
        string? dest = EntryValue(action, "D", reader);
        if (dest is null) return null;
        if (!dest.StartsWith('['))
        {
            var named = dest.StartsWith('/') ? ReadName(dest, 0) : ReadTextStringAt(dest, 0);
            return named is null ? null : new(file, null, named, null);
        }
        if (!dest.EndsWith(']')) return null;
        int start = PdfDictionaryText.SkipWhitespace(dest, 1);
        int end = PdfDictionaryText.SkipValue(dest, start);
        if (end >= dest.Length || !int.TryParse(dest.AsSpan(start, end - start), NumberStyles.None,
            CultureInfo.InvariantCulture, out int page)) return null;
        return new(file, page, null, PdfDestinationView.Parse(dest[end..^1])?.PdfSyntax);
    }

    internal static Dictionary<int, int> BuildPageIndex(PdfPageTree tree)
    {
        var map = new Dictionary<int, int>(tree.PageCount);
        for (var i = 0; i < tree.PageOrder.Count; i++)
        {
            map[tree.PageOrder[i]] = i;
        }

        return map;
    }

    private static int Reference(string dictionary, string key)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dictionary, key);
        if (keyEnd < 0)
        {
            return 0;
        }

        var (objectNumber, _) = PdfDictionaryText.ReadReference(dictionary, keyEnd);
        return objectNumber;
    }

    private static string Truncate(string title) =>
        title.Length <= 40 ? title : title[..40] + "…";

    /// <summary>
    /// Título do item: string literal <c>(...)</c> com escapes, ou hexadecimal
    /// <c>&lt;FEFF...&gt;</c> (UTF-16BE, como manda a spec).
    /// </summary>
    internal static string ReadTitle(string dict)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dict, "Title");
        if (keyEnd < 0)
        {
            return string.Empty;
        }

        var i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length)
        {
            return string.Empty;
        }

        return ReadTextStringAt(dict, i) ?? string.Empty;
    }

    internal static string? ReadTextStringAt(string dict, int i) =>
        i >= dict.Length ? null : dict[i] switch
        {
            '(' => ReadLiteralString(dict, i),
            '<' when i + 1 < dict.Length && dict[i + 1] != '<' => ReadHexString(dict, i),
            _ => null,
        };

    private static string ReadLiteralString(string text, int open)
    {
        var builder = new StringBuilder();
        var i = open + 1;
        var depth = 1;

        while (i < text.Length && depth > 0)
        {
            var c = text[i];

            if (c == '\\')
            {
                i++;
                if (i >= text.Length)
                {
                    break;
                }

                var escape = text[i];
                switch (escape)
                {
                    case 'n': builder.Append('\n'); i++; break;
                    case 'r': builder.Append('\r'); i++; break;
                    case 't': builder.Append('\t'); i++; break;
                    case 'b': builder.Append('\b'); i++; break;
                    case 'f': builder.Append('\f'); i++; break;
                    case '(' or ')' or '\\': builder.Append(escape); i++; break;
                    case '\r':
                        // Continuação de linha: "\<CR><LF>" é nada.
                        i++;
                        if (i < text.Length && text[i] == '\n')
                        {
                            i++;
                        }

                        break;
                    case '\n':
                        i++;
                        break;
                    default:
                        if (escape >= '0' && escape <= '7')
                        {
                            var start = i;
                            while (i < text.Length && i - start < 3 && text[i] >= '0' && text[i] <= '7')
                            {
                                i++;
                            }

                            var value = Convert.ToInt32(text[start..i], 8);
                            builder.Append((char)value);
                        }
                        else
                        {
                            builder.Append(escape);
                            i++;
                        }

                        break;
                }

                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    break;
                }
            }

            builder.Append(c);
            i++;
        }

        return DecodeTextBytes(Encoding.Latin1.GetBytes(builder.ToString()));
    }

    private static string ReadHexString(string text, int open)
    {
        var digits = new StringBuilder();
        for (var i = open + 1; i < text.Length && text[i] != '>'; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                digits.Append(text[i]);
            }
        }

        var hex = digits.ToString();
        if (hex.Length == 0)
        {
            return string.Empty;
        }

        // Dígito ímpar: o último byte é completado com 0, como manda a spec.
        if (hex.Length % 2 != 0)
        {
            hex += "0";
        }

        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return DecodeTextBytes(bytes);
    }

    internal static string DecodeTextBytes(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        return UglyToad.PdfPig.Core.PdfDocEncoding.TryConvertBytesToString(bytes, out var text) && text is not null
            ? text : Encoding.Latin1.GetString(bytes);
    }

    /// <summary>
    /// Resolve <c>/Dest</c> e <c>/A /D</c> de um item, incluindo destinos nomeados.
    /// </summary>
    internal sealed class DestinationResolver(PdfTextObjectReader reader)
    {
        internal sealed record Target(int Page, string? View);
        private Dictionary<string, Target>? _named;

        /// <summary>Número do objeto da página, ou nulo com o motivo.</summary>
        public int? Resolve(string itemDict, out string? reason) => ResolveDestination(itemDict, out reason)?.Page;

        internal Target? ResolveOpeningAction(string action)
        {
            int start = 0;
            if (action.StartsWith("<<", StringComparison.Ordinal))
            {
                if (!NameIs(action, "S", "GoTo")) return null;
                start = PdfDictionaryText.FindTopLevelKey(action, "D");
                if (start < 0) return null;
            }
            string? reason = null;
            return ResolveValue(action, start, ref reason);
        }

        internal Target? ResolveDestination(string itemDict, out string? reason)
        {
            reason = null;

            // /A tem precedência: é o que o leitor usa. Mas /GoToR aponta para
            // OUTRO arquivo — não existe página daqui para cortar.
            var actionEnd = PdfDictionaryText.FindTopLevelKey(itemDict, "A");
            if (actionEnd >= 0)
            {
                var action = reader.DictionaryEntry(itemDict, "A");

                if (action is not null)
                {
                    if (!NameIs(action, "S", "GoTo"))
                    {
                        reason = "a ação do marcador não é /GoTo (destino externo ou outro arquivo); ignorado.";
                        return null;
                    }

                    var d = PdfDictionaryText.FindTopLevelKey(action, "D");
                    if (d < 0)
                    {
                        reason = "a ação /GoTo do marcador não tem /D; ignorado.";
                        return null;
                    }

                    return ResolveValue(action, d, ref reason);
                }
            }

            var destEnd = PdfDictionaryText.FindTopLevelKey(itemDict, "Dest");
            if (destEnd < 0)
            {
                reason = "o marcador não tem /Dest nem /A; ignorado.";
                return null;
            }

            return ResolveValue(itemDict, destEnd, ref reason);
        }

        /// <summary>
        /// Interpreta o valor de um destino: array <c>[7 0 R /XYZ ...]</c>,
        /// dicionário com <c>/D</c>, referência indireta ou nome.
        /// </summary>
        private Target? ResolveValue(string text, int start, ref string? reason, int depth = 0)
        {
            if (depth > 64) return null;
            var i = PdfDictionaryText.SkipWhitespace(text, start);
            if (i >= text.Length)
            {
                return null;
            }

            if (text[i] == '[')
            {
                var (objectNumber, _) = PdfDictionaryText.ReadReference(text, i + 1);
                if (objectNumber <= 0) return null;
                int viewStart = PdfDictionaryText.SkipValue(text, i + 1);
                int end = PdfDictionaryText.SkipValue(text, i) - 1;
                string? view = end > viewStart ? text[viewStart..end].Trim() : null;
                return new(objectNumber, view);
            }

            if (text[i] == '<' && i + 1 < text.Length && text[i + 1] == '<')
            {
                var dict = PdfDictionaryText.ReadBalancedDictionary(text, i);
                var d = dict is null ? -1 : PdfDictionaryText.FindTopLevelKey(dict, "D");
                return d < 0 ? null : ResolveValue(dict!, d, ref reason, depth + 1);
            }

            if (text[i] == '/')
            {
                return LookupNamed(ReadName(text, i), ref reason);
            }
            if (ReadTextStringAt(text, i) is { } name) return LookupNamed(name, ref reason);

            // Referência indireta ("12 0 R"): o objeto é o array/dicionário.
            var (referenced, _) = PdfDictionaryText.ReadReference(text, i);
            if (referenced > 0)
            {
                var body = reader.ObjectBodyOf(referenced);
                return body is null ? null : ResolveValue(body, 0, ref reason, depth + 1);
            }

            return null;
        }

        private Target? LookupNamed(string name, ref string? reason)
        {
            if (_named is null)
            {
                _named = new(StringComparer.Ordinal);
                LoadNamedDestinations(_named);
            }

            if (_named.TryGetValue(name, out var objectNumber))
            {
                return objectNumber;
            }

            reason = $"o destino nomeado /{name} não existe no documento; ignorado.";
            return null;
        }

        /// <summary>
        /// Junta <c>/Dests</c> do catálogo (PDF 1.1) com a árvore de nomes
        /// <c>/Names /Dests</c> (PDF 1.2+).
        /// </summary>
        private void LoadNamedDestinations(Dictionary<string, Target> named)
        {
            var root = reader.RootObjectNumber();
            var catalog = root > 0 ? reader.DictionaryOf(root) : null;
            if (catalog is null) return;

            if (reader.DictionaryEntry(catalog, "Dests") is { } dict)
            {
                foreach (var (name, valueStart) in EnumerateEntries(dict))
                {
                    string? reason = null;
                    if (ResolveValue(dict, valueStart, ref reason) is { } page) named[name] = page;
                }
            }
            if (reader.DictionaryEntry(catalog, "Names") is { } names && reader.DictionaryEntry(names, "Dests") is { } tree)
                CollectNameTree(tree, named, [], 0);
        }

        /// <summary>
        /// Percorre a árvore de nomes: <c>/Kids</c> em profundidade,
        /// <c>/Names</c> na folha.
        /// </summary>
        private void CollectNameTree(string dict, Dictionary<string, Target> named, HashSet<int> visited, int depth)
        {
            if (depth > 64) return;

            var kids = PdfPageTree.ReadReferences(dict, "Kids");
            if (kids.Count > 0)
            {
                foreach (var kid in kids)
                {
                    if (visited.Add(kid) && reader.DictionaryOf(kid) is { } child)
                        CollectNameTree(child, named, visited, depth + 1);
                }

                return;
            }

            var namesEnd = PdfDictionaryText.FindTopLevelKey(dict, "Names");
            if (namesEnd < 0)
            {
                return;
            }

            var arrayStart = PdfDictionaryText.SkipWhitespace(dict, namesEnd);
            if (arrayStart >= dict.Length) return;
            if (dict[arrayStart] != '[')
            {
                var (number, _) = PdfDictionaryText.ReadReference(dict, arrayStart);
                if (number <= 0 || reader.ObjectBodyOf(number) is not { } array) return;
                dict = array.Trim();
                arrayStart = 0;
                if (!dict.StartsWith('[')) return;
            }
            var arrayEnd = PdfDictionaryText.SkipValue(dict, arrayStart) - 1;

            var i = arrayStart + 1;
            while (i < arrayEnd)
            {
                i = PdfDictionaryText.SkipWhitespace(dict, i);
                if (i >= arrayEnd) break;
                var name = dict[i] == '/' ? ReadName(dict, i) : ReadTextStringAt(dict, i);
                if (name is null) break;
                var valueStart = PdfDictionaryText.SkipValue(dict, i);
                if (valueStart <= i || valueStart >= arrayEnd) break;
                string? reason = null;
                var page = ResolveValue(dict, valueStart, ref reason);
                if (page is not null)
                {
                    named[name] = page;
                }

                i = PdfDictionaryText.SkipValue(dict, valueStart);
            }
        }

        private static IEnumerable<(string Name, int ValueStart)> EnumerateEntries(string dict)
        {
            var depth = 0;
            var i = 0;

            while (i < dict.Length)
            {
                var c = dict[i];

                if (c == '(')
                {
                    i = SkipLiteral(dict, i);
                    continue;
                }

                if (c == '<' && i + 1 < dict.Length && dict[i + 1] == '<')
                {
                    depth++;
                    i += 2;
                    continue;
                }

                if (c == '>' && i + 1 < dict.Length && dict[i + 1] == '>')
                {
                    depth--;
                    i += 2;
                    continue;
                }

                if (c == '/' && depth == 1)
                {
                    var name = ReadName(dict, i);
                    var valueStart = PdfDictionaryText.SkipWhitespace(dict, i + 1 + name.Length);
                    yield return (name, valueStart);
                    i = PdfDictionaryText.SkipValue(dict, valueStart);
                    continue;
                }

                i++;
            }
        }

        private static int SkipLiteral(string text, int start)
        {
            var i = start + 1;
            var depth = 1;
            while (i < text.Length && depth > 0)
            {
                if (text[i] == '\\')
                {
                    i += 2;
                    continue;
                }

                if (text[i] == '(')
                {
                    depth++;
                }
                else if (text[i] == ')')
                {
                    depth--;
                }

                i++;
            }

            return i;
        }
    }

    private static bool NameIs(string dict, string key, string expected)
    {
        var keyEnd = PdfDictionaryText.FindTopLevelKey(dict, key);
        if (keyEnd < 0)
        {
            return false;
        }

        var i = PdfDictionaryText.SkipWhitespace(dict, keyEnd);
        if (i >= dict.Length || dict[i] != '/')
        {
            return false;
        }

        return string.Equals(ReadName(dict, i), expected, StringComparison.Ordinal);
    }

    private static string ReadName(string text, int slashIndex)
    {
        var i = slashIndex + 1;
        var start = i;
        while (i < text.Length && !IsNameDelimiter(text[i]))
        {
            i++;
        }

        return text[start..i];
    }

    private static bool IsNameDelimiter(char c) =>
        c is ' ' or '\n' or '\r' or '\t' or '/' or '[' or ']' or '<' or '>' or '(' or ')' or '%';
}
