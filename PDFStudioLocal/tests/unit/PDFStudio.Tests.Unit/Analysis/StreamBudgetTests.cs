using System.IO.Compression;
using BitMiracle.LibTiff.Classic;
using TiffCompression = BitMiracle.LibTiff.Classic.Compression;
using System.Text;
using PDFStudio.Core.Pdf;
using PDFStudio.Security;
using PDFStudio.Tests.Unit.Support;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Tests.Unit.Analysis;

public sealed class StreamBudgetTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocallyEncodedTiffStripsKeepAllSamplesThroughThePdfImageFilter(bool fax)
    {
        const int width = 64, height = 192;
        int bits = fax ? 1 : 8;
        byte[] samples = new byte[width * height * bits / 8];
        new Random(2026).NextBytes(samples);
        string path = Path.GetTempFileName();
        byte[] strip;
        try
        {
            using (var writer = Tiff.Open(path, "w"))
            {
                writer.SetField(TiffTag.IMAGEWIDTH, width);
                writer.SetField(TiffTag.IMAGELENGTH, height);
                writer.SetField(TiffTag.BITSPERSAMPLE, bits);
                writer.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                writer.SetField(TiffTag.ROWSPERSTRIP, height);
                writer.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
                writer.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISWHITE);
                writer.SetField(TiffTag.COMPRESSION, fax ? TiffCompression.CCITTFAX4 : TiffCompression.LZW);
                Assert.Equal(samples.Length, writer.WriteEncodedStrip(0, samples, samples.Length));
            }
            using var reader = Tiff.Open(path, "r");
            strip = new byte[reader.RawStripSize(0)];
            Assert.Equal(strip.Length, reader.ReadRawStrip(0, strip, 0, strip.Length));
        }
        finally { File.Delete(path); }
        string filter = fax ? "/CCITTFaxDecode" : "/LZWDecode";
        string parms = fax ? $"/DecodeParms << /K -1 /Columns {width} /Rows {height} /BlackIs1 true >>" : "";
        using var pdf = PdfDocument.Open(StreamPdf(filter, strip, parms), PdfReadOptions.Create());
        var stream = Assert.IsType<StreamToken>(pdf.Structure.GetObject(new(4, 0))!.Data);
        Assert.True(PdfStreamDecoder.TryDecode(pdf, stream, out var bytes, out var error, samples.Length), error);
        Assert.Equal(samples, bytes);
        Assert.False(PdfStreamDecoder.TryDecode(pdf, stream, out _, out error, samples.Length - 1));
        Assert.Contains("limite", error);
    }

    private static byte[] StreamPdf(string filter, byte[] encoded, string parameters = "")
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        return SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 220 300] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>")),
            (4,[..B($"<< /Length {encoded.Length} /Filter {filter} {parameters} >>\nstream\n"),..encoded,..B("\nendstream")]),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"))]);
    }

    private static byte[] Deflate(byte[] content)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZLibStream(buffer, CompressionLevel.Optimal, true)) zip.Write(content);
        return buffer.ToArray();
    }

    [Fact]
    public void APageThatExceedsTheReadLimitLeavesTheNextPageReadableInTheSameDocument()
    {
        static byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        static byte[] Content(string text)
        {
            byte[] stored = Deflate(B(text));
            return [.. B($"<< /Length {stored.Length} /Filter /FlateDecode >>\nstream\n"), .. stored, .. B("\nendstream")];
        }
        const string next = "BT /F1 12 Tf (Fim) Tj ET";
        var sample = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 200 200] /Resources << /Font << /F1 5 0 R >> >> >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>")),
            (4,B("<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>")),
            (5,B("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")),
            (6,Content("BT /F1 12 Tf (Primeira pagina) Tj ET")),
            (7,Content(next))]);
        using var reader = PdfDocument.Open(sample, PdfReadOptions.Create(maximumStreamBytes: next.Length));
        Assert.Contains("limite", Assert.ThrowsAny<Exception>(() => reader.GetPage(1)).ToString());
        Assert.Equal("Fim", reader.GetPage(2).Text);
        using var reopened = PdfDocument.Open(sample, PdfReadOptions.Create());
        Assert.Equal("Primeira pagina", reopened.GetPage(1).Text);
        Assert.Equal("Fim", reopened.GetPage(2).Text);
    }

    [Theory]
    [InlineData("/Fl")]
    [InlineData("/RL")]
    [InlineData("/A85")]
    [InlineData("/AHx")]
    [InlineData("/LZW")]
    [InlineData("[/ASCIIHexDecode /RunLengthDecode]")]
    public void PageReaderAppliesTheLimitToEachFilterWhileReadingOrdinaryText(string filter)
    {
        byte[] text = "BT /F1 12 Tf 20 50 Td (Texto) Tj ET"u8.ToArray();
        byte[] literal = [(byte)(text.Length - 1), ..text, 128];
        byte[] payload = filter switch
        {
            "/Fl" => Deflate(text),
            "/RL" => literal,
            "/AHx" => Encoding.ASCII.GetBytes(Convert.ToHexString(text) + ">"),
            "/A85" => Encoding.ASCII.GetBytes("""6<#'\7PQ#?1*BP.+>PVn2)$.PA0<:"AU&<8.3MT)+@T6~>"""),
            "/LZW" => NineBitCodes([256, .. text.Select(b => (int)b), 257]),
            _ => Encoding.ASCII.GetBytes(Convert.ToHexString(literal) + ">")
        };
        var sample = StreamPdf(filter, payload);
        int limit = filter[0] == '[' ? literal.Length : text.Length;
        using var reader = PdfDocument.Open(sample, PdfReadOptions.Create(maximumStreamBytes: limit));
        Assert.Equal("Texto", reader.GetPage(1).Text);
        using var smaller = PdfDocument.Open(sample, PdfReadOptions.Create(maximumStreamBytes: limit - 1));
        var stream = Assert.IsType<StreamToken>(smaller.Structure.GetObject(new(4, 0))!.Data);
        Assert.False(PdfStreamDecoder.TryDecode(smaller, stream, out var bytes, out var why));
        Assert.Empty(bytes);
        Assert.Contains("limite", why);
        Assert.Contains("limite", Assert.ThrowsAny<Exception>(() => smaller.GetPage(1)).ToString());
        Assert.Equal("Texto", reader.GetPage(1).Text);
    }

    private static byte[] NineBitCodes(int[] codes)
    {
        var bytes = new byte[(codes.Length * 9 + 7) / 8];
        int pos = 0;
        foreach (int code in codes)
            for (int shift = 8; shift >= 0; shift--, pos++)
                bytes[pos / 8] |= (byte)(((code >> shift) & 1) << (7 - pos % 8));
        return bytes;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void LzwChangesCodeWidthAndClearsTheTableWithEitherPdfConvention(int earlyChange)
    {
        // Two ordinary grayscale strips, each long enough to use all four code widths.
        var samples = new byte[6200];
        new Random(27).NextBytes(samples);
        using var packed = new MemoryStream();
        int buffer = 0, count = 0;
        void Put(int value, int width)
        {
            buffer = (buffer << width) | value;
            count += width;
            while (count >= 8) { count -= 8; packed.WriteByte((byte)(buffer >> count)); }
        }
        int width = 9;
        foreach (var strip in samples.Chunk(3100))
        {
            Put(256, width);
            for (int i = 0; i < strip.Length; i++)
            {
                int entries = i + 257 + earlyChange;
                width = i == 0 || entries < 512 ? 9 : entries < 1024 ? 10 : entries < 2048 ? 11 : 12;
                Put(strip[i], width);
            }
        }
        Put(257, width);
        if (count != 0) packed.WriteByte((byte)(buffer << (8 - count)));
        var sample = StreamPdf("/LZWDecode", packed.ToArray(), $"/DecodeParms << /EarlyChange {earlyChange} >>");
        using var pdf = PdfDocument.Open(sample, PdfReadOptions.Create());
        var stream = Assert.IsType<StreamToken>(pdf.Structure.GetObject(new(4, 0))!.Data);
        Assert.True(PdfStreamDecoder.TryDecode(pdf, stream, out var actual, out var error, samples.Length), error);
        Assert.Equal(samples, actual);
        Assert.False(PdfStreamDecoder.TryDecode(pdf, stream, out _, out error, samples.Length - 1));
        Assert.Contains("limite", error);
    }

    [Theory]
    [InlineData("/RL", "FE4101424380", "4141414243")]
    [InlineData("/A85", "7A7E3E", "00000000")]
    [InlineData("/AHx", "41204220433E", "ABC0")]
    [InlineData("/AHx", "3C414220433E", "ABC0")]
    [InlineData("/LZW", "", "41424142414241")]
    public void RepeatedAndPartialGroupsKeepTheirExactBytes(string filter, string source, string expected)
    {
        byte[] encoded = filter == "/LZW" ? NineBitCodes([256, 65, 66, 258, 260, 257]) : Convert.FromHexString(source);
        using var pdf = PdfDocument.Open(StreamPdf(filter, encoded), PdfReadOptions.Create());
        var stream = Assert.IsType<StreamToken>(pdf.Structure.GetObject(new(4, 0))!.Data);
        byte[] clear = Convert.FromHexString(expected);
        Assert.True(PdfStreamDecoder.TryDecode(pdf, stream, out var bytes, out var error, clear.Length), error);
        Assert.Equal(clear, bytes);
        Assert.False(PdfStreamDecoder.TryDecode(pdf, stream, out bytes, out error, clear.Length - 1));
        Assert.Contains("limite", error);
    }

    [Theory]
    [InlineData(2, 3, 2, 4, "123111", "123234")]
    [InlineData(2, 1, 3, 16, "010000010002", "010001010103")]
    [InlineData(15, 1, 3, 8, "0005091001010101020202020303020204010203", "05091001020303040504060705080B")]
    public void FlateAndLzwRestoreImageRowsInsideTheIntermediateLimit(int predictor, int colors, int columns,
        int bits, string filtered, string expected)
    {
        byte[] rows = Convert.FromHexString(filtered);
        string parms = $"/DecodeParms << /Predictor {predictor} /Colors {colors} /Columns {columns} /BitsPerComponent {bits} >>";
        foreach (string filter in new[] { "/FlateDecode", "/LZWDecode" })
        {
            byte[] encoded = filter == "/FlateDecode" ? Deflate(rows) : NineBitCodes([256, ..rows.Select(b => (int)b), 257]);
            using var pdf = PdfDocument.Open(StreamPdf(filter, encoded, parms), PdfReadOptions.Create());
            var stream = Assert.IsType<StreamToken>(pdf.Structure.GetObject(new(4, 0))!.Data);
            Assert.True(PdfStreamDecoder.TryDecode(pdf, stream, out var result, out var error, rows.Length), error);
            Assert.Equal(Convert.FromHexString(expected), result);
            Assert.False(PdfStreamDecoder.TryDecode(pdf, stream, out result, out error, rows.Length - 1));
            Assert.Contains("limite", error);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryPageContentRespectsTheDecodedBudgetAtEveryStage(bool chain)
    {
        byte[] content = Encoding.ASCII.GetBytes("q 0.4 g 20 40 80 20 re f Q");
        using var compressed = new MemoryStream();
        using (var zip = new ZLibStream(compressed, CompressionLevel.Optimal, true)) zip.Write(content);
        byte[] deflated = compressed.ToArray();
        byte[] raw = chain ? Encoding.ASCII.GetBytes(Convert.ToHexString(deflated) + ">") : deflated;
        string filter = chain ? "[/ASCIIHexDecode /FlateDecode]" : "/FlateDecode";
        byte[] B(string s) => Encoding.ASCII.GetBytes(s);
        var sample = SyntheticPdf.Write([
            (1,B("<< /Type /Catalog /Pages 2 0 R >>")),
            (2,B("<< /Type /Pages /Count 1 /Kids [3 0 R] >>")),
            (3,B("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 220 300] /Resources << >> /Contents 4 0 R >>")),
            (4,[..B($"<< /Length {raw.Length} /Filter {filter} >>\nstream\n"),..raw,..B("\nendstream")])
        ]);
        using var pdf = PdfDocument.Open(sample);
        var stream = Assert.IsType<StreamToken>(pdf.Structure.GetObject(new(4, 0))!.Data);
        int budget = chain ? Math.Max(content.Length, deflated.Length) : content.Length;
        Assert.True(PdfStreamDecoder.TryDecode(pdf, stream, out var result, out var error, budget), error);
        Assert.Equal(content, result);
        Assert.False(PdfStreamDecoder.TryDecode(pdf, stream, out var rejected, out error, budget - 1));
        Assert.Empty(rejected);
        Assert.Contains("limite", error);
        Assert.True(PdfStreamDecoder.TryDecode(pdf, stream, out result, out error), error);
        Assert.Equal(content, result);
    }
}
