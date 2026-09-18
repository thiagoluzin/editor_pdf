namespace PDFStudio.Compression;

/// <summary>
/// Os pixels de uma imagem do PDF, em RGB cru, prontos para reamostragem.
/// </summary>
/// <param name="CanRead">Se a leitura deu certo.</param>
/// <param name="Width">Largura em pixels.</param>
/// <param name="Height">Altura em pixels.</param>
/// <param name="Rgb">Pixels em RGB, 3 bytes por pixel. <c>null</c> quando recusado.</param>
/// <param name="Reason">Motivo legível da recusa.</param>
/// <remarks>
/// O comprimento de <paramref name="Rgb"/> é sempre <c>Width * Height * 3</c>:
/// é o contrato que o <see cref="ImageResampler"/> confere e recusa violar.
/// </remarks>
public sealed record ImagePixels(bool CanRead, int Width, int Height, byte[]? Rgb, string? Reason)
{
    /// <summary>Uma leitura bem-sucedida.</summary>
    public static ImagePixels Ok(int width, int height, byte[] rgb) =>
        new(true, width, height, rgb, null);

    /// <summary>Uma recusa, com o motivo que a interface vai mostrar.</summary>
    public static ImagePixels Refuse(string reason) =>
        new(false, 0, 0, null, reason);
}
