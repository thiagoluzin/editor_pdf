using SkiaSharp;

namespace PDFStudio.Tests.Unit.Merge;

/// <summary>
/// Fixtures de imagem da S16.
/// </summary>
/// <remarks>
/// <b>Não existe nenhuma imagem no repositório</b> — `tests/` e `tests/corpus/`
/// são só PDF. Tudo aqui é sintetizado em código, no mesmo padrão que
/// `ImageStreamBuilderTests` já usa. Gerar a fixture é parte da medição: um
/// JPEG com EXIF de verdade e um TIFF de 3 páginas de verdade são os dois
/// casos que separam "funciona" de "parece que funciona".
/// </remarks>
internal static class S16Fixtures
{
    /// <summary>PNG opaco de uma cor só.</summary>
    public static byte[] SolidPng(int width, int height, SKColor color)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(color);
        canvas.Flush();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>
    /// PNG com transparência de verdade (canal alfa, não "opaco que parece").
    /// </summary>
    public static byte[] TransparentPng(int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        // Um quadrado vermelho no meio: se o alfa virar preto, o teste ve.
        using var paint = new SKPaint { Color = SKColors.Red, IsAntialias = false };
        canvas.DrawRect(width / 4f, height / 4f, width / 2f, height / 2f, paint);
        canvas.Flush();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>
    /// PNG 100% transparente: nenhum pixel opaco.
    /// </summary>
    /// <remarks>
    /// É o que o teste de "alfa composto sobre branco" precisa — com um
    /// quadrado desenhado no meio, o centro da página sairia da cor do
    /// quadrado e o teste mediria a coisa errada.
    /// </remarks>
    public static byte[] FullyTransparentPng(int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Flush();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>JPEG opaco, sem EXIF.</summary>
    public static byte[] Jpeg(int width, int height, SKColor color)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(color);
        canvas.Flush();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>
    /// JPEG com segmento EXIF dizendo a orientação.
    /// </summary>
    /// <remarks>
    /// O APP1 é injetado logo depois do SOI: o leitor procura EXIF no começo
    /// do arquivo, e é lá que o celular o põe.
    /// </remarks>
    public static byte[] JpegWithExif(int orientation, int width, int height) =>
        WithExif(Jpeg(width, height, SKColors.CornflowerBlue), orientation);

    internal static byte[] WithExif(byte[] jpeg, int orientation)
    {
        // IFD0 big-endian, como manda a spec do EXIF (o TIFF dele e MM).
        var tiff = new List<byte>
        {
            (byte)'M', (byte)'M',
            0x00, 0x2A,
            0x00, 0x00, 0x00, 0x08,   // IFD0 no offset 8
            0x00, 0x01,               // uma entrada
            0x01, 0x12,               // tag Orientation
            0x00, 0x03,               // tipo SHORT
            0x00, 0x00, 0x00, 0x01,   // contagem
            (byte)(orientation >> 8), (byte)(orientation & 0xFF), 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,   // proximo IFD: nenhum
        };

        var payload = new List<byte> { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00 };
        payload.AddRange(tiff);

        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1 };
        bytes.Add((byte)((payload.Count + 2) >> 8));
        bytes.Add((byte)((payload.Count + 2) & 0xFF));
        bytes.AddRange(payload);

        // Sem o SOI, que já foi escrito acima.
        bytes.AddRange(jpeg.AsSpan(2));
        return bytes.ToArray();
    }

    /// <summary>
    /// TIFF não comprimido de N páginas, RGB 8 bits, little-endian.
    /// </summary>
    /// <remarks>
    /// Escrito byte a byte porque não há biblioteca de encode de TIFF
    /// multipágina na stack. Cada página tem uma cor própria (vermelho, verde,
    /// azul) para que "3 páginas" seja verificável por pixel, não por contador.
    /// </remarks>
    public static byte[] MultiPageTiff(int pageCount, int width, int height)
    {
        const int entryCount = 9;
        const int ifdSize = 2 + (12 * entryCount) + 4;
        const int bitsPerSampleSize = 6;

        var dataSize = width * height * 3;
        var ifdsStart = 8;
        var bitsStart = ifdsStart + (pageCount * ifdSize);
        var dataStart = bitsStart + (pageCount * bitsPerSampleSize);

        var buffer = new byte[dataStart + (pageCount * dataSize)];

        // Cabeçalho: "II", 42, offset do primeiro IFD.
        buffer[0] = (byte)'I';
        buffer[1] = (byte)'I';
        WriteU16(buffer, 2, 42);
        WriteU32(buffer, 4, (uint)ifdsStart);

        for (var page = 0; page < pageCount; page++)
        {
            var ifd = ifdsStart + (page * ifdSize);
            var bits = bitsStart + (page * bitsPerSampleSize);
            var data = dataStart + (page * dataSize);

            WriteU16(buffer, ifd, entryCount);

            var e = ifd + 2;
            WriteEntry(buffer, e, 256, 4, 1, (uint)width);        // ImageWidth
            WriteEntry(buffer, e + 12, 257, 4, 1, (uint)height);  // ImageLength
            WriteEntry(buffer, e + 24, 258, 3, 3, (uint)bits);    // BitsPerSample
            WriteEntry(buffer, e + 36, 259, 3, 1, 1);             // Compression = none
            WriteEntry(buffer, e + 48, 262, 3, 1, 2);             // Photometric = RGB
            WriteEntry(buffer, e + 60, 273, 4, 1, (uint)data);    // StripOffsets
            WriteEntry(buffer, e + 72, 277, 3, 1, 3);             // SamplesPerPixel
            WriteEntry(buffer, e + 84, 278, 4, 1, (uint)height);  // RowsPerStrip
            WriteEntry(buffer, e + 96, 279, 4, 1, (uint)dataSize);// StripByteCounts

            // Encadeia o próximo IFD; o último aponta para 0.
            WriteU32(buffer, ifd + 2 + (12 * entryCount),
                page == pageCount - 1 ? 0u : (uint)(ifdsStart + ((page + 1) * ifdSize)));

            WriteU16(buffer, bits, 8);
            WriteU16(buffer, bits + 2, 8);
            WriteU16(buffer, bits + 4, 8);

            // Vermelho na 1ª, verde na 2ª, azul na 3ª — contável por pixel.
            for (var i = 0; i < dataSize; i += 3)
            {
                buffer[data + i] = page == 0 ? (byte)255 : (byte)0;
                buffer[data + i + 1] = page == 1 ? (byte)255 : (byte)0;
                buffer[data + i + 2] = page == 2 ? (byte)255 : (byte)0;
            }
        }

        return buffer;
    }

    private static void WriteEntry(byte[] buffer, int at, int tag, int type, int count, uint value)
    {
        WriteU16(buffer, at, (ushort)tag);
        WriteU16(buffer, at + 2, (ushort)type);
        WriteU32(buffer, at + 4, (uint)count);
        WriteU32(buffer, at + 8, value);
    }

    private static void WriteU16(byte[] buffer, int at, ushort value)
    {
        buffer[at] = (byte)(value & 0xFF);
        buffer[at + 1] = (byte)(value >> 8);
    }

    private static void WriteU32(byte[] buffer, int at, uint value)
    {
        buffer[at] = (byte)(value & 0xFF);
        buffer[at + 1] = (byte)((value >> 8) & 0xFF);
        buffer[at + 2] = (byte)((value >> 16) & 0xFF);
        buffer[at + 3] = (byte)((value >> 24) & 0xFF);
    }
}
