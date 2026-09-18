namespace PDFStudio.Compression;

/// <summary>
/// O plano de compressão: o que será feito, imagem por imagem, quanto se espera
/// economizar e o que o usuário precisa saber antes de confirmar.
/// </summary>
/// <param name="Profile">Perfil pedido.</param>
/// <param name="Decisions">Uma decisão por imagem do documento.</param>
/// <param name="DuplicateGroups">
/// Grupos de imagens candidatas a deduplicação (mesmas dimensões, bits e espaço
/// de cor). A confirmação por bytes é da etapa de execução — aqui é candidatura.
/// </param>
/// <param name="Warnings">Avisos que a interface tem de mostrar antes de confirmar.</param>
public sealed record CompressionPlan(
    CompressionProfile Profile,
    IReadOnlyList<ImageCompressionDecision> Decisions,
    IReadOnlyList<DuplicateImageGroup> DuplicateGroups,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Imagens que o plano vai reamostrar.</summary>
    public IReadOnlyList<ImageCompressionDecision> ToResample =>
        Decisions.Where(d => d.NeedsResample).ToList();

    /// <summary>Total de bytes de stream conhecidos antes da compressão.</summary>
    public long KnownBytesBefore => Decisions.Sum(d => d.StreamBytes ?? 0L);

    /// <summary>
    /// Estimativa de bytes depois da reamostragem. É uma <b>estimativa</b>: o
    /// tamanho real depende do codificador, e por isso o relatório final precisa
    /// medir o arquivo gravado em vez de prometer este número.
    /// </summary>
    public long? EstimatedBytesAfter
    {
        get
        {
            long total = 0L;
            foreach (var d in Decisions)
            {
                if (d.StreamBytes is not { } before)
                    continue;

                total += d.NeedsResample && d.TargetWidth is { } w && d.TargetHeight is { } h
                    ? EstimateAfter(before, d.WidthInSamples, d.HeightInSamples, w, h)
                    : before;
            }

            return Decisions.Any(d => d.StreamBytes is not null) ? total : null;
        }
    }

    /// <summary>
    /// Razão entre área nova e área original. Pixels não são bytes (o codec
    /// importa), mas é a única estimativa honesta sem codificar a imagem.
    /// </summary>
    private static long EstimateAfter(long before, int w0, int h0, int w1, int h1)
    {
        if (w0 <= 0 || h0 <= 0)
            return before;

        var ratio = (double)(w1 * h1) / (w0 * h0);
        return (long)Math.Round(before * ratio, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// Grupo de imagens que parecem ser a mesma figura e poderiam virar um só XObject.
/// </summary>
/// <param name="WidthInSamples">Largura comum.</param>
/// <param name="HeightInSamples">Altura comum.</param>
/// <param name="BitsPerComponent">Bits por componente comum.</param>
/// <param name="ColorSpace">Espaço de cor comum.</param>
/// <param name="MemberIds">Ids das imagens do grupo.</param>
public sealed record DuplicateImageGroup(
    int WidthInSamples,
    int HeightInSamples,
    int BitsPerComponent,
    string? ColorSpace,
    IReadOnlyList<string> MemberIds);
