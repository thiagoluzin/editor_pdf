namespace PDFStudio.Compression;

/// <summary>
/// Perfis de compressão oferecidos ao usuário, em ordem crescente de agressividade.
/// </summary>
public enum CompressionProfile
{
    /// <summary>
    /// Otimização estrutural: object streams, remoção de objetos não utilizados,
    /// sem tocar em um pixel de imagem. Nunca degrada.
    /// </summary>
    Lossless,

    /// <summary>Imagens reamostradas até ~300 DPI.</summary>
    HighQuality,

    /// <summary>Imagens reamostradas até ~200 DPI.</summary>
    Balanced,

    /// <summary>Imagens reamostradas até ~150 DPI.</summary>
    Compact,

    /// <summary>Máxima redução: ~100 DPI. Degrada visivelmente — exige aviso.</summary>
    Extreme,
}

/// <summary>
/// Codec de destino escolhido para uma imagem.
/// </summary>
public enum ImageCodecKind
{
    /// <summary>Manter o codec atual: a imagem já está bem servida.</summary>
    Keep,

    /// <summary>JPEG: foto, contínuo, muitas cores. Com perda.</summary>
    Jpeg,

    /// <summary>CCITT (fax): preto e branco, 1 bit por componente. Sem perda.</summary>
    Ccitt,

    /// <summary>Flate (PNG-like): desenho, poucas cores, índice. Sem perda.</summary>
    Flate,
}

/// <summary>
/// O alvo de cada perfil. <see cref="CompressionProfile.Lossless"/> não tem alvo
/// de dpi justamente porque <b>nunca</b> reamostra — ei-loa é a única forma de
/// garantir o critério "perfil sem perda nunca degrada imagem".
/// </summary>
public static class CompressionProfiles
{
    /// <summary>
    /// Dpi alvo do perfil, ou <c>null</c> quando o perfil não reamostra.
    /// </summary>
    public static double? TargetDpi(this CompressionProfile profile) => profile switch
    {
        CompressionProfile.Lossless => null,
        CompressionProfile.HighQuality => 300d,
        CompressionProfile.Balanced => 200d,
        CompressionProfile.Compact => 150d,
        CompressionProfile.Extreme => 100d,
        _ => null,
    };

    /// <summary>Se o perfil pode reamostrar pixels.</summary>
    public static bool Reamostra(this CompressionProfile profile) =>
        profile.TargetDpi() is not null;

    /// <summary>
    /// Se o perfil degrada a qualidade a ponto de exigir aviso explícito ao usuário.
    /// </summary>
    public static bool ExigeAviso(this CompressionProfile profile) =>
        profile is CompressionProfile.Extreme;
}
