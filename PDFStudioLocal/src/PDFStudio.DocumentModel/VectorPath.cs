namespace PDFStudio.DocumentModel;

/// <summary>
/// Um caminho vetorial (path) de uma pagina: retangulo, linha, curva ou recorte.
/// </summary>
/// <remarks>
/// Nao guardamos os comandos individuais do path nesta sessao: a S07 precisa
/// <b>registrar</b> os caminhos relevantes (posicao, se preenche ou contorna, se
/// e recorte) para o inspetor da S09 e para a deteccao de tabela da S22. Quem
/// precisar dos comandos vai ao PdfPig de novo.
/// </remarks>
public sealed class VectorPath
{
    public required string Id { get; init; }

    public required int PageIndex { get; init; }

    /// <summary>Envelope do caminho, no espaco exibido da pagina.</summary>
    public ModelBounds BoundingBox { get; init; }

    public bool IsFilled { get; init; }

    public bool IsStroked { get; init; }

    /// <summary>Verdadeiro quando o caminho foi usado como recorte (<c>W</c>/<c>W*</c>).</summary>
    public bool IsClipping { get; init; }

    public ModelColor FillColor { get; init; } = ModelColor.Black;

    public ModelColor StrokeColor { get; init; } = ModelColor.Black;

    public double LineWidth { get; init; }

    /// <summary>Quantos subcaminhos/segmentos o caminho tem (densidade de detalhe).</summary>
    public int SegmentCount { get; init; }

    public string SourceStreamId { get; init; } = string.Empty;

    public override string ToString() =>
        $"{Id} {(IsFilled ? "fill" : string.Empty)}{(IsStroked ? "stroke" : string.Empty)}" +
        $"{(IsClipping ? "clip" : string.Empty)} n={SegmentCount} {BoundingBox}";
}
