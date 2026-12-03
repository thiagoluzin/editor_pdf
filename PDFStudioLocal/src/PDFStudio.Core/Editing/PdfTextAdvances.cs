using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

internal static class PdfTextAdvances
{
    // Distance in thousandths of the original Tf, including character and word spacing.
    public static double? Measure(TextObject text, ReadOnlySpan<byte> bytes, bool escaped, bool twoByteCodes, double size, IReadOnlyDictionary<int, double> metrics, double? fallback)
    {
        var sum = 0d;
        for (var i = 0; i < bytes.Length; i++)
        {
            int code = bytes[i];
            if (twoByteCodes)
            {
                if (++i >= bytes.Length) return null;
                code = (code << 8) | bytes[i];
            }
            else if (escaped && code == '\\')
            {
                if (++i >= bytes.Length) return null;
                code = DecodeEscapedByte(bytes[i]);
            }
            double? width = metrics.TryGetValue(code, out var known) ? known : fallback;
            if (width is null) return null;
            sum += (size * width.Value + 1000 * (text.LetterSpacing + (!twoByteCodes && code == 32 ? text.WordSpacing : 0))) / text.RawFontSize;
        }
        return sum;
    }

    internal static byte DecodeEscapedByte(byte code) => code switch
    {
        (byte)'n' => 10, (byte)'r' => 13, (byte)'t' => 9, (byte)'f' => 12, (byte)'b' => 8, _ => code
    };
}
