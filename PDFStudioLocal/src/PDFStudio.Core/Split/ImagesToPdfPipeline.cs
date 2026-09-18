using PDFStudio.Core.Merge;

namespace PDFStudio.Core.Split;

/// <summary>
/// Imagens → PDF, reusando <b>o mesmo</b> pipeline do merge (S16).
/// </summary>
/// <remarks>
/// <b>Armadilha nº 15 da S17.</b> A normalização de imagem (EXIF orientation,
/// DPI alvo, alfa sobre branco, TIFF multipágina) já existe na S16 e é o tipo
/// de lógica que, duplicada, garante que as duas cópias divirjam: a foto sai
/// girada num lugar e deitada no outro. Aqui não há uma segunda
/// implementação — há uma chamada ao <see cref="IMergePipeline"/>, que é o
/// mesmo objeto que a tela CRIAR PDF usa.
/// <para>
/// Isso é verificável por <b>chamada</b>, não por semelhança de código: o
/// teste constrói o pipeline com um <see cref="IMergePipeline"/> espião e
/// confere que as imagens passaram por ele.
/// </para>
/// </remarks>
public sealed class ImagesToPdfPipeline
{
    private readonly IMergePipeline _merge;

    public ImagesToPdfPipeline(IMergePipeline merge)
    {
        ArgumentNullException.ThrowIfNull(merge);
        _merge = merge;
    }

    /// <summary>
    /// Gera um PDF com uma página por imagem, na ordem da lista.
    /// </summary>
    public Task<MergeReport> RunAsync(
        IReadOnlyList<string> imagePaths,
        string outputPath,
        MergeOptions options,
        IProgress<MergeProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imagePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(options);

        var items = imagePaths
            .Select(path => new MergeItem { Path = path, Kind = MergeItem.Classify(path) })
            .ToList();

        return _merge.RunAsync(items, outputPath, options, progress, cancellationToken);
    }
}
