using PDFStudio.Security;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;

namespace PDFStudio.Compression;

/// <summary>
/// O resultado de preparar a reamostragem de uma imagem.
/// </summary>
/// <param name="Id">Id do objeto no modelo.</param>
/// <param name="TempPath">Arquivo temporário com a imagem reamostrada.</param>
/// <param name="Codec">Codec escolhido.</param>
/// <param name="BytesBefore">Tamanho do stream original no PDF.</param>
/// <param name="BytesAfter">Tamanho do arquivo reamostrado.</param>
/// <param name="WidthBefore">Largura original em pixels.</param>
/// <param name="HeightBefore">Altura original em pixels.</param>
/// <param name="WidthAfter">Largura depois da reamostragem.</param>
/// <param name="HeightAfter">Altura depois da reamostragem.</param>
public sealed record StagedImage(
    string Id,
    string TempPath,
    ImageCodecKind Codec,
    long BytesBefore,
    long BytesAfter,
    int WidthBefore,
    int HeightBefore,
    int WidthAfter,
    int HeightAfter);

/// <summary>
/// O que o pipeline preparou, e o que ele recusou fazer.
/// </summary>
/// <param name="Profile">Perfil pedido.</param>
/// <param name="Staged">Imagens com arquivo temporário pronto para gravar.</param>
/// <param name="Skipped">Imagens não reamostradas, cada uma com o motivo.</param>
/// <param name="TempDirectory">Diretório dos temporários (o chamador apaga).</param>
/// <param name="DuplicateGroups">
/// Candidatos a duplicação (mesmas dimensões, bits e espaço de cor). A
/// confirmação é por bytes e fica na deduplicação.
/// </param>
public sealed record CompressionStaging(
    CompressionProfile Profile,
    IReadOnlyList<StagedImage> Staged,
    IReadOnlyList<(string Id, string Motivo)> Skipped,
    string TempDirectory,
    IReadOnlyList<DuplicateImageGroup> DuplicateGroups)
{
    /// <summary>Total dos streams originais das imagens preparadas.</summary>
    public long BytesBefore => Staged.Sum(s => s.BytesBefore);

    /// <summary>Total depois da reamostragem.</summary>
    public long BytesAfter => Staged.Sum(s => s.BytesAfter);
}

/// <summary>
/// Prepara a compressão: lê os pixels, reamostra e deixa cada imagem pronta
/// para ser gravada. <b>Não grava o PDF</b> — isso é do writer da S12/S14b.
/// </summary>
public interface ICompressionPipeline
{
    /// <summary>
    /// Analisa e prepara as substituições. Marca
    /// <see cref="ImageObject.Replacement"/> de cada imagem reamostrada, que é
    /// o que o <c>EditPlanBuilder</c> coleta na hora de salvar.
    /// </summary>
    CompressionStaging Stage(
        string pdfPath,
        IReadOnlyList<PageModel> pages,
        CompressionProfile profile,
        string tempDirectory);
}

/// <inheritdoc cref="ICompressionPipeline"/>
public sealed class CompressionPipeline : ICompressionPipeline
{
    private readonly ICompressionAnalyzer _analyzer;
    private readonly IImagePixelReader _reader;
    private readonly IImageResampler _resampler;

    public CompressionPipeline()
        : this(new CompressionAnalyzer(), new ImagePixelReader(), new ImageResampler())
    {
    }

    public CompressionPipeline(
        ICompressionAnalyzer analyzer,
        IImagePixelReader reader,
        IImageResampler resampler)
    {
        _analyzer = analyzer;
        _reader = reader;
        _resampler = resampler;
    }

    /// <inheritdoc />
    public CompressionStaging Stage(
        string pdfPath,
        IReadOnlyList<PageModel> pages,
        CompressionProfile profile,
        string tempDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentNullException.ThrowIfNull(pages);

        Directory.CreateDirectory(tempDirectory);

        var plan = _analyzer.Analyze(pages, profile);
        var staged = new List<StagedImage>();
        var skipped = new List<(string, string)>();

        var porId = pages
            .SelectMany(p => p.ImageObjects)
            .ToDictionary(i => i.Id);

        using var pdfStream = File.OpenRead(pdfPath);
        using var document = PdfDocument.Open(pdfStream, PdfReadOptions.Create());

        foreach (var decision in plan.Decisions)
        {
            if (!decision.NeedsResample)
            {
                continue;
            }

            if (!porId.TryGetValue(decision.Id, out var image))
            {
                skipped.Add((decision.Id, "imagem não está mais no modelo."));
                continue;
            }

            var pixels = _reader.Read(document, image);
            if (!pixels.CanRead || pixels.Rgb is not { } rgb)
            {
                skipped.Add((decision.Id, pixels.Reason ?? "não foi possível ler os pixels."));
                continue;
            }

            var alvoW = decision.TargetWidth!.Value;
            var alvoH = decision.TargetHeight!.Value;

            // Keep = "não troque de formato", NÃO "não faça nada": reamostrar
            // sempre recodifica. O codec de destino é o que a imagem já tem.
            var codec = decision.Codec == ImageCodecKind.Keep
                ? CompressionAnalyzer.CurrentCodec(image.Filters)
                : decision.Codec;

            // Stream sem filtro conhecido (bytes crus): Flate é o caminho sem
            // perda e é sempre gravável por aqui.
            if (codec == ImageCodecKind.Keep)
            {
                codec = ImageCodecKind.Flate;
            }

            var (bytes, extension) = codec switch
            {
                ImageCodecKind.Jpeg => (_resampler.ResampleToJpeg(
                        rgb,
                        decision.WidthInSamples,
                        decision.HeightInSamples,
                        alvoW,
                        alvoH,
                        ImageResampler.DefaultJpegQuality),
                    ".jpg"),
                ImageCodecKind.Flate => (_resampler.ResampleToPng(
                        rgb,
                        decision.WidthInSamples,
                        decision.HeightInSamples,
                        alvoW,
                        alvoH),
                    ".png"),
                _ => (null, string.Empty),
            };

            if (bytes is null || bytes.Length == 0)
            {
                skipped.Add((decision.Id,
                    $"o codec {codec} não é produzido por esta versão " +
                    "(CCITT/JBIG2 não é codificado pelo SkiaSharp)."));
                continue;
            }

            var caminho = Path.Combine(tempDirectory, $"{Sanitizar(decision.Id)}{extension}");
            File.WriteAllBytes(caminho, bytes);

            // O caminho da S14b é o de troca de imagem a partir de arquivo. Em
            // vez de reabrir o writer (código de outra sessão, contrato §6.2),
            // a imagem reamostrada é materializada e entregue pelo mesmo
            // caminho já testado.
            image.Replacement = new ImageReplacement(caminho);

            staged.Add(new StagedImage(
                decision.Id,
                caminho,
                codec,
                BytesDoStream(document, image),
                bytes.Length,
                decision.WidthInSamples,
                decision.HeightInSamples,
                decision.TargetWidth!.Value,
                decision.TargetHeight!.Value));
        }

        return new CompressionStaging(
            profile, staged, skipped, tempDirectory, plan.DuplicateGroups);
    }

    /// <remarks>
    /// A conta mudou de lugar (agora é <see cref="ImageStreamBytes.Medir"/>)
    /// quando o preview da S24 passou a precisar do mesmo número: o preview não
    /// pode estimar com uma conta enquanto a gravação mede com outra.
    /// </remarks>
    private static long BytesDoStream(PdfDocument document, ImageObject image) =>
        ImageStreamBytes.Medir(document, image) ?? 0;

    private static string Sanitizar(string id) =>
        string.Concat(id.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
}
