using System.Globalization;
using System.Text;

namespace PDFStudio.Core.Merge;

/// <summary>O que o trailer e o catálogo de um PDF dizem sobre ele.</summary>
/// <param name="IsEncrypted">Tem <c>/Encrypt</c>: não entra no merge sem senha.</param>
/// <param name="HasAcroForm">Tem <c>/AcroForm</c>: campos de mesmo nome colidem.</param>
/// <param name="HasOutlines">Tem <c>/Outlines</c>: destinos podem apontar para página errada.</param>
/// <param name="Id">Conteúdo de <c>/ID</c>, para provar que o resultado é novo.</param>
public sealed record PdfTrailerInfo(
    bool IsEncrypted,
    bool HasAcroForm,
    bool HasOutlines,
    string? Id);

/// <summary>
/// Leitura mínima de trailer e catálogo, só com o que o merge precisa decidir.
/// </summary>
/// <remarks>
/// <para>
/// <b>S16.</b> O Core não referencia PdfPig de propósito (ver o comentário no
/// <c>PDFStudio.Core.csproj</c>), então não dá para usar um leitor pronto.
/// Mas as armadilhas 3, 4 e 7 exigem saber se o PDF é criptografado, se tem
/// formulário e se tem bookmarks — e errar para o lado de <b>dizer que é
/// criptografado</b> tiraria do merge um arquivo perfeitamente legível.
/// </para>
/// <para>
/// Por isso este leitor procura as chaves no lugar certo: <c>/Encrypt</c> e
/// <c>/ID</c> no <b>trailer</b>, <c>/AcroForm</c> e <c>/Outlines</c> no
/// <b>catálogo</b> apontado por <c>/Root</c>. Uma busca solta no arquivo
/// inteiro daria falso positivo em nome de chave dentro de stream.
/// </para>
/// </remarks>
public static class PdfTrailerProbe
{
    public static PdfTrailerInfo Probe(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(pdfPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PdfTrailerInfo(false, false, false, null);
        }

        return Probe(bytes);
    }

    public static PdfTrailerInfo Probe(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        // Latin-1: byte a byte, sem perder nada. PDF mistura binário de stream
        // com ASCII de dicionário, e um decoder UTF-8 engoliria bytes válidos.
        var text = Encoding.Latin1.GetString(bytes);

        var trailer = FindTrailerDictionary(text) ?? FindXrefStreamDictionary(text);
        var isEncrypted = trailer is not null && ContainsKey(trailer, "Encrypt");
        var id = trailer is null ? null : ReadId(trailer);

        var catalog = FindObjectDictionary(text, ReadRootNumber(trailer));
        var hasAcroForm = catalog is not null && ContainsKey(catalog, "AcroForm");
        var hasOutlines = catalog is not null && ContainsKey(catalog, "Outlines");

        return new PdfTrailerInfo(isEncrypted, hasAcroForm, hasOutlines, id);
    }

    /// <summary>
    /// Último <c>trailer &lt;&lt; ... &gt;&gt;</c>. O último, não o primeiro:
    /// em arquivo com histórico de atualizações é ele que vale.
    /// </summary>
    private static string? FindTrailerDictionary(string text)
    {
        var at = text.LastIndexOf("trailer", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var open = text.IndexOf("<<", at, StringComparison.Ordinal);
        return open < 0 ? null : ReadBalanced(text, open);
    }

    /// <summary>
    /// Arquivo com xref stream não tem a palavra <c>trailer</c>: o próprio
    /// objeto <c>/Type /XRef</c> carrega <c>/Encrypt</c>, <c>/ID</c> e <c>/Root</c>.
    /// </summary>
    private static string? FindXrefStreamDictionary(string text)
    {
        var at = text.LastIndexOf("/Type /XRef", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        // O dicionário do objeto começa antes do /Type.
        var open = text.LastIndexOf("<<", at, StringComparison.Ordinal);
        return open < 0 ? null : ReadBalanced(text, open);
    }

    /// <summary>Conteúdo entre <c>&lt;&lt;</c> e o <c>&gt;&gt;</c> que fecha.</summary>
    private static string ReadBalanced(string text, int openIndex)
    {
        var depth = 0;
        var i = openIndex;
        var end = text.Length - 1;

        while (i < end)
        {
            if (text[i] == '<' && text[i + 1] == '<')
            {
                depth++;
                i += 2;
                continue;
            }

            if (text[i] == '>' && text[i + 1] == '>')
            {
                depth--;
                if (depth == 0)
                {
                    return text.Substring(openIndex + 2, i - openIndex - 2);
                }

                i += 2;
                continue;
            }

            i++;
        }

        return text.Substring(openIndex + 2);
    }

    /// <summary>Dicionário do objeto <c>N 0 obj</c>.</summary>
    private static string? FindObjectDictionary(string text, int objectNumber)
    {
        if (objectNumber <= 0)
        {
            return null;
        }

        var marker = FormattableString.Invariant($"{objectNumber} 0 obj");
        var at = text.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var open = text.IndexOf("<<", at, StringComparison.Ordinal);
        return open < 0 ? null : ReadBalanced(text, open);
    }

    /// <summary>
    /// A chave está no dicionário? Compara o nome inteiro: <c>/Encrypt</c>
    /// não deve casar com <c>/EncryptMetadata</c>.
    /// </summary>
    private static bool ContainsKey(string dictionary, string key)
    {
        var at = 0;
        while (true)
        {
            at = dictionary.IndexOf('/' + key, at, StringComparison.Ordinal);
            if (at < 0)
            {
                return false;
            }

            var after = at + key.Length + 1;
            if (after >= dictionary.Length || !IsNameCharacter(dictionary[after]))
            {
                return true;
            }

            at = after;
        }
    }

    private static int ReadRootNumber(string? trailer)
    {
        if (trailer is null)
        {
            return 0;
        }

        var at = trailer.IndexOf("/Root", StringComparison.Ordinal);
        if (at < 0)
        {
            return 0;
        }

        var end = at + "/Root".Length;
        while (end < trailer.Length && char.IsWhiteSpace(trailer[end]))
        {
            end++;
        }

        var start = end;
        while (end < trailer.Length && char.IsAsciiDigit(trailer[end]))
        {
            end++;
        }

        return int.TryParse(
            trailer.AsSpan(start, end - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : 0;
    }

    /// <summary>Conteúdo de <c>/ID [&lt;a&gt; &lt;b&gt;]</c>, normalizado.</summary>
    private static string? ReadId(string trailer)
    {
        var at = trailer.IndexOf("/ID", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var open = trailer.IndexOf('[', at);
        var close = open < 0 ? -1 : trailer.IndexOf(']', open);
        if (close < 0)
        {
            return null;
        }

        var content = trailer.Substring(open + 1, close - open - 1).Trim();
        return content.Length == 0 ? null : content;
    }

    private static bool IsNameCharacter(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-';
}
