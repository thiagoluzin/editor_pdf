using SkiaSharp;

namespace PDFStudio.Core.Merge;

/// <summary>
/// Resultado de transformar uma entrada em PDF intermediário (imagem ou texto).
/// </summary>
public sealed record NormalizationResult(int PageCount, string? FailureReason, string? Warning)
{
    public bool Failed => FailureReason is not null;

    public static NormalizationResult Fail(string reason) => new(0, reason, null);
}

/// <summary>
/// Imagem → PDF intermediário.
/// </summary>
/// <remarks>
/// <para>
/// <b>S16.</b> Gera o PDF pelo Skia (<c>SKDocument.CreatePdf</c>, medido e
/// legível pelo PdfPig) em vez de por um escrito à mão: "PDF inválido" e o
/// pior desfecho desta sessão e uma biblioteca testada e mais confiável que
/// algumas centenas de linhas novas.
/// </para>
/// <para>
/// As cinco armadilhas de imagem (10 a 15) moram todas aqui, e nenhuma se
/// resolve sozinha: DPI, EXIF, alfa sobre branco, TIFF multipágina e
/// downscale de imagem gigante.
/// </para>
/// </remarks>
public static class ImageToPdfNormalizer
{
    /// <summary>
    /// Reamostragem ao redimensionar. O SkiaSharp 4 trocou
    /// <c>SKFilterQuality</c> (obsoleto) por <c>SKSamplingOptions</c>.
    /// </summary>
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear);

    /// <summary>Ponto de origem, para os <c>DrawBitmap</c> que o usam.</summary>
    private static readonly SKPoint Origin = new(0, 0);

    /// <summary>
    /// Converte a imagem em um PDF com uma página por quadro.
    /// </summary>
    public static NormalizationResult Normalize(
        string imagePath, string outputPdfPath, MergeOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPdfPath);
        ArgumentNullException.ThrowIfNull(options);

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(imagePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NormalizationResult.Fail($"não foi possível ler o arquivo ({ex.Message})");
        }

        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
        {
            return NormalizationResult.Fail(ExplainUnsupported(imagePath));
        }

        // Armadilha 11: a orientação vem do próprio codec, que já leu o EXIF —
        // não de um parse nosso. Medido: um JPEG com orientation 6 chega aqui
        // como `RightTop`. Assim a leitura serve para qualquer formato que
        // carregue orientação, não só JPEG.
        var orientation = OriginToExif(codec.EncodedOrigin);

        // TIFF multipágina: N quadros, N páginas — nao uma (armadilha 13).
        // FrameCount vem 0 em imagem de um quadro só: o piso é 1.
        var frameCount = Math.Max(1, codec.FrameCount);
        string? warning = null;

        try
        {
            using var output = File.OpenWrite(outputPdfPath);
            using var document = SKDocument.CreatePdf(output)
                ?? throw new InvalidOperationException("SKDocument.CreatePdf devolveu nulo.");

            for (var frame = 0; frame < frameCount; frame++)
            {
                using var decoded = DecodeFrame(codec, frame)
                    ?? throw new InvalidOperationException(
                        $"não foi possível decodificar o quadro {frame + 1} de {frameCount}");

                // Alfa sobre branco ANTES de qualquer cálculo (armadilha 12):
                // PNG transparente vira fundo preto se o visualizador compor
                // sobre preto, e o ImageStreamBuilder recusa alfa de qualquer
                // forma. Aqui a composição e feita de propósito.
                using var flattened = FlattenOntoWhite(decoded);
                using var oriented = ApplyExifOrientation(flattened, orientation);

                var placement = ImagePageLayout.Compute(
                    oriented.Width, oriented.Height, options.PageWidthPt, options.PageHeightPt, options.MarginPt);

                // Downscale: 4000 px numa página que precisa de 1341 e desperdício
                // de bytes sem ganho de nitidez (armadilha 15).
                using var scaled = Resize(oriented, placement.ScaledWidth, placement.ScaledHeight);

                using var canvas = document.BeginPage(
                    (float)options.PageWidthPt, (float)options.PageHeightPt);
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(
                    scaled,
                    new SKRect((float)placement.X, (float)placement.Y,
                        (float)(placement.X + placement.Width), (float)(placement.Y + placement.Height)),
                    Sampling);
                document.EndPage();

                // O aviso e do pior quadro: se um ficou abaixo do mínimo, o
                // item inteiro merece o aviso.
                if (placement.BelowMinimum)
                {
                    warning ??= $"resolução baixa: {ImagePageLayout.DescribeDpi(placement.EffectiveDpi)} — " +
                        "a imagem foi ampliada para caber na página e pode sair ilegível";
                }
            }

            document.Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return NormalizationResult.Fail($"falha ao gerar a página ({ex.Message})");
        }

        return new NormalizationResult(frameCount, null, warning);
    }

    /// <summary>
    /// Converte a origem que o codec reportou para o número EXIF (1..8).
    /// </summary>
    private static int OriginToExif(SKEncodedOrigin origin) => origin switch
    {
        SKEncodedOrigin.TopLeft => 1,
        SKEncodedOrigin.TopRight => 2,
        SKEncodedOrigin.BottomRight => 3,
        SKEncodedOrigin.BottomLeft => 4,
        SKEncodedOrigin.LeftTop => 5,
        SKEncodedOrigin.RightTop => 6,
        SKEncodedOrigin.RightBottom => 7,
        SKEncodedOrigin.LeftBottom => 8,
        _ => 1,
    };

    /// <summary>
    /// Motivo legível quando o codec recusa a imagem.
    /// </summary>
    /// <remarks>
    /// <b>Medido em 2026-09-16:</b> o SkiaSharp desta versão <b>não decodifica
    /// TIFF</b> (`SKCodec.Create` devolve null). Em vez de uma mensagem générica
    /// de "arquivo corrompido" para um arquivo que está perfeito, o motivo diz
    /// exatamente qual é a limitação.
    /// </remarks>
    private static string ExplainUnsupported(string imagePath)
    {
        var extension = Path.GetExtension(imagePath);
        if (extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
        {
            return "TIFF não é suportado pelo decodificador desta versão";
        }

        return "não foi possível decodificar a imagem (formato não suportado ou arquivo corrompido)";
    }

    private static SKBitmap? DecodeFrame(SKCodec codec, int frame)
    {
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0)
        {
            return null;
        }

        var bitmap = new SKBitmap(new SKImageInfo(
            info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));

        var options = new SKCodecOptions(frame);
        var result = codec.GetPixels(bitmap.Info, bitmap.GetPixels(), options);
        if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput)
        {
            bitmap.Dispose();
            return null;
        }

        return bitmap;
    }

    /// <summary>
    /// Compõe a imagem sobre branco. É o que impede PNG transparente de sair
    /// com fundo preto (armadilha 12).
    /// </summary>
    private static SKBitmap FlattenOntoWhite(SKBitmap source)
    {
        if (source.AlphaType == SKAlphaType.Opaque)
        {
            return source.Copy();
        }

        var target = new SKBitmap(new SKImageInfo(
            source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));

        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(source, Origin, Sampling);
        canvas.Flush();

        return target;
    }

    /// <summary>
    /// Gira/espelha conforme a orientação EXIF.
    /// </summary>
    private static SKBitmap ApplyExifOrientation(SKBitmap source, int orientation)
    {
        if (orientation is < 2 or > 8)
        {
            return source.Copy();
        }

        var (width, height) = ImagePageLayout.ApplyOrientation(source.Width, source.Height, orientation);
        var target = new SKBitmap(new SKImageInfo(
            width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));

        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.White);

        // Cada orientação e uma matriz. O centro e o pivô: girar em torno da
        // origem mandaria a imagem para fora da página.
        canvas.Translate(width / 2f, height / 2f);
        switch (orientation)
        {
            case 2: canvas.Scale(-1, 1); break;                 // espelha horizontal
            case 3: canvas.RotateDegrees(180); break;           // 180°
            case 4: canvas.Scale(1, -1); break;                 // espelha vertical
            case 5: canvas.RotateDegrees(270); canvas.Scale(-1, 1); break;
            case 6: canvas.RotateDegrees(90); break;            // 90° horário
            case 7: canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case 8: canvas.RotateDegrees(270); break;           // 90° anti-horário
        }

        canvas.Translate(-source.Width / 2f, -source.Height / 2f);
        canvas.DrawBitmap(source, Origin, Sampling);
        canvas.Flush();

        return target;
    }

    /// <summary>
    /// Reduz a imagem ao tamanho necessário para o DPI alvo. Nunca amplia.
    /// </summary>
    private static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        if (width >= source.Width && height >= source.Height)
        {
            return source.Copy();
        }

        var target = new SKBitmap(new SKImageInfo(
            width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));

        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(
            source,
            new SKRect(0, 0, source.Width, source.Height),
            new SKRect(0, 0, width, height),
            Sampling);
        canvas.Flush();

        return target;
    }
}
