namespace PDFStudio.Core.Merge;

/// <summary>
/// Opções do merge escolhidas na tela CRIAR PDF.
/// </summary>
/// <remarks>
/// <b>Armadilha nº 5 da S16.</b> O tamanho de página tem<b>padrão
/// declarado</b>: A4 para o que o pipeline gera. Deixar "o que der" faria o
/// comportamento depender da ordem dos arquivos — o pior tipo de acidente.
/// </remarks>
public sealed record MergeOptions
{
    public bool Compact { get; init; }
    public bool Archival { get; init; }
    /// <summary>JPEG de 1 a 100 ou 101 para codificação sem perda dos pixels normalizados.</summary>
    public int ImageEncodingQuality { get; init; } = 101;
    /// <summary>Largura da página gerada, em pontos. Padrão A4.</summary>
    public double PageWidthPt { get; init; } = ImagePageLayout.A4WidthPt;

    /// <summary>Altura da página gerada, em pontos. Padrão A4.</summary>
    public double PageHeightPt { get; init; } = ImagePageLayout.A4HeightPt;

    /// <summary>Margem da página gerada, em pontos.</summary>
    public double MarginPt { get; init; } = ImagePageLayout.DefaultMarginPt;

    public static MergeOptions A4 { get; } = new();

    /// <summary>Carta (216 × 279 mm) em pontos.</summary>
    public static MergeOptions Letter { get; } = new()
    {
        PageWidthPt = 612.0,
        PageHeightPt = 792.0,
    };
}
