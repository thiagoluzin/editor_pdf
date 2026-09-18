namespace PDFStudio.Core.Pdf;

/// <summary>
/// Transformacao unica entre pontos PDF e pixels de dispositivo.
/// </summary>
/// <remarks>
/// <para>
/// E o <b>unico lugar</b> do codigo que conhece a formula de rotacao. Quem
/// precisa de coordenadas tem que vir aqui — conversao espalhada quebra a
/// alinhamento entre render e highlight em uma linha e e o pior bug possivel
/// num viewer de PDF.
/// </para>
/// <para>
/// O PDFium devolve a pagina como ela aparece: o tamanho ja vem com a rotacao
/// aplicada, e o render aplicado ao bitmap tambem. Por isso esta classe opera
/// em <i>duas</i> representacoes da pagina: o tamanho <b>sem rotacao</b>
/// (<c>WidthPt</c>/<c>HeightPt</c>, que vem do MediaBox) e o tamanho
/// <b>com rotacao</b> (PixelWidth/PixelHeight). Os pontos nao-rotacionados
/// entram e saem no espaco do MediaBox; os pixels saem no espaco do bitmap
/// renderizado.
/// </para>
/// <para>
/// O PDFium devolve o tamanho da pagina <b>ja com a rotacao aplicada</b>
/// (medido na S06: uma A4 com <c>/Rotate 90</c> vem 841,9 x 595,3), e o
/// PdfPig devolve o texto nesse mesmo espaco. Quem consumir os dois juntos
/// usa rotacao 0 sobre o tamanho exibido — girar de novo desalinha tudo.
/// </para>
/// </remarks>
public readonly record struct PageGeometry
{
    public PageGeometry(double widthPt, double heightPt, int rotation, double scale)
    {
        if (widthPt <= 0 || heightPt <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(widthPt), $"A pagina deve ter tamanho positivo (recebido {widthPt}x{heightPt}).");
        }

        if (scale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "A escala deve ser positiva.");
        }

        WidthPt = widthPt;
        HeightPt = heightPt;
        Rotation = NormalizeRotation(rotation);
        Scale = scale;
    }

    /// <summary>Largura da pagina em pontos PDF (MediaBox, sem rotacao).</summary>
    public double WidthPt { get; }

    /// <summary>Altura da pagina em pontos PDF (MediaBox, sem rotacao).</summary>
    public double HeightPt { get; }

    /// <summary>Rotacao em graus: 0, 90, 180 ou 270.</summary>
    public int Rotation { get; }

    /// <summary>Fator de escala aplicado (zoom do usuario vezes DPI do monitor).</summary>
    public double Scale { get; }

    /// <summary>Largura do bitmap renderizado, em pixels.</summary>
    public double PixelWidth => Rotation is 90 or 270 ? HeightPt * Scale : WidthPt * Scale;

    /// <summary>Altura do bitmap renderizado, em pixels.</summary>
    public double PixelHeight => Rotation is 90 or 270 ? WidthPt * Scale : HeightPt * Scale;

    /// <summary>
    /// Converte um ponto PDF (origem inferior-esquerdo, Y para cima, espaco do
    /// MediaBox) em pixel de dispositivo (origem superior-esquerdo, Y para
    /// baixo, espaco do bitmap renderizado).
    /// </summary>
    public PdfPoint ToPixels(double xPt, double yPt) => Rotation switch
    {
        0 => new PdfPoint(xPt * Scale, (HeightPt - yPt) * Scale),
        90 => new PdfPoint(yPt * Scale, xPt * Scale),
        180 => new PdfPoint((WidthPt - xPt) * Scale, yPt * Scale),
        270 => new PdfPoint((HeightPt - yPt) * Scale, (WidthPt - xPt) * Scale),
        _ => throw new InvalidOperationException(
            $"Rotacao invalida apos normalizacao: {Rotation}."),
    };

    /// <summary>Inversa de <see cref="ToPixels"/>.</summary>
    public PdfPoint ToPoints(double xPx, double yPx) => Rotation switch
    {
        0 => new PdfPoint(xPx / Scale, HeightPt - yPx / Scale),
        90 => new PdfPoint(yPx / Scale, xPx / Scale),
        180 => new PdfPoint(WidthPt - xPx / Scale, yPx / Scale),
        270 => new PdfPoint(WidthPt - yPx / Scale, HeightPt - xPx / Scale),
        _ => throw new InvalidOperationException(
            $"Rotacao invalida apos normalizacao: {Rotation}."),
    };

    /// <summary>Transforma um retangulo.</summary>
    public PdfRect ToPixels(PdfRect rect)
    {
        var a = ToPixels(rect.Left, rect.Bottom);
        var b = ToPixels(rect.Right, rect.Top);
        return PdfRect.FromEdges(a.X, a.Y, b.X, b.Y);
    }

    /// <summary>Inversa de <see cref="ToPixels(PdfRect)"/>.</summary>
    public PdfRect ToPoints(PdfRect rect)
    {
        var a = ToPoints(rect.Left, rect.Top);
        var b = ToPoints(rect.Right, rect.Bottom);
        return PdfRect.FromEdges(a.X, a.Y, b.X, b.Y);
    }

    private static int NormalizeRotation(int rotation)
    {
        var normalized = ((rotation % 360) + 360) % 360;
        return normalized switch
        {
            0 or 90 or 180 or 270 => normalized,
            _ => throw new ArgumentOutOfRangeException(
                nameof(rotation), rotation, "Rotacao deve ser 0, 90, 180 ou 270."),
        };
    }
}