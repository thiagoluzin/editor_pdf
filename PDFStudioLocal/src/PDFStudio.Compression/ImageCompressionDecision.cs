namespace PDFStudio.Compression;

/// <summary>
/// A decisão tomada para <b>uma</b> imagem: o que ela é, quanto pesa (quando
/// conhecido), e o que o plano manda fazer com ela.
/// </summary>
/// <param name="Id">Id do objeto no modelo (ex.: <c>p0/i1</c>).</param>
/// <param name="PageIndex">Página (0-based) onde a imagem é desenhada.</param>
/// <param name="WidthInSamples">Largura da imagem em pixels.</param>
/// <param name="HeightInSamples">Altura da imagem em pixels.</param>
/// <param name="EffectiveDpi">Dpi efetivo: o quanto os pixels estão espalhados na página.</param>
/// <param name="BitsPerComponent">Bits por componente (1 = preto e branco).</param>
/// <param name="ColorSpace">Espaço de cor declarado, quando há.</param>
/// <param name="Filters">Filtros atuais do stream (DCTDecode, FlateDecode, ...).</param>
/// <param name="IsImageMask">Se é máscara (/ImageMask true).</param>
/// <param name="StreamBytes">Tamanho do stream, quando conhecido; <c>null</c> caso contrário.</param>
/// <param name="NeedsResample">Se a imagem deve ser reamostrada.</param>
/// <param name="TargetDpi">Dpi de destino, quando <paramref name="NeedsResample"/>.</param>
/// <param name="TargetWidth">Largura de destino em pixels, quando reamostra.</param>
/// <param name="TargetHeight">Altura de destino em pixels, quando reamostra.</param>
/// <param name="Codec">Codec de destino.</param>
/// <param name="Reason">Motivo legível: por que essa decisão.</param>
public sealed record ImageCompressionDecision(
    string Id,
    int PageIndex,
    int WidthInSamples,
    int HeightInSamples,
    double EffectiveDpi,
    int BitsPerComponent,
    string? ColorSpace,
    IReadOnlyList<string> Filters,
    bool IsImageMask,
    long? StreamBytes,
    bool NeedsResample,
    double? TargetDpi,
    int? TargetWidth,
    int? TargetHeight,
    ImageCodecKind Codec,
    string Reason);
