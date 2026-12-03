namespace PDFStudio.DocumentModel;

public sealed record VectorPaintSource(string StreamId, OperatorRange Range, ModelMatrix Ctm,
    ModelBounds NativeBounds, bool Filled, bool Stroked, bool HasExplicitClip, IReadOnlyList<FormInvocation> FormPath)
{
    public string? FillInk { get; init; }
    public string? StrokeInk { get; init; }
    public bool IsAxisAlignedRectangle { get; init; }
}

public sealed record VectorAppearance(double LeftOffset = 0, double BottomOffset = 0, double ScaleX = 1,
    double ScaleY = 1, ModelColor? Fill = null, ModelColor? Stroke = null, bool Deleted = false)
{
    public static VectorAppearance Original { get; } = new();
}

/// <summary>
/// Um caminho vetorial (path) de uma pagina: retangulo, linha, curva ou recorte.
/// </summary>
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
    public VectorPaintSource? Source { get; set; }
    public VectorOutline? Outline { get; set; }
    public VectorAppearance Appearance { get; set; } = VectorAppearance.Original;
    public ModelBounds EditedBounds => new(BoundingBox.Left + Appearance.LeftOffset, BoundingBox.Bottom + Appearance.BottomOffset,
        BoundingBox.Width * Appearance.ScaleX, BoundingBox.Height * Appearance.ScaleY);

    public override string ToString() =>
        $"{Id} {(IsFilled ? "fill" : string.Empty)}{(IsStroked ? "stroke" : string.Empty)}" +
        $"{(IsClipping ? "clip" : string.Empty)} n={SegmentCount} {BoundingBox}";
}

/// <summary>Editable outline in extractor coordinates (SVG y down), with its origin in displayed PDF points.</summary>
public sealed record VectorOutline(string SvgPath, ModelPoint Origin, bool EvenOdd, IReadOnlyList<double> DashArray,
    double DashPhase, int LineCap, int LineJoin);
