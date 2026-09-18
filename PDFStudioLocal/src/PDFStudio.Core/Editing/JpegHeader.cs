using System.Buffers.Binary;

namespace PDFStudio.Core.Editing;

/// <summary>
/// O que o cabecalho de um JPEG diz sobre a imagem — lido dos proprios bytes,
/// nunca do nome do arquivo.
/// </summary>
/// <param name="IsValid">O arquivo comeca com <c>FFD8</c> e tem um marcador SOF legivel.</param>
/// <param name="Width">Largura em amostras, do SOF.</param>
/// <param name="Height">Altura em amostras, do SOF.</param>
/// <param name="ComponentCount">1 = cinza, 3 = YCbCr/RGB, 4 = CMYK/YCCK.</param>
/// <param name="Precision">Bits por componente (normalmente 8).</param>
/// <param name="HasAdobeMarker">Tem <c>APP14 "Adobe"</c> — inverte os valores no CMYK.</param>
/// <param name="ExifOrientation">Valor da tag EXIF <c>0x0112</c> (1 = normal, 0 = ausente).</param>
/// <param name="ColorSpaceName">Espaco de cor implicito para o PDF.</param>
/// <remarks>
/// <para>
/// <b>Armadilhas nº 5 e nº 6 da S14b.</b> Embutir um JPEG cru como
/// <c>/DCTDecode</c> e o unico caminho sem perda, mas exige declarar o
/// <c>/ColorSpace</c> <b>certo</b> — e ele sai do numero de componentes do SOF,
/// nao da extensao. Um JPEG CMYK sem <c>/Decode [1 0 1 0 1 0 1 0]</c> sai com
/// as cores invertidas; um JPEG com <c>Orientation=6</c> aparece girado no
/// Explorer e <b>reto</b> no PDF, porque PDF nao tem EXIF.
/// </para>
/// <para>
/// O marcador SOF e <c>FFC0</c>–<c>FFCF</c> <b>exceto</b> <c>C4</c> (tabelas
/// Huffman), <c>C8</c> (extensao) e <c>CC</c> (arithmetic coding condicionado):
/// tratar esses tres como SOF leria lixo como se fosse geometria.
/// </para>
/// </remarks>
public sealed record JpegHeader(
    bool IsValid,
    int Width,
    int Height,
    int ComponentCount,
    int Precision,
    bool HasAdobeMarker,
    int ExifOrientation,
    string? ColorSpaceName)
{
    /// <summary>Cabecalho ilegivel.</summary>
    public static JpegHeader Invalid { get; } = new(false, 0, 0, 0, 0, false, 0, null);

    /// <summary>O EXIF manda girar/espelhar a imagem na exibicao.</summary>
    public bool IsOriented => ExifOrientation > 1;

    /// <summary>
    /// CMYK exige <c>/Decode</c> invertendo os quatro canais.
    /// </summary>
    /// <remarks>
    /// O <c>APP14</c> da Adobe sinaliza que os valores ja estao invertidos
    /// (complementares). Sem esse marcador, um JPEG de 4 componentes e
    /// CMYK direto. Nos dois casos o PDF precisa do <c>/Decode</c> — e a
    /// diferenca e qual dos dois casos se aplica, que a S14b <b>nao</b> tenta
    /// adivinhar: recusa.
    /// </remarks>
    public bool IsCmyk => ComponentCount == 4;

    /// <summary>
    /// Le o cabecalho de um JPEG a partir dos bytes.
    /// </summary>
    /// <remarks>
    /// Nunca lanca: um arquivo que nao e JPEG, ou truncado, devolve
    /// <see cref="Invalid"/>. Quem chama decide recusar — a mensagem de recusa
    /// fica no chamador, que sabe o nome do arquivo.
    /// </remarks>
    public static JpegHeader Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
        {
            return Invalid;
        }

        var pos = 2;
        var hasAdobe = false;
        var orientation = 0;

        while (pos + 3 < bytes.Length)
        {
            // Preenchimento: um marcador pode ser precedido de varios FF.
            if (bytes[pos] != 0xFF)
            {
                return Invalid;
            }

            while (pos < bytes.Length && bytes[pos] == 0xFF)
            {
                pos++;
            }

            if (pos >= bytes.Length)
            {
                return Invalid;
            }

            var marker = bytes[pos];
            pos++;

            // Marcadores sem corpo.
            if (marker is 0x01 or 0xD8 || marker is >= 0xD0 and <= 0xD7)
            {
                continue;
            }

            // Fim dos cabecalhos: comeca a imagem entrelacada.
            if (marker is 0xD9 or 0xDA)
            {
                return Invalid;
            }

            if (pos + 1 >= bytes.Length)
            {
                return Invalid;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[pos..]);
            if (length < 2 || pos + length > bytes.Length)
            {
                return Invalid;
            }

            var payload = bytes.Slice(pos + 2, length - 2);

            if (marker == 0xEE && StartsWithAdobe(payload))
            {
                hasAdobe = true;
            }
            else if (marker == 0xE1)
            {
                var found = ReadExifOrientation(payload);
                if (found > 0)
                {
                    orientation = found;
                }
            }
            else if (IsStartOfFrame(marker))
            {
                if (payload.Length < 6)
                {
                    return Invalid;
                }

                var precision = payload[0];
                var height = BinaryPrimitives.ReadUInt16BigEndian(payload[1..]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(payload[3..]);
                var components = payload[5];

                if (width <= 0 || height <= 0 || components is < 1 or > 4)
                {
                    return Invalid;
                }

                return new JpegHeader(
                    true,
                    width,
                    height,
                    components,
                    precision,
                    hasAdobe,
                    orientation,
                    components switch
                    {
                        1 => "DeviceGray",
                        3 => "DeviceRGB",
                        4 => "DeviceCMYK",
                        _ => null,
                    });
            }

            pos += length;
        }

        return Invalid;
    }

    /// <summary>O SOF propriamente dito: C0–CF, menos C4, C8 e CC.</summary>
    private static bool IsStartOfFrame(byte marker) =>
        marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC);

    private static bool StartsWithAdobe(ReadOnlySpan<byte> payload) =>
        payload.Length >= 5 && payload[0] == 'A' && payload[1] == 'd' && payload[2] == 'o'
        && payload[3] == 'b' && payload[4] == 'e';

    /// <summary>
    /// Le a tag EXIF <c>0x0112</c> (Orientation) de um <c>APP1</c>.
    /// </summary>
    /// <remarks>
    /// Estrutura: <c>Exif\0\0</c>, cabecalho TIFF (<c>II</c>/<c>MM</c> + 0x2A +
    /// offset do IFD0), contagem de entradas (2 bytes) e entradas de 12 bytes
    /// (tag 2, tipo 2, contagem 4, valor 4). A orientacao e um SHORT, entao o
    /// valor mora nos <b>primeiros</b> dois bytes do campo de valor — ler os
    /// quatro bytes traria a tag seguinte junto.
    /// </remarks>
    private static int ReadExifOrientation(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 14
            || payload[0] != 'E' || payload[1] != 'x' || payload[2] != 'i' || payload[3] != 'f'
            || payload[4] != 0 || payload[5] != 0)
        {
            return 0;
        }

        var tiff = payload[6..];
        var little = tiff.Length >= 8 && tiff[0] == 'I' && tiff[1] == 'I';
        var big = tiff.Length >= 8 && tiff[0] == 'M' && tiff[1] == 'M';
        if (!little && !big)
        {
            return 0;
        }

        var magic = little
            ? BinaryPrimitives.ReadUInt16LittleEndian(tiff[2..])
            : BinaryPrimitives.ReadUInt16BigEndian(tiff[2..]);
        if (magic != 0x002A)
        {
            return 0;
        }

        var ifdOffset = little
            ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..])
            : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (ifdOffset + 2 > tiff.Length)
        {
            return 0;
        }

        var count = little
            ? BinaryPrimitives.ReadUInt16LittleEndian(tiff[(int)ifdOffset..])
            : BinaryPrimitives.ReadUInt16BigEndian(tiff[(int)ifdOffset..]);

        var entryBase = (int)ifdOffset + 2;
        for (var i = 0; i < count; i++)
        {
            var at = entryBase + (i * 12);
            if (at + 12 > tiff.Length)
            {
                return 0;
            }

            var tag = little
                ? BinaryPrimitives.ReadUInt16LittleEndian(tiff[at..])
                : BinaryPrimitives.ReadUInt16BigEndian(tiff[at..]);
            if (tag != 0x0112)
            {
                continue;
            }

            return little
                ? BinaryPrimitives.ReadUInt16LittleEndian(tiff[(at + 8)..])
                : BinaryPrimitives.ReadUInt16BigEndian(tiff[(at + 8)..]);
        }

        return 0;
    }
}
