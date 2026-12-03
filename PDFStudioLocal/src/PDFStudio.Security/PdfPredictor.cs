using System.Buffers.Binary;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Security;

internal static class PdfPredictor
{
    // PNG rows can only shrink and TIFF rows keep their size. Reuse the bounded decoder output.
    internal static Memory<byte> Restore(Memory<byte> data, DictionaryToken parameters)
    {
        int predictor = PdfReadOptions.Integer(parameters, "Predictor", 1);
        if (predictor == 1 || data.IsEmpty) return data;
        int colors = PdfReadOptions.Integer(parameters, "Colors", 1);
        int bits = PdfReadOptions.Integer(parameters, "BitsPerComponent", 8);
        int columns = PdfReadOptions.Integer(parameters, "Columns", 1);
        if (colors is < 1 or > 32 || columns <= 0 || bits is not (1 or 2 or 4 or 8 or 16))
            throw new InvalidDataException("Dimensões do preditor inválidas.");
        if (predictor != 2 && predictor is not (>= 10 and <= 15))
            throw new InvalidDataException("Preditor desconhecido.");
        long sampleCount = (long)columns * colors;
        long rowBytes = (sampleCount * bits + 7) / 8;
        long encodedRow = rowBytes + (predictor == 2 ? 0 : 1);
        if (encodedRow > data.Length || data.Length % encodedRow != 0)
            throw new InvalidDataException("Linha incompleta nos dados de imagem.");
        int stride = (int)rowBytes;
        var bytes = data.Span;
        if (predictor == 2)
        {
            for (int row = 0; row < data.Length; row += stride)
                RestoreTiffRow(bytes.Slice(row, stride), colors, bits, sampleCount);
            return data;
        }

        int distance = (colors * bits + 7) / 8;
        int dest = 0;
        for (int source = 0; source < bytes.Length;)
        {
            byte filter = bytes[source++];
            if (filter > 4) throw new InvalidDataException("Filtro de linha PNG inválido.");
            for (int x = 0; x < stride; x++)
            {
                int left = x >= distance ? bytes[dest + x - distance] : 0;
                int up = dest > 0 ? bytes[dest + x - stride] : 0;
                int upperLeft = dest > 0 && x >= distance ? bytes[dest + x - stride - distance] : 0;
                int add = filter switch { 1 => left, 2 => up, 3 => (left + up) / 2, 4 => Paeth(left, up, upperLeft), _ => 0 };
                bytes[dest + x] = (byte)(bytes[source++] + add);
            }
            dest += stride;
        }
        return data[..dest];
    }

    private static int Paeth(int left, int up, int upperLeft)
    {
        int p = left + up - upperLeft;
        int a = Math.Abs(p - left), b = Math.Abs(p - up), c = Math.Abs(p - upperLeft);
        return a <= b && a <= c ? left : b <= c ? up : upperLeft;
    }

    private static void RestoreTiffRow(Span<byte> row, int colors, int bits, long sampleCount)
    {
        if (bits == 8)
        {
            for (int i = colors; i < row.Length; i++) row[i] += row[i - colors];
        }
        else if (bits == 16)
        {
            for (int i = colors * 2; i < row.Length; i += 2)
            {
                int value = BinaryPrimitives.ReadUInt16BigEndian(row[i..]) + BinaryPrimitives.ReadUInt16BigEndian(row[(i - 2 * colors)..]);
                BinaryPrimitives.WriteUInt16BigEndian(row[i..], (ushort)value);
            }
        }
        else
        {
            int mask = (1 << bits) - 1;
            for (long s = colors; s < sampleCount; s++)
            {
                long bit = s * bits, prior = (s - colors) * bits;
                int pos = (int)(bit >> 3), shift = 8 - bits - (int)(bit & 7);
                int left = row[(int)(prior >> 3)] >> (8 - bits - (int)(prior & 7));
                int value = ((row[pos] >> shift) + left) & mask;
                row[pos] = (byte)((row[pos] & ~(mask << shift)) | (value << shift));
            }
        }
    }
}
