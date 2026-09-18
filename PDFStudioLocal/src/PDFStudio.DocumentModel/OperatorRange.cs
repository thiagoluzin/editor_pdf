using System.Globalization;

namespace PDFStudio.DocumentModel;

/// <summary>
/// Intervalo de bytes <c>[Start, End)</c> de um operador dentro do content
/// stream <b>ja decodificado</b> identificado por
/// <see cref="TextObject.SourceStreamId"/>.
/// </summary>
/// <remarks>
/// <para>
/// O intervalo cobre os <b>operandos e o operador</b> (por exemplo, do
/// <c>(</c> de <c>(Total) Tj</c> ate o fim do <c>Tj</c>), porque e exatamente
/// isso que a S12 precisa substituir para trocar o texto sem tocar em mais nada.
/// </para>
/// <para>
/// Os deslocamentos sao do stream <b>decodificado</b> (apos FlateDecode etc.).
/// Nao sao offsets do arquivo: a S12 vai reescrever o stream, nao o arquivo
/// comprimido, e e por isso que esta escolha esta documentada aqui.
/// </para>
/// </remarks>
public readonly record struct OperatorRange(long Start, long End)
{
    /// <summary>Intervalo vazio — usado quando o operador nao foi localizado.</summary>
    public static OperatorRange Empty => new(-1, -1);

    public long Length => End - Start;

    public bool IsValid => Start >= 0 && End >= Start;

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"[{Start}..{End})");
}
