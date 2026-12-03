using System.Text;
using SkiaSharp;
using PDFStudio.DocumentModel;

[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(PDFStudio.Core.Editing.ImageXObjectStream))]

namespace PDFStudio.Core.Editing;

/// <summary>
/// Converte um arquivo de imagem num XObject <c>/Image</c> do PDF.
/// </summary>
/// <remarks>
/// <para>
/// <b>JPEG sem rotação entra cru.</b> Um JPEG e um <c>/DCTDecode</c> valido: os bytes do
/// arquivo vao inteiros para o stream, sem decodificar nem recodificar. Alem de
/// ser o unico caminho sem perda, e o que mantem o arquivo pequeno — uma foto
/// recodificada como Flate multiplicaria o tamanho por varias vezes.
/// </para>
/// <para>
/// <b>O resto vira amostras cruas + <c>/FlateDecode</c>.</b> Desenho, logo e
/// captura de tela comprimem muito bem sem perda, e e o que o contrato chama de
/// "PNG/Flate para desenho".
/// </para>
/// <para>
/// <b>O que esta versao recusa, e por que.</b> Cada recusa aqui e um caso em
/// que gravar seria <i>chute</i>, nao conversao:
/// </para>
/// <list type="bullet">
///   <item>JPEG CMYK — exige <c>/Decode</c> invertendo quatro canais, e o
///   marcador APP14 da Adobe muda qual inversao se aplica.</item>
///   <item>16 bits por componente e espacos de cor indexados.</item>
/// </list>
/// </remarks>
public static class ImageStreamBuilder
{
    /// <summary>
    /// Monta o XObject a partir de um arquivo. Nunca lanca por conteudo ruim:
    /// devolve um plano recusado com motivo.
    /// </summary>
    public static ImageXObjectStream Build(string sourceFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);

        if (!File.Exists(sourceFilePath))
        {
            return ImageXObjectStream.Refuse($"o arquivo '{sourceFilePath}' nao existe.");
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(sourceFilePath);
        }
        catch (IOException ex)
        {
            return ImageXObjectStream.Refuse($"nao foi possivel ler '{sourceFilePath}': {ex.Message}");
        }

        if (bytes.Length == 0)
        {
            return ImageXObjectStream.Refuse($"'{Path.GetFileName(sourceFilePath)}' esta vazio.");
        }

        return BuildFromBytes(bytes, Path.GetFileName(sourceFilePath));
    }

    /// <summary>
    /// Monta o XObject a partir de <b>bytes de arquivo de imagem</b> em memória.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que existe (S20).</b> A edição de página escaneada produz os pixels
    /// numa matriz na memória — não há arquivo. Codificar um PNG em disco só para
    /// ler de volta seria trabalho e um arquivo temporário para nada; o que a
    /// sessão precisa é do caminho de conversão, não do disco.
    /// </para>
    /// <para>
    /// <b>O veredito é o mesmo do caminho por arquivo.</b> A detecção de JPEG,
    /// a leitura dos canais de cor e transparência e a montagem do dicionário são as mesmas
    /// funções — a diferença é só de onde os bytes vieram.
    /// </para>
    /// </remarks>
    /// <param name="bytes">Conteúdo do arquivo (JPEG, PNG, ...).</param>
    /// <param name="fileName">Nome para as mensagens de recusa.</param>
    public static ImageXObjectStream BuildFromBytes(byte[] bytes, string fileName)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        if (bytes.Length == 0)
        {
            return ImageXObjectStream.Refuse($"'{fileName}' esta vazio.");
        }

        // A ordem importa: um JPEG tambem e um arquivo "decodificavel" pelo Skia,
        // e decodifica-lo perderia a qualidade que o caminho /DCTDecode preserva.
        var jpeg = JpegHeader.Parse(bytes);
        return jpeg.IsValid
            ? BuildFromJpeg(bytes, jpeg, fileName)
            : BuildFromRaster(bytes, fileName);
    }

    /// <summary>
    /// Monta o XObject a partir de amostras <b>RGB cruas</b> (3 bytes por pixel).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Por que este caminho existe e nao um PNG no meio (S20).</b> A
    /// reconstrução da região entrega a imagem como amostras na memória. Passar
    /// por um PNG seria uma codificação <i>sem perda</i> — ou seja, uma volta
    /// completa de codificação e decodificação para chegar exatamente aos mesmos
    /// bytes, gastando tempo e memória num scan de 2500×3300. O que não se pode
    /// pular é a montagem do dicionário, e ela é a mesma função
    /// (<see cref="FromRgb"/>).
    /// </para>
    /// <para>
    /// <b>A ordem é RGB, e é o chamador que garante.</b> É a ordem do
    /// <c>/DeviceRGB</c> do PDF. Trocar R e B aqui não estoura nada: o arquivo
    /// abre, a imagem aparece, e as cores estão invertidas — por isso a conversão
    /// fica num lugar só, com o comentário no lugar onde os bytes são lidos.
    /// </para>
    /// </remarks>
    /// <param name="rgb">Amostras em RGB, <c>largura × altura × 3</c> bytes.</param>
    /// <param name="width">Largura em amostras.</param>
    /// <param name="height">Altura em amostras.</param>
    public static ImageXObjectStream BuildFromRgb(ReadOnlySpan<byte> rgb, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return ImageXObjectStream.Refuse(
                $"Dimensoes invalidas para o XObject ({width}x{height}).");
        }

        var esperado = (long)width * height * 3;
        if (rgb.Length != esperado)
        {
            return ImageXObjectStream.Refuse(
                $"A imagem tem {rgb.Length} bytes e {width}x{height} amostras RGB exigem {esperado}.");
        }

        return FromRgb(rgb.ToArray(), width, height, "regiao da pagina");
    }

    private static ImageXObjectStream BuildFromJpeg(byte[] bytes, JpegHeader jpeg, string fileName)
    {
        if (jpeg.IsCmyk)
        {
            return ImageXObjectStream.Refuse(
                $"'{fileName}' e um JPEG CMYK (4 componentes): o PDF exige /Decode " +
                "invertendo os canais e o marcador Adobe muda a inversao — recusado em vez de chutar.");
        }

        if (jpeg.Precision != 8)
        {
            return ImageXObjectStream.Refuse(
                $"'{fileName}' tem {jpeg.Precision} bits por componente; so 8 e suportado.");
        }

        if (jpeg.IsOriented)
        {
            var converted = BuildFromRaster(bytes, fileName, jpeg.ExifOrientation);
            return converted.CanApply ? converted : ImageXObjectStream.Refuse(
                $"EXIF Orientation={jpeg.ExifOrientation}: {converted.Warning}");
        }

        if (jpeg.ComponentCount is not (1 or 3))
        {
            return ImageXObjectStream.Refuse(
                $"'{fileName}' tem {jpeg.ComponentCount} componentes; so cinza (1) e RGB (3).");
        }

        var dictionary = new StringBuilder()
            .Append("<< /Type /XObject /Subtype /Image")
            .Append(" /Width ").Append(jpeg.Width)
            .Append(" /Height ").Append(jpeg.Height)
            .Append(" /ColorSpace /").Append(jpeg.ColorSpaceName)
            .Append(" /BitsPerComponent 8")
            .Append(" /Filter /DCTDecode >>")
            .ToString();

        return new ImageXObjectStream(
            true, null, bytes, dictionary, jpeg.Width, jpeg.Height, jpeg.ColorSpaceName!, "DCTDecode");
    }

    private static ImageXObjectStream BuildFromRaster(byte[] bytes, string fileName, int orientation = 1)
    {
        SKBitmap? decoded = null;
        try
        {
            using var input = new MemoryStream(bytes, false);
            using var codec = SKCodec.Create(input);
            if (codec is not null)
            {
                var info = codec.Info;
                if ((long)info.Width * info.Height > int.MaxValue / 4)
                    return ImageXObjectStream.Refuse($"'{fileName}' excede o tamanho de imagem suportado.");
                // PDF stores unassociated RGB with a separate opacity plane.
                var alpha = info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
                decoded = SKBitmap.Decode(codec, new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, alpha));
            }
        }
        catch (Exception ex)
        {
            return ImageXObjectStream.Refuse($"'{fileName}' nao pode ser decodificado: {ex.Message}");
        }

        using (decoded)
        {
            if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0)
            {
                return ImageXObjectStream.Refuse(
                    $"'{fileName}' nao e um formato de imagem suportado (nem JPEG, nem raster legivel).");
            }

            if (decoded.Info.BitsPerPixel != 32 && decoded.Info.BitsPerPixel != 24
                && decoded.Info.BitsPerPixel != 8)
            {
                return ImageXObjectStream.Refuse(
                    $"'{fileName}' tem {decoded.Info.BitsPerPixel} bits por pixel; so 8 por componente.");
            }

            using var rotated = orientation is >= 2 and <= 8 ? Merge.ImageToPdfNormalizer.ApplyExifOrientation(decoded, orientation) : null;
            var pixels = rotated ?? decoded;
            var width = pixels.Width;
            var height = pixels.Height;

            // Bgra8888 e a unica ordem de bytes que o Skia documenta de forma
            // estavel (B, G, R, A) — foi a armadilha de medicao da S11b. Copiar
            // para ela e reordenar e mais seguro que adivinhar o layout de
            // Rgb888x, que varia por plataforma.
            var source = pixels.GetPixelSpan();
            var rgb = new byte[width * height * 3];
            var alpha = pixels.AlphaType == SKAlphaType.Opaque ? null : new byte[width * height];
            for (int i = 0, j = 0; i < source.Length; i += 4, j += 3)
            {
                rgb[j] = source[i + 2];
                rgb[j + 1] = source[i + 1];
                rgb[j + 2] = source[i];
                if (alpha is not null) alpha[i / 4] = source[i + 3];
            }

            var stream = FromRgb(rgb, width, height, fileName);
            return alpha is not null && alpha.AsSpan().IndexOfAnyExcept((byte)255) >= 0
                ? stream with { CompressedAlpha = Deflate(alpha) } : stream;
        }
    }

    /// <summary>
    /// Amostras RGB → objeto de stream <c>/FlateDecode</c> (sem perda).
    /// </summary>
    /// <remarks>
    /// <b>Por que sem perda, e nao JPEG.</b> Um scan reencodado em JPEG mudaria
    /// os pixels <i>fora</i> da região editada — JPEG e lossy, e o bloco de 8×8
    /// que encosta na região arrasta o defeito para a vizinhança. A Definição de
    /// pronto exige o resto da imagem <b>idêntico</b>, e só um filtro sem perda
    /// entrega isso. O preço é o tamanho do arquivo (um scan em JPEG cresce
    /// bastante ao virar Flate) — está registrado em <c>SESSOES/PENDENCIAS.md</c>.
    /// </remarks>
    private static ImageXObjectStream FromRgb(byte[] rgb, int width, int height, string fileName) =>
        FromSamples(rgb, width, height, fileName, PdfDeviceColorSpace.DeviceRGB);

    public static ImageXObjectStream ConvertBgra(byte[] bgra, int width, int height, PdfDeviceColorSpace space)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        int count = checked(width * height);
        if (bgra.Length != checked(count * 4)) throw new ArgumentException("Tamanho de imagem inválido.", nameof(bgra));
        int components = space switch { PdfDeviceColorSpace.DeviceGray => 1, PdfDeviceColorSpace.DeviceRGB => 3,
            PdfDeviceColorSpace.DeviceCMYK => 4, _ => throw new ArgumentOutOfRangeException(nameof(space)) };
        var samples = new byte[checked(count * components)];
        byte[]? alpha = null;
        for (int i = 0, p = 0; i < count; i++)
        {
            int j = i * 4;
            var color = new ModelColor(bgra[j + 3], bgra[j + 2], bgra[j + 1], bgra[j]);
            if (color.A != 255 && alpha == null) { alpha = new byte[count]; Array.Fill(alpha, (byte)255, 0, i); }
            if (alpha != null) alpha[i] = color.A;
            switch (space)
            {
                case PdfDeviceColorSpace.DeviceGray: samples[p++] = color.ToGray().R; break;
                case PdfDeviceColorSpace.DeviceRGB: samples[p++] = color.R; samples[p++] = color.G; samples[p++] = color.B; break;
                case PdfDeviceColorSpace.DeviceCMYK:
                    var (c, m, y, k) = color.DeviceCmyk();
                    samples[p++] = (byte)Math.Round(c * 255);
                    samples[p++] = (byte)Math.Round(m * 255);
                    samples[p++] = (byte)Math.Round(y * 255);
                    samples[p++] = (byte)Math.Round(k * 255);
                    break;
            }
        }
        return FromSamples(samples, width, height, "Imagem", space) with { CompressedAlpha = alpha == null ? null : Deflate(alpha) };
    }

    private static ImageXObjectStream FromSamples(byte[] samples, int width, int height, string fileName, PdfDeviceColorSpace space)
    {
        var compressed = Deflate(samples);
        if (compressed.Length == 0)
        {
            // Pendencia da S20 fechada: a recusa nomeia o ARQUIVO (a versao
            // anterior tinha perdido o nome neste ramo — o usuario que importa
            // um arquivo que nao comprime precisa saber qual falhou).
            return ImageXObjectStream.Refuse($"'{fileName}' nao pode ser comprimido (deflate vazio).");
        }

        var dictionary = new StringBuilder()
            .Append("<< /Type /XObject /Subtype /Image")
            .Append(" /Width ").Append(width)
            .Append(" /Height ").Append(height)
            .Append(" /ColorSpace /").Append(space)
            .Append(" /BitsPerComponent 8")
            .Append(" /Filter /FlateDecode >>")
            .ToString();

        return new ImageXObjectStream(
            true, null, compressed, dictionary, width, height, space.ToString(), "FlateDecode");
    }

    /// <summary>
    /// Comprime com zlib (FlateDecode do PDF inclui o cabecalho zlib).
    /// </summary>
    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(
            output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }
}
