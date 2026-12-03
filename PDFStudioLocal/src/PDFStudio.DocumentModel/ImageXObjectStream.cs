namespace PDFStudio.Core.Editing;

/// <summary>
/// Uma imagem pronta para virar XObject <c>/Image</c> no PDF.
/// </summary>
/// <param name="CanApply">Falso quando a origem nao pode ser convertida com seguranca.</param>
/// <param name="Warning">Motivo legivel da recusa.</param>
/// <param name="Data">Bytes do stream (ja no filtro declarado).</param>
/// <param name="Dictionary">
/// Dicionario do XObject <b>sem</b> <c>/Length</c> — quem grava acrescenta, porque
/// so ele sabe o tamanho final e a posicao do objeto no arquivo.
/// </param>
/// <param name="Width">Largura em amostras.</param>
/// <param name="Height">Altura em amostras.</param>
/// <param name="ColorSpace">Espaco de cor declarado no dicionario.</param>
/// <param name="FilterName">
/// Filtro declarado (<c>DCTDecode</c>, <c>FlateDecode</c>). Vai separado do
/// dicionario porque quem <b>troca</b> uma imagem precisa remover as chaves
/// ligadas aos pixels da imagem antiga e reinserir as novas — e para isso
/// precisa dos valores como texto, nao de um dicionario ja montado.
/// </param>
public sealed record ImageXObjectStream(
    bool CanApply,
    string? Warning,
    byte[] Data,
    string Dictionary,
    int Width,
    int Height,
    string ColorSpace,
    string FilterName)
{
    public byte[]? CompressedAlpha { get; init; }
    /// <summary>Recusa sem bytes.</summary>
    public static ImageXObjectStream Refuse(string reason) =>
        new(false, reason, [], string.Empty, 0, 0, string.Empty, string.Empty);
}
