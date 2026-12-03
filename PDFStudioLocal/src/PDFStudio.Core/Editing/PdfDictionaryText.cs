using System.Text;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Utilitarios de texto para mexer em dicionarios PDF <b>sem reescrever o
/// documento</b>: localizar uma chave de primeiro nivel, ler um dicionario
/// balanceado e inserir uma entrada.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que manipular texto e nao um objeto.</b> O incremental update so
/// acrescenta <i>bytes</i>: o que se grava e a nova definicao do objeto. Guardar
/// a forma textual original e o que permite trocar <b>uma</b> entrada e devolver
/// todo o resto byte a byte — a garantia central da regra de ouro do contrato.
/// Reconstruir o dicionario a partir de um modelo perderia comentarios, ordem e
/// formatacao, e a regra de ouro deixaria de ser verificavel.
/// </para>
/// <para>
/// <b>Varredura com profundidade.</b> Procurar <c>/Font</c> com
/// <c>IndexOf</c> encontraria a chave dentro de um <c>/XObject</c> aninhado
/// (Form XObject inline traz <c>/Resources /Font</c> proprio) e a fonte nova
/// iria para o dicionario errado. Dai o contador de profundidade e o pulo de
/// strings literais.
/// </para>
/// </remarks>
internal static class PdfDictionaryText
{
    internal static string TextString(string value) => value.All(c => c is >= ' ' and <= '~')
        ? "(" + Annotations.PdfAnnotationEngine.EscapePdfString(value) + ")"
        : "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(value)) + ">";

    /// <summary>
    /// Posicao logo apos o nome de uma chave de primeiro nivel, ou <c>-1</c>.
    /// </summary>
    public static int FindTopLevelKey(string dictText, string key)
    {
        var depth = 0;
        var i = 0;

        while (i < dictText.Length)
        {
            var c = dictText[i];

            switch (c)
            {
                case '%':
                    i = SkipWhitespace(dictText, i);
                    continue;

                case '(':
                    i = SkipLiteralString(dictText, i);
                    continue;

                case '<' when i + 1 < dictText.Length && dictText[i + 1] == '<':
                    depth++;
                    i += 2;
                    continue;

                case '<':
                    i = SkipValue(dictText, i);
                    continue;

                case '>' when i + 1 < dictText.Length && dictText[i + 1] == '>':
                    depth--;
                    i += 2;
                    continue;

                case '/' when depth == 1:
                {
                    var nameStart = i + 1;
                    var nameEnd = nameStart;
                    while (nameEnd < dictText.Length && !IsNameDelimiter(dictText[nameEnd]))
                    {
                        nameEnd++;
                    }

                    if (NameEquals(dictText.AsSpan(nameStart, nameEnd - nameStart), key))
                    {
                        return nameEnd;
                    }

                    i = SkipValue(dictText, nameEnd);
                    continue;
                }
            }

            i++;
        }

        return -1;
    }

    /// <summary>
    /// Texto do dicionario balanceado que comeca em <paramref name="start"/>
    /// (que aponta para <c>&lt;&lt;</c>), ou <c>null</c>.
    /// </summary>
    public static string? ReadBalancedDictionary(string text, int start)
    {
        if (start < 0 || start + 1 >= text.Length || text[start] != '<' || text[start + 1] != '<')
        {
            return null;
        }

        var depth = 0;
        var i = start;

        while (i < text.Length)
        {
            if (text[i] == '%')
            {
                i = SkipWhitespace(text, i);
                continue;
            }
            if (text[i] == '(')
            {
                i = SkipLiteralString(text, i);
                continue;
            }

            if (text[i] == '<' && i + 1 < text.Length && text[i + 1] == '<')
            {
                depth++;
                i += 2;
                continue;
            }
            if (text[i] == '<')
            {
                i = SkipValue(text, i);
                continue;
            }

            if (text[i] == '>' && i + 1 < text.Length && text[i + 1] == '>')
            {
                depth--;
                i += 2;
                if (depth == 0)
                {
                    return text[start..i];
                }

                continue;
            }

            i++;
        }

        return null;
    }

    /// <summary>
    /// Verdadeiro quando o valor que comeca em <paramref name="valueStart"/> e um
    /// dicionario literal (<c>&lt;&lt;</c>) e nao uma referencia indireta.
    /// </summary>
    public static bool IsDirectDictionary(string text, int valueStart) =>
        valueStart >= 0 && valueStart + 1 < text.Length &&
        text[valueStart] == '<' && text[valueStart + 1] == '<';

    /// <summary>Primeira posicao nao-branca a partir de <paramref name="start"/>.</summary>
    public static int SkipWhitespace(string text, int start)
    {
        var i = start;
        while (i < text.Length)
        {
            if (text[i] is '\0' or '\t' or '\n' or '\f' or '\r' or ' ') i++;
            else if (text[i] == '%')
            {
                while (i < text.Length && text[i] is not ('\n' or '\r')) i++;
            }
            else break;
        }

        return i;
    }

    /// <summary>
    /// Insere <c>/{name} {value}</c> logo antes do <c>&gt;&gt;</c> que fecha o
    /// dicionario que termina em <paramref name="dictEndExclusive"/>.
    /// </summary>
    /// <remarks>
    /// <paramref name="dictEndExclusive"/> e a posicao do primeiro caractere
    /// <b>depois</b> do <c>&gt;&gt;</c> de fechamento.
    /// </remarks>
    public static string InsertEntry(string dictText, int dictEndExclusive, string name, string value)
    {
        var close = dictEndExclusive - 2;
        if (close < 0 || close + 1 >= dictText.Length)
        {
            throw new InvalidDataException("Dicionario sem fechamento '>>' onde era esperado.");
        }

        // O espaco antes de '>>' ja esta no texto em quase todo dicionario
        // ("<< /A 1 >>"); concatenar outro produziria "R  /PSF0" — valido, mas
        // feio de ler e de comparar. Apara a direita e poe a separacao uma vez.
        var head = dictText[..close].TrimEnd(' ', '\n', '\r', '\t');
        return head + " /" + name + " " + value + " " + dictText[close..];
    }

    /// <summary>
    /// Posicao do primeiro caractere depois do <c>&gt;&gt;</c> de fechamento do
    /// dicionario que comeca em <paramref name="start"/>.
    /// </summary>
    public static int EndOfDictionary(string text, int start)
    {
        var dict = ReadBalancedDictionary(text, start);
        return dict is null ? -1 : start + dict.Length;
    }

    /// <summary>
    /// Nome livre no dicionario, com o prefixo dado: <c>PSF0</c>, <c>PSF1</c>, ...
    /// </summary>
    /// <remarks>
    /// A colisao nao e hipotetica: um PDF pode ja ter um recurso chamado
    /// <c>/PSF0</c> apontando para outra fonte, e reusar o nome faria o texto
    /// <b>nao editado</b> mudar de fonte — exatamente o que a armadilha nº 8 da
    /// S14 proibe.
    /// </remarks>
    public static string PickFreeName(string dictText, string prefix)
    {
        for (var i = 0; i < 1000; i++)
        {
            var candidate = prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (FindTopLevelKey(dictText, candidate) < 0)
            {
                return candidate;
            }
        }

        throw new InvalidDataException($"Nao ha nome livre com o prefixo /{prefix} no dicionario.");
    }

    /// <summary>Le a referencia indireta que comeca em <paramref name="valueStart"/>.</summary>
    public static (int objNum, int gen) ReadReference(string text, int start)
    {
        var i = SkipWhitespace(text, start);
        var s = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
        }

        if (i == s)
        {
            return (-1, 0);
        }

        var objNum = int.Parse(text[s..i], System.Globalization.CultureInfo.InvariantCulture);
        i = SkipWhitespace(text, i);
        var gs = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
        }

        var gen = gs < i ? int.Parse(text[gs..i], System.Globalization.CultureInfo.InvariantCulture) : 0;
        return (objNum, gen);
    }

    /// <summary>Monta a referencia indireta <c>N 0 R</c>.</summary>
    public static string Reference(int objectNumber) => ReferenceWithGeneration(objectNumber, 0);

    public static string ReferenceWithGeneration(int objectNumber, int generation) =>
        FormattableString.Invariant($"{objectNumber} {generation} R");

    /// <summary>
    /// Remove uma entrada de primeiro nivel, devolvendo o dicionario sem ela.
    /// </summary>
    /// <remarks>
    /// <b>Por que remover em vez de acrescentar.</b> Dicionario PDF com a mesma
    /// chave duas vezes e um arquivo ambiguo: o leitor escolhe uma das duas, e
    /// nao ha garantia de qual. Ao reescrever o dicionario de um Form XObject
    /// com o <c>/Length</c> novo, o <c>/Length</c> antigo <b>tem</b> de sair.
    /// </remarks>
    public static string RemoveEntry(string dictText, string key)
    {
        var keyEnd = FindTopLevelKey(dictText, key);
        if (keyEnd < 0)
        {
            return dictText;
        }

        // Volta ate a barra da chave.
        var keyStart = dictText.LastIndexOf('/', keyEnd - 1);
        if (keyStart < 0)
        {
            return dictText;
        }

        var valueEnd = SkipValue(dictText, keyEnd);
        return dictText[..keyStart] + dictText[valueEnd..];
    }

    /// <summary>
    /// Posicao logo depois do objeto PDF que comeca em <paramref name="start"/>.
    /// </summary>
    public static int SkipValue(string text, int start)
    {
        var i = SkipWhitespace(text, start);
        if (i >= text.Length)
        {
            return i;
        }

        if (text[i] == '(')
        {
            return SkipLiteralString(text, i);
        }

        if (text[i] == '<')
        {
            if (i + 1 < text.Length && text[i + 1] == '<')
            {
                var dict = ReadBalancedDictionary(text, i);
                return dict is null ? text.Length : i + dict.Length;
            }

            var close = text.IndexOf('>', i);
            return close < 0 ? text.Length : close + 1;
        }

        if (text[i] == '[')
        {
            var depth = 0;
            var j = i;
            while (j < text.Length)
            {
                if (text[j] == '%')
                {
                    j = SkipWhitespace(text, j);
                    continue;
                }
                if (text[j] == '(')
                {
                    j = SkipLiteralString(text, j);
                    continue;
                }

                if (text[j] == '[')
                {
                    depth++;
                }
                else if (text[j] == ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return j + 1;
                    }
                }

                j++;
            }

            return text.Length;
        }

        if (text[i] == '/')
        {
            var j = i + 1;
            while (j < text.Length && !IsNameDelimiter(text[j]))
            {
                j++;
            }

            return j;
        }

        if (char.IsAsciiDigit(text[i]) || text[i] == '-' || text[i] == '+' || text[i] == '.')
        {
            // Numero simples, ou a primeira metade de uma referencia "N G R".
            var j = i;
            while (j < text.Length && (char.IsAsciiDigit(text[j]) || text[j] is '-' or '+' or '.'))
            {
                j++;
            }

            var afterFirst = j;
            var k = SkipWhitespace(text, j);
            var gs = k;
            while (k < text.Length && char.IsAsciiDigit(text[k]))
            {
                k++;
            }

            if (k > gs)
            {
                var afterGen = SkipWhitespace(text, k);
                if (afterGen < text.Length && text[afterGen] == 'R')
                {
                    return afterGen + 1;
                }
            }

            return afterFirst;
        }

        // true / false / null / qualquer palavra-chave.
        var end = i;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && !IsNameDelimiter(text[end]))
        {
            end++;
        }

        return end == i ? i + 1 : end;
    }

    private static int SkipLiteralString(string text, int start)
    {
        var i = start + 1;
        var depth = 1;

        while (i < text.Length && depth > 0)
        {
            var c = text[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }

            i++;
        }

        return i;
    }

    private static bool IsNameDelimiter(char c) =>
        c is '\0' or '\f' or ' ' or '\n' or '\r' or '\t' or '/' or '[' or ']' or '<' or '>' or '(' or ')' or '%';

    internal static bool NameEquals(ReadOnlySpan<char> encoded, string decoded)
    {
        if (!encoded.Contains('#')) return encoded.SequenceEqual(decoded);
        int j = 0;
        for (int i = 0; i < encoded.Length; i++)
        {
            var ch = encoded[i];
            if (ch == '#' && i + 2 < encoded.Length && Uri.IsHexDigit(encoded[i + 1]) && Uri.IsHexDigit(encoded[i + 2]))
            {
                ch = (char)(16 * Uri.FromHex(encoded[i + 1]) + Uri.FromHex(encoded[i + 2]));
                i += 2;
            }
            if (j == decoded.Length || decoded[j++] != ch) return false;
        }
        return j == decoded.Length;
    }
}
