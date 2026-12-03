using SkiaSharp;
using BitMiracle.LibTiff.Classic;
using System.Runtime.InteropServices;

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
        if (options.ImageEncodingQuality is < 1 or > 101)
            return NormalizationResult.Fail("Qualidade de imagem inválida.");

        var frameCount = 0;
        string? warning = null;
        try
        {
            using var output = File.Create(outputPdfPath);
            var metadata = SKDocumentPdfMetadata.Default;
            metadata.EncodingQuality = options.ImageEncodingQuality;
            using var document = SKDocument.CreatePdf(output, metadata)
                ?? throw new InvalidOperationException("Falha ao iniciar o documento PDF.");
            foreach (var (bitmap, orientation, _) in ReadFrames(imagePath))
            {
                using var decoded = bitmap;
                frameCount++;

                // Alfa sobre branco ANTES de qualquer cálculo (armadilha 12):
                // PNG transparente vira fundo preto se o visualizador compor
                // sobre preto, e o ImageStreamBuilder recusa alfa de qualquer
                // forma. Aqui a composição e feita de propósito.
                using var flattened = FlattenOntoWhite(decoded);
                using var oriented = ApplyExifOrientation(flattened, orientation);

                var placement = ImagePageLayout.Compute(oriented.Width, oriented.Height, options.PageWidthPt, options.PageHeightPt, options.MarginPt);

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

            if (frameCount == 0) throw new InvalidDataException("A imagem não contém páginas.");
            document.Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or OverflowException)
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

    internal static IEnumerable<(SKBitmap Bitmap, int Orientation, (double X, double Y) Dpi)> ReadFrames(string path,
        bool readScanSize = false, (double X, double Y) dpiForOtherFormats = default)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
        {
            using var tiff = Tiff.Open(path, "r") ?? throw new InvalidDataException("Cabeçalho TIFF inválido.");
            do
            {
                var flags = tiff.GetField(TiffTag.SUBFILETYPE)?[0].ToInt() ?? 0;
                if ((flags & 5) != 0) continue; // Reduced-resolution thumbnails and transparency masks.
                int Dimension(TiffTag field) => tiff.GetField(field)?[0].ToInt() ?? 0;
                var width = Dimension(TiffTag.IMAGEWIDTH);
                var height = Dimension(TiffTag.IMAGELENGTH);
                if (width <= 0 || height <= 0) throw new InvalidDataException("Dimensões inválidas na página TIFF.");
                var orientation = tiff.GetFieldDefaulted(TiffTag.ORIENTATION)[0].ToInt();
                (double, double) dpi = default;
                if (readScanSize)
                {
                    int unit = tiff.GetFieldDefaulted(TiffTag.RESOLUTIONUNIT)?[0].ToInt() ?? 2;
                    double perInch = unit switch { 2 => 1, 3 => 2.54, _ => 0 };
                    double Dpi(TiffTag tag) => (tiff.GetField(tag)?[0].ToDouble() ?? 0) * perInch;
                    dpi = (Dpi(TiffTag.XRESOLUTION), Dpi(TiffTag.YRESOLUTION));
                }
                // Read storage rows in their original order and use the same eight EXIF transforms as JPEG.
                tiff.SetField(TiffTag.ORIENTATION, Orientation.TOPLEFT);
                var raster = new int[checked(width * height)];
                if (!tiff.ReadRGBAImageOriented(width, height, raster, Orientation.TOPLEFT, true))
                    throw new InvalidDataException("Falha ao decodificar a página TIFF.");
                var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
                try { Marshal.Copy(raster, 0, bitmap.GetPixels(), raster.Length); }
                catch { bitmap.Dispose(); throw; }
                yield return (bitmap, orientation, dpi);
            } while (tiff.ReadDirectory());
            yield break;
        }

        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Formato de imagem desconhecido ou arquivo corrompido.");
        var count = Math.Max(1, codec.FrameCount);
        for (var frame = 0; frame < count; frame++)
            yield return (DecodeFrame(codec, frame) ?? throw new InvalidDataException($"Falha ao decodificar o quadro {frame + 1} de {count}."),
                OriginToExif(codec.EncodedOrigin), dpiForOtherFormats);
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
    internal static SKBitmap FlattenOntoWhite(SKBitmap source)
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
    internal static SKBitmap ApplyExifOrientation(SKBitmap source, int orientation, bool preserveAlpha = false)
    {
        if (orientation is < 2 or > 8)
        {
            return source.Copy();
        }

        var (width, height) = ImagePageLayout.ApplyOrientation(source.Width, source.Height, orientation);
        var target = new SKBitmap(new SKImageInfo(
            width, height, SKColorType.Bgra8888, preserveAlpha ? SKAlphaType.Premul : SKAlphaType.Opaque));

        using var canvas = new SKCanvas(target);
        canvas.Clear(preserveAlpha ? SKColors.Transparent : SKColors.White);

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
