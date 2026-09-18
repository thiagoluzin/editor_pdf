using System.Globalization;
using System.Text;
using PDFStudio.Core.Editing;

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
    /// <summary>Lê os marcadores de um arquivo.</summary>
    public static PdfOutline ReadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Read(PdfTextObjectReader.FromFile(path));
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

        var pageIndexByObject = BuildPageIndex(PdfPageTree.Read(pagesRoot, reader));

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
            var pageObject = resolver.Resolve(dict, out var reason);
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

            items.Add(new PdfBookmark(level, title, pageIndex));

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

    private static Dictionary<int, int> BuildPageIndex(PdfPageTree tree)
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

        return dict[i] switch
        {
            '(' => ReadLiteralString(dict, i),
            '<' when i + 1 < dict.Length && dict[i + 1] != '<' => ReadHexString(dict, i),
            _ => string.Empty,
        };
    }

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

        return builder.ToString();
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

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>
    /// Resolve <c>/Dest</c> e <c>/A /D</c> de um item, incluindo destinos nomeados.
    /// </summary>
    private sealed class DestinationResolver(PdfTextObjectReader reader)
    {
        private Dictionary<string, int>? _named;

        /// <summary>Número do objeto da página, ou nulo com o motivo.</summary>
        public int? Resolve(string itemDict, out string? reason)
        {
            reason = null;

            // /A tem precedência: é o que o leitor usa. Mas /GoToR aponta para
            // OUTRO arquivo — não existe página daqui para cortar.
            var actionEnd = PdfDictionaryText.FindTopLevelKey(itemDict, "A");
            if (actionEnd >= 0)
            {
                var at = PdfDictionaryText.SkipWhitespace(itemDict, actionEnd);
                var action = at < itemDict.Length && itemDict[at] == '<'
                    ? PdfDictionaryText.ReadBalancedDictionary(itemDict, at)
                    : null;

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
        private int? ResolveValue(string text, int start, ref string? reason)
        {
            var i = PdfDictionaryText.SkipWhitespace(text, start);
            if (i >= text.Length)
            {
                return null;
            }

            if (text[i] == '[')
            {
                var (objectNumber, _) = PdfDictionaryText.ReadReference(text, i + 1);
                return objectNumber > 0 ? objectNumber : null;
            }

            if (text[i] == '<' && i + 1 < text.Length && text[i + 1] == '<')
            {
                var dict = PdfDictionaryText.ReadBalancedDictionary(text, i);
                var d = dict is null ? -1 : PdfDictionaryText.FindTopLevelKey(dict, "D");
                return d < 0 ? null : ResolveValue(dict!, d, ref reason);
            }

            if (text[i] == '/')
            {
                return LookupNamed(ReadName(text, i), ref reason);
            }

            // Referência indireta ("12 0 R"): o objeto é o array/dicionário.
            var (referenced, _) = PdfDictionaryText.ReadReference(text, i);
            if (referenced > 0)
            {
                var body = reader.ObjectBodyOf(referenced);
                return body is null ? null : ResolveValue(body, 0, ref reason);
            }

            return null;
        }

        private int? LookupNamed(string name, ref string? reason)
        {
            _named ??= BuildNamedDestinations();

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
        private Dictionary<string, int> BuildNamedDestinations()
        {
            var named = new Dictionary<string, int>(StringComparer.Ordinal);
            var root = reader.RootObjectNumber();
            var catalog = root > 0 ? reader.DictionaryOf(root) : null;
            if (catalog is null)
            {
                return named;
            }

            var dests = Reference(catalog, "Dests");
            if (dests > 0)
            {
                var body = reader.ObjectBodyOf(dests);
                if (body is not null)
                {
                    var open = body.IndexOf("<<", StringComparison.Ordinal);
                    var dict = open < 0 ? body : PdfDictionaryText.ReadBalancedDictionary(body, open) ?? body;

                    foreach (var (name, valueStart) in EnumerateEntries(dict))
                    {
                        string? reason = null;
                        var page = ResolveValue(dict, valueStart, ref reason);
                        if (page is not null)
                        {
                            named[name] = page.Value;
                        }
                    }
                }
            }

            var names = Reference(catalog, "Names");
            if (names > 0)
            {
                var namesDict = reader.DictionaryOf(names);
                var destsTree = namesDict is null ? 0 : Reference(namesDict, "Dests");
                if (destsTree > 0)
                {
                    CollectNameTree(destsTree, named, 0);
                }
            }

            return named;
        }

        /// <summary>
        /// Percorre a árvore de nomes: <c>/Kids</c> em profundidade,
        /// <c>/Names</c> na folha.
        /// </summary>
        private void CollectNameTree(int objectNumber, Dictionary<string, int> named, int depth)
        {
            if (objectNumber <= 0 || depth > 64)
            {
                return;
            }

            var dict = reader.DictionaryOf(objectNumber);
            if (dict is null)
            {
                return;
            }

            var kids = PdfPageTree.ReadReferences(dict, "Kids");
            if (kids.Count > 0)
            {
                foreach (var kid in kids)
                {
                    CollectNameTree(kid, named, depth + 1);
                }

                return;
            }

            var namesEnd = PdfDictionaryText.FindTopLevelKey(dict, "Names");
            if (namesEnd < 0)
            {
                return;
            }

            var arrayStart = dict.IndexOf('[', namesEnd);
            var arrayEnd = arrayStart < 0 ? -1 : dict.IndexOf(']', arrayStart);
            if (arrayEnd < 0)
            {
                return;
            }

            var i = arrayStart + 1;
            while (i < arrayEnd)
            {
                i = PdfDictionaryText.SkipWhitespace(dict, i);
                if (i >= arrayEnd || dict[i] != '/')
                {
                    break;
                }

                var name = ReadName(dict, i);
                var valueStart = PdfDictionaryText.SkipWhitespace(dict, i + 1 + name.Length);
                string? reason = null;
                var page = ResolveValue(dict, valueStart, ref reason);
                if (page is not null)
                {
                    named[name] = page.Value;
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
