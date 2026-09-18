using PDFStudio.DocumentModel;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PDFStudio.Compression;

/// <summary>
/// Lê os pixels de uma imagem do PDF. É a ponte entre o arquivo e o
/// <see cref="ImageResampler"/>: sem ela não há reamostragem de verdade.
/// </summary>
public interface IImagePixelReader
{
    /// <summary>Abre o documento, lê e fecha.</summary>
    ImagePixels Read(string pdfPath, ImageObject image);

    /// <summary>Lê de um documento já aberto (evita reabrir por imagem).</summary>
    ImagePixels Read(PdfDocument document, ImageObject image);
}

/// <inheritdoc cref="IImagePixelReader"/>
public sealed class ImagePixelReader : IImagePixelReader
{
    private const string DctFilter = "DCTDecode";
    private const string JpxFilter = "JPXDecode";

    /// <inheritdoc />
    public ImagePixels Read(string pdfPath, ImageObject image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentNullException.ThrowIfNull(image);

        using var document = PdfDocument.Open(pdfPath);
        return Read(document, image);
    }

    /// <inheritdoc />
    public ImagePixels Read(PdfDocument document, ImageObject image)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(image);

        // As guardas abaixo espelham as do ImageExtractor (S14b) e existem pela
        // mesma razão: a correlação é posicional (`images[ImageIndex]`) e um
        // `ImageIndex` com valor padrão aponta para OUTRA imagem da página.
        // Reamostrar a imagem errada é pior que recusar — o arquivo sairia
        // menor e com o conteúdo trocado, sem erro algum.
        if (image.IsInserted)
        {
            return ImagePixels.Refuse(
                "o bloco novo ainda não está no arquivo: salve o documento antes de comprimir.");
        }

        if (image.PageIndex < 0 || image.PageIndex >= document.NumberOfPages)
        {
            return ImagePixels.Refuse($"página {image.PageIndex} não existe no documento.");
        }

        var images = document.GetPage(image.PageIndex + 1).GetImages().ToList();

        if (image.ImageIndex < 0 || image.ImageIndex >= images.Count)
        {
            return ImagePixels.Refuse(
                "a imagem não foi encontrada na página (o arquivo mudou desde a análise?).");
        }

        var source = images[image.ImageIndex];

        if (source.WidthInSamples != image.WidthInSamples
            || source.HeightInSamples != image.HeightInSamples)
        {
            return ImagePixels.Refuse(
                $"a imagem na página ({source.WidthInSamples}x{source.HeightInSamples}) " +
                $"não é a do modelo ({image.WidthInSamples}x{image.HeightInSamples}).");
        }

        if (image.Filters.Any(f => string.Equals(f, JpxFilter, StringComparison.OrdinalIgnoreCase)))
        {
            return ImagePixels.Refuse("JPEG 2000 (/JPXDecode) não é lido nesta versão.");
        }

        // O PdfPig entrega a imagem já decodificada: bytes crus de JPEG quando o
        // filtro é DCTDecode (reamostrar o JPEG exige decodificar de qualquer
        // forma), ou um PNG montado por ele nos demais casos. Montar Flate,
        // CCITT e Indexed à mão seria reimplementar o leitor.
        var isJpeg = image.Filters.Any(f => string.Equals(f, DctFilter, StringComparison.OrdinalIgnoreCase));
        byte[] encoded;

        if (isJpeg)
        {
            encoded = source.RawMemory.ToArray();
        }
        else if (!source.TryGetPng(out var png) || png.Length == 0)
        {
            return ImagePixels.Refuse(
                $"o leitor não conseguiu decodificar esta imagem (filtros: {string.Join(", ", image.Filters)}).");
        }
        else
        {
            encoded = png;
        }

        using var bitmap = SKBitmap.Decode(encoded);
        if (bitmap is null)
        {
            return ImagePixels.Refuse("os bytes da imagem não decodificaram em nenhum formato conhecido.");
        }

        if (bitmap.Width != image.WidthInSamples || bitmap.Height != image.HeightInSamples)
        {
            return ImagePixels.Refuse(
                $"a imagem decodificada tem {bitmap.Width}x{bitmap.Height} e o modelo declara " +
                $"{image.WidthInSamples}x{image.HeightInSamples}: reamostrar assim inventaria pixel.");
        }

        return ImagePixels.Ok(bitmap.Width, bitmap.Height, ToRgb(bitmap));
    }

    /// <summary>
    /// Converte o bitmap para RGB cru usando <see cref="SKBitmap.GetPixel"/>.
    /// </summary>
    /// <remarks>
    /// <b>De propósito, não é o caminho rápido.</b> <c>GetPixel</c> devolve um
    /// <see cref="SKColor"/> com canais <b>nomeados</b>, imune à ordem de bytes
    /// do buffer — e a ordem do buffer já enganou este projeto três vezes
    /// (S11b, S19, S20: <c>Bgra8888</c> é B,G,R,A, e ler o byte 0 como vermelho
    /// troca os canais em silêncio). Varrer o buffer com ponteiro seria mais
    /// rápido e reproduziria exatamente esse defeito.
    /// </remarks>
    private static byte[] ToRgb(SKBitmap bitmap)
    {
        var rgb = new byte[bitmap.Width * bitmap.Height * 3];

        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var color = bitmap.GetPixel(x, y);
                var i = ((y * bitmap.Width) + x) * 3;
                rgb[i + 0] = color.Red;
                rgb[i + 1] = color.Green;
                rgb[i + 2] = color.Blue;
            }
        }

        return rgb;
    }
}
