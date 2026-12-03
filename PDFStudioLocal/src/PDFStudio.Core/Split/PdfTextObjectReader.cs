using PDFStudio.Security;
using System.Globalization;
using System.Text;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Core.Split;

/// <summary>
/// Leitura de objetos por número, sobre o <b>texto</b> do arquivo.
/// </summary>
/// <remarks>
/// <para>
/// <b>S17.</b> O <see cref="PdfPageTree"/> (S15) já sabe ler a árvore de
/// páginas; o que faltava era um <see cref="IPdfObjectReader"/> que não
/// dependesse do writer incremental. Este leitor é suficiente para o split:
/// não reescreve nada, só localiza dicionários pelo número do objeto.
/// </para>
/// <para>
/// <b>Armadilha do número dentro do número.</b> Procurar <c>"3 0 obj"</c> com
/// <c>IndexOf</c> casa dentro de <c>"13 0 obj"</c> — o dicionário devolvido
/// seria o do objeto 13 lido como se fosse o 3. Por isso cada ocorrência é
/// validada: o caractere antes do número não pode ser dígito.
/// </para>
/// <para>
/// <b>Armadilha do incremental update.</b> Um PDF com histórico de gravações
/// tem <b>várias</b> definições do mesmo objeto, e a que vale é a
/// <b>última</b> (é a que o novo xref aponta). A varredura guarda a última
/// ocorrência válida, não a primeira — ler a primeira devolveria a página
/// como era antes das edições salvas.
/// </para>
/// <para>
/// Latin-1, byte a byte: PDF mistura binário de stream com ASCII de
/// dicionário e um decoder UTF-8 engoliria bytes válidos.
/// </para>
/// </remarks>
public sealed class PdfTextObjectReader : IPdfObjectReader, IDisposable
{
    private readonly string _text = string.Empty;
    private readonly Stream? _source;
    private readonly PdfDocument? _pdf;
    private readonly Dictionary<long, IndirectReference>? _references;

    internal FontInfo? ReadFontResource(string name, int number)
    {
        if (_pdf is null || _references is null || !_references.TryGetValue(number, out var reference)) return null;
        return PdfFontResourceReader.Read(_pdf, name, new IndirectReferenceToken(reference));
    }

    internal string? ReadShortTextStream(int number, int generation, int maximumBytes, bool xml = false)
    {
        if (_pdf is null || _references?.TryGetValue(number, out var reference) != true || reference.Generation != generation ||
            _pdf.Structure.GetObject(reference)?.Data is not StreamToken stream) return null;
        if (!PdfStreamDecoder.TryDecode(_pdf, stream, out var bytes, out _, maximumBytes)) return null;
        if (!xml) return PdfOutlineReader.DecodeTextBytes(bytes);
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private PdfTextObjectReader(Stream source, PdfDocument pdf)
    {
        _source = source;
        _pdf = pdf;
        _references = new();
        foreach (var reference in pdf.Structure.CrossReferenceTable.ObjectOffsets.Keys)
            if (!_references.TryGetValue(reference.ObjectNumber, out var current) || current.Generation < reference.Generation)
                _references[reference.ObjectNumber] = reference;
    }

    public PdfTextObjectReader(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _text = text;
    }

    internal static PdfTextObjectReader OpenSignatureSnapshot(byte[] bytes)
    {
        var stream = new MemoryStream(bytes, writable: false);
        PdfDocument? pdf = null;
        try
        {
            pdf = PdfDocument.Open(stream, PdfReadOptions.Create());
            if (pdf.IsEncrypted || pdf.Structure.Trailer.EncryptionToken is not null)
                throw new NotSupportedException("Para assinar o PDF com sua criptografia original, use a assinatura do PdfCraft integrado.");
            return new(stream, pdf);
        }
        catch { pdf?.Dispose(); stream.Dispose(); throw; }
    }

    internal int HighestIndexedObject => Math.Max(_pdf!.Structure.Trailer.Size - 1, checked((int)_references!.Keys.Max()));
    internal int GenerationOf(int number) => _references?.TryGetValue(number, out var reference) == true ? reference.Generation : 0;
    internal string AdditionalTrailerEntries()
    {
        if (_pdf is null) return string.Empty;
        var trailer = _pdf.Structure.Trailer;
        static string TokenText(IToken token)
        {
            using var stream = new MemoryStream();
            new TokenWriter().WriteToken(token, stream);
            return Encoding.Latin1.GetString(stream.GetBuffer(), 0, (int)stream.Length).Trim();
        }
        var entries = new StringBuilder();
        if (trailer.Info is { } info) entries.Append(" /Info ").Append(TokenText(info));
        if (trailer.Identifier is { Count: > 0 } ids)
            entries.Append(" /ID [").Append(string.Join(" ", ids.Select(id => TokenText(id)))).Append(']');
        return entries.ToString();
    }

    /// <summary>Abre o arquivo e decodifica em Latin-1.</summary>
    public static PdfTextObjectReader FromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new PdfTextObjectReader(Encoding.Latin1.GetString(File.ReadAllBytes(path)));
    }

    public static PdfTextObjectReader OpenForNavigation(string path)
    {
        var file = File.OpenRead(path);
        PdfDocument? pdf = null;
        try
        {
            Span<byte> tail = stackalloc byte[(int)Math.Min(1024, file.Length)];
            file.Seek(-tail.Length, SeekOrigin.End);
            file.ReadExactly(tail);
            file.Position = 0;
            // The existing repair path recovers definitions appended after the last trailer.
            if (Encoding.Latin1.GetString(tail).TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal) || file.Length > 32L * 1024 * 1024)
            {
                pdf = PdfDocument.Open(file, PdfReadOptions.Create());
                return new(file, pdf);
            }
        }
        catch (Exception) when (file.Length <= 32L * 1024 * 1024) { }
        catch { pdf?.Dispose(); file.Dispose(); throw; }
        pdf?.Dispose();
        file.Dispose();
        return FromFile(path);
    }

    public void Dispose()
    {
        _pdf?.Dispose();
        _source?.Dispose();
    }

    private string? IndexedBody(int objectNumber, bool requireDictionary)
    {
        if (!_references!.TryGetValue(objectNumber, out var reference)) return null;
        var token = _pdf!.Structure.GetObject(reference)?.Data;
        if (token is StreamToken stream) token = stream.StreamDictionary;
        if (token is null || (requireDictionary && token is not DictionaryToken)) return null;
        using var buffer = new MemoryStream();
        new TokenWriter().WriteToken(token, buffer);
        return Encoding.Latin1.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
    }

    /// <summary>Texto completo (para quem precisa varrer o arquivo inteiro).</summary>
    public string Text => _text;

    internal string? DictionaryEntry(string dictionary, string key)
    {
        var end = PdfDictionaryText.FindTopLevelKey(dictionary, key);
        if (end < 0) return null;
        var at = PdfDictionaryText.SkipWhitespace(dictionary, end);
        if (dictionary.AsSpan(at).StartsWith("<<", StringComparison.Ordinal))
            return PdfDictionaryText.ReadBalancedDictionary(dictionary, at);
        var (number, _) = PdfDictionaryText.ReadReference(dictionary, at);
        return number > 0 ? DictionaryOf(number) : null;
    }

    internal ModelBounds DefaultSignatureBox(int pageIndex, int rotation)
    {
        var page = PdfTokenNavigator.FindPage(_pdf!, pageIndex, default) ?? throw new InvalidDataException("Página da assinatura ausente.");
        var (_, crop) = PdfTokenNavigator.PageBoxes(_pdf!, page, new ModelBounds(0, 0, 612, 792));
        var width = rotation is 90 or 270 ? crop.Height : crop.Width;
        var height = rotation is 90 or 270 ? crop.Width : crop.Height;
        return ModelMatrix.DisplayToPage(crop, rotation).TransformBounds(Signatures.SignatureAppearance.DefaultDisplayBox(width, height));
    }

    public string? DictionaryOf(int objectNumber)
    {
        if (_pdf is not null) return IndexedBody(objectNumber, true);
        var at = FindObject(objectNumber);
        if (at < 0)
        {
            return null;
        }

        var open = _text.IndexOf("<<", at, StringComparison.Ordinal);

        // Um objeto pode ser um stream: "<< /Length 10 >> stream ... endstream".
        // O dicionário balanceado termina no ">>" e o stream fica fora.
        return open < 0 ? null : PdfDictionaryText.ReadBalancedDictionary(_text, open);
    }

    /// <summary>
    /// Sempre nulo: o split não precisa de conteúdo de stream, e devolver
    /// nulo é o contrato de "não é stream" que o PageTree já trata.
    /// </summary>
    public (string Dictionary, byte[] Data)? RawStreamOf(int objectNumber) => null;

    /// <summary>
    /// Texto do corpo do objeto (entre <c>obj</c> e <c>endobj</c>), ou nulo.
    /// </summary>
    /// <remarks>
    /// Um destino nomeado pode ser uma <b>referência a um array</b>
    /// (<c>/sec1 12 0 R</c> onde o objeto 12 é <c>[7 0 R /Fit]</c>). Array não
    /// tem dicionário, então <see cref="DictionaryOf"/> não serve — é aqui que
    /// o corpo inteiro faz falta.
    /// </remarks>
    public string? ObjectBodyOf(int objectNumber)
    {
        if (_pdf is not null) return IndexedBody(objectNumber, false);
        var at = FindObject(objectNumber);
        if (at < 0)
        {
            return null;
        }

        var end = _text.IndexOf("endobj", at, StringComparison.Ordinal);
        return end < 0 ? _text[at..] : _text[at..end];
    }

    /// <summary>
    /// Número do objeto <c>/Root</c> no trailer (ou no dicionário de xref
    /// stream, quando o arquivo não tem a palavra <c>trailer</c>).
    /// </summary>
    public int RootObjectNumber()
    {
        if (_pdf is not null) return checked((int)_pdf.Structure.Trailer.Root.ObjectNumber);
        var trailer = LastTrailerDictionary();
        if (trailer is null)
        {
            return 0;
        }

        var at = trailer.IndexOf("/Root", StringComparison.Ordinal);
        if (at < 0)
        {
            return 0;
        }

        var i = PdfDictionaryText.SkipWhitespace(trailer, at + "/Root".Length);
        var start = i;
        while (i < trailer.Length && char.IsAsciiDigit(trailer[i]))
        {
            i++;
        }

        return int.TryParse(
            trailer.AsSpan(start, i - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : 0;
    }

    /// <summary>Posição logo depois de <c>N 0 obj</c>, ou <c>-1</c>.</summary>
    private int FindObject(int objectNumber)
    {
        if (objectNumber <= 0)
        {
            return -1;
        }

        var marker = FormattableString.Invariant($"{objectNumber} 0 obj");
        var last = -1;
        var at = 0;

        while (true)
        {
            at = _text.IndexOf(marker, at, StringComparison.Ordinal);
            if (at < 0)
            {
                return last;
            }

            var before = at == 0 ? '\n' : _text[at - 1];
            var afterIndex = at + marker.Length;
            var after = afterIndex < _text.Length ? _text[afterIndex] : '\n';

            // "13 0 obj": o caractere antes do '3' é um dígito — não é o objeto 3.
            // Depois do marcador vem espaço ou o próprio dicionário ("3 0 obj<<").
            if (!char.IsAsciiDigit(before) && (char.IsWhiteSpace(after) || after == '<'))
            {
                last = afterIndex;
            }

            at = afterIndex;
        }
    }

    private string? LastTrailerDictionary()
    {
        var at = _text.LastIndexOf("trailer", StringComparison.Ordinal);
        if (at >= 0)
        {
            var open = _text.IndexOf("<<", at, StringComparison.Ordinal);
            return open < 0 ? null : PdfDictionaryText.ReadBalancedDictionary(_text, open);
        }

        // Arquivo com xref stream: o próprio objeto /Type /XRef carrega /Root.
        var xref = _text.LastIndexOf("/Type /XRef", StringComparison.Ordinal);
        if (xref < 0)
        {
            return null;
        }

        var xrefOpen = _text.LastIndexOf("<<", xref, StringComparison.Ordinal);
        return xrefOpen < 0 ? null : PdfDictionaryText.ReadBalancedDictionary(_text, xrefOpen);
    }
}
