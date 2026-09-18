using System.Globalization;
using SkiaSharp;

namespace PDFStudio.Rendering;

/// <summary>Progresso da exportação.</summary>
public sealed record PageImageExportProgress(int Current, int Total, string FileName, long BytesWritten);

/// <summary>Relatório da exportação.</summary>
public sealed record PageImageExportReport(
    string OutputDirectory,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Failures,
    bool Canceled,
    long TotalBytes,
    long EstimatedBytes,
    int Dpi)
{
    public bool Success => !Canceled && Failures.Count == 0 && Files.Count > 0;

    /// <summary>Maior arquivo gerado: o número que diz se o DPI escolhido é viável.</summary>
    public long LargestFileBytes => Files.Count == 0 ? 0 : Files
        .Select(f => new FileInfo(f).Length)
        .DefaultIfEmpty(0)
        .Max();
}

/// <summary>Opções da exportação de páginas como imagem.</summary>
/// <param name="Dpi">Resolução. 300 DPI em A4 dá 2480 × 3508 px.</param>
/// <param name="Format">PNG, JPEG ou WebP.</param>
/// <param name="Quality">Qualidade do JPEG/WebP (ignorada no PNG).</param>
/// <param name="NamePattern">Nome do arquivo; <c>{n}</c> é o número da página com zero-padding.</param>
/// <param name="WhiteBackground">
/// Compõe a página sobre branco. <b>Padrão verdadeiro</b>: PNG com fundo
/// transparente fica preto em visualizador de fundo escuro (armadilha nº 6).
/// </param>
public sealed record PageImageExportOptions(
    int Dpi = 150,
    SKEncodedImageFormat Format = SKEncodedImageFormat.Png,
    int Quality = 90,
    string NamePattern = "pagina_{n}",
    bool WhiteBackground = true);

/// <summary>
/// Exporta páginas do PDF como imagens, <b>uma página por vez</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Armadilha nº 5 da S17.</b> 500 páginas a 300 DPI são 500 × 2480 × 3508 ×
/// 4 bytes ≈ 17 GB: renderizar a lista inteira e depois codificar estoura a
/// memória. Aqui cada página é renderizada, codificada, gravada e
/// <b>descartada</b> antes da próxima — o pico é de uma página, não do
/// documento.
/// </para>
/// <para>
/// O tamanho estimado é calculado <b>antes</b> de começar
/// (<see cref="EstimateBytes"/>), que é o que permite avisar o usuário em vez
/// de travar no meio.
/// </para>
/// </remarks>
public static class PageImageExporter
{
    /// <summary>Pontos PDF por polegada: é o que transforma DPI em escala.</summary>
    public const double PointsPerInch = 72.0;

    /// <summary>
    /// Estimativa do total de bytes em memória (sem compressão), para avisar
    /// antes de começar.
    /// </summary>
    public static long EstimateBytes(IPdfDocument document, int dpi, IReadOnlyList<int> pageIndices)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(pageIndices);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);

        var scale = dpi / PointsPerInch;
        long total = 0;

        foreach (var index in pageIndices)
        {
            var size = document.GetPageSize(index);
            var width = (long)Math.Ceiling(size.Width * scale);
            var height = (long)Math.Ceiling(size.Height * scale);
            total += width * height * 4;
        }

        return total;
    }

    /// <summary>Exporta as páginas indicadas (índices zero-based).</summary>
    public static async Task<PageImageExportReport> ExportAsync(
        IPdfDocument document,
        string outputDirectory,
        IReadOnlyList<int> pageIndices,
        PageImageExportOptions options,
        IProgress<PageImageExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(pageIndices);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Dpi);

        var files = new List<string>();
        var failures = new List<string>();
        var canceled = false;
        long totalBytes = 0;

        var estimated = EstimateBytes(document, options.Dpi, pageIndices);
        Directory.CreateDirectory(outputDirectory);

        var scale = options.Dpi / PointsPerInch;
        var width = Math.Max(2, pageIndices.Count.ToString(CultureInfo.InvariantCulture).Length);
        var extension = ExtensionOf(options.Format);

        try
        {
            for (var i = 0; i < pageIndices.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var pageIndex = pageIndices[i];
                var fileName = options.NamePattern
                    .Replace("{n}", (i + 1).ToString("D" + width.ToString(CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture), StringComparison.Ordinal) + extension;

                var path = Path.Combine(outputDirectory, fileName);

                try
                {
                    // Task.Run: o render nativo é bloqueante e não pode rodar
                    // na thread da UI.
                    var bytes = await Task.Run(
                        () => RenderToBytes(document, pageIndex, scale, options, cancellationToken),
                        cancellationToken).ConfigureAwait(false);

                    await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
                    files.Add(path);
                    totalBytes += bytes.Length;

                    progress?.Report(new PageImageExportProgress(i + 1, pageIndices.Count, fileName, bytes.Length));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    failures.Add(FormattableString.Invariant(
                        $"página {pageIndex + 1}: {ex.Message}"));
                }
            }
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }

        return new PageImageExportReport(
            outputDirectory, files, failures, canceled, totalBytes, estimated, options.Dpi);
    }

    /// <summary>
    /// Renderiza, compõe sobre branco e codifica. O bitmap nunca sai daqui.
    /// </summary>
    private static byte[] RenderToBytes(
        IPdfDocument document,
        int pageIndex,
        double scale,
        PageImageExportOptions options,
        CancellationToken cancellationToken)
    {
        using var rendered = document.RenderPage(pageIndex, scale, cancellationToken);

        if (rendered is null)
        {
            throw new IOException($"o render da página {pageIndex + 1} não devolveu imagem.");
        }

        // O PDFium entrega BGRA com alfa. Sem compor sobre branco, o PNG sai
        // transparente e o JPEG interpola o alfa para preto — nos dois casos a
        // página "em branco" aparece preta no visualizador do usuário.
        if (options.WhiteBackground && rendered.AlphaType != SKAlphaType.Opaque)
        {
            var opaqueInfo = new SKImageInfo(rendered.Width, rendered.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var opaque = new SKBitmap(opaqueInfo);
            using var canvas = new SKCanvas(opaque);

            canvas.Clear(SKColors.White);

            // 1:1, sem reamostragem: o bitmap destino tem exatamente o tamanho
            // do render, então qualquer filtro só custaria tempo.
            canvas.DrawBitmap(rendered, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
            canvas.Flush();

            return Encode(opaque, options);
        }

        return Encode(rendered, options);
    }

    private static byte[] Encode(SKBitmap bitmap, PageImageExportOptions options)
    {
        using var data = bitmap.Encode(options.Format, options.Quality)
            ?? throw new IOException(
                $"não foi possível codificar a página no formato {options.Format}.");

        return data.ToArray();
    }

    private static string ExtensionOf(SKEncodedImageFormat format) => format switch
    {
        SKEncodedImageFormat.Jpeg => ".jpg",
        SKEncodedImageFormat.Webp => ".webp",
        SKEncodedImageFormat.Png => ".png",
        _ => ".png",
    };
}
