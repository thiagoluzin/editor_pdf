using PDFStudio.DocumentModel;

namespace PDFStudio.Tests.Unit.Support;

/// <summary>
/// Variantes de um <see cref="ImageObject"/> para os testes de recusa da S14b.
/// </summary>
/// <remarks>
/// <para>
/// <b>Por que existe.</b> Os campos de geometria do <see cref="ImageObject"/>
/// (<see cref="ImageObject.Range"/>, <see cref="ImageObject.MatrixRange"/>,
/// <see cref="ImageObject.Ctm"/>, ...) sao <c>init</c>-only: depois de analisado
/// nao da para "corrigir" um deles. Forjar o caso de recusa — "a imagem nao foi
/// localizada no content stream" — exige <b>reconstruir</b> o objeto, e essa
/// reconstrucao precisa de todos os campos.
/// </para>
/// <para>
/// <b>Isto forja estados que o analyzer nunca produz, e isso e o ponto.</b> Os
/// testes que usam este helper exercitam o caminho de <b>recusa</b>, que por
/// definicao so acontece quando o modelo esta inconsistente com o arquivo (o PDF
/// mudou embaixo, a analise ficou velha). Um teste que forjasse um estado
/// <i>normal</i> aqui estaria provando nada: o caminho normal tem de vir do
/// corpus ou de um PDF sintetico de verdade.
/// </para>
/// </remarks>
internal static class ImageVariants
{
    public static ImageObject With(
        ImageObject source,
        int? pageIndex = null,
        int? imageIndex = null,
        int? widthInSamples = null,
        OperatorRange? range = null,
        OperatorRange? matrixRange = null,
        ModelBounds? boundingBox = null,
        int? graphicsStateDepth = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        return new ImageObject
        {
            Id = source.Id,
            PageIndex = pageIndex ?? source.PageIndex,
            ImageIndex = imageIndex ?? source.ImageIndex,
            BoundingBox = boundingBox ?? source.BoundingBox,
            ResourceName = source.ResourceName,
            IsInline = source.IsInline,
            WidthInSamples = widthInSamples ?? source.WidthInSamples,
            HeightInSamples = source.HeightInSamples,
            BitsPerComponent = source.BitsPerComponent,
            IsImageMask = source.IsImageMask,
            Filters = source.Filters,
            ColorSpace = source.ColorSpace,
            SourceStreamId = source.SourceStreamId,
            Range = range ?? source.Range,
            MatrixRange = matrixRange ?? source.MatrixRange,
            DrawMatrix = source.DrawMatrix,
            Ctm = source.Ctm,
            GraphicsStateDepth = graphicsStateDepth ?? source.GraphicsStateDepth,
            XObjectObjectNumber = source.XObjectObjectNumber,
            InsideFormXObject = source.InsideFormXObject,
        };
    }
}
