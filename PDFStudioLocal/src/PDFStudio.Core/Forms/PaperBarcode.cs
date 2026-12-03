using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Split;
using PDFStudio.DocumentModel;
using ZXing;
using ZXing.Common;

namespace PDFStudio.Core.Forms;

public static partial class AcroFormEngine
{
    private static BarcodePrintSettings? ReadBarcodePrint(string paper, BarcodeSymbology type)
    {
        double resolution = double.TryParse(RawEntry(paper, "Resolution"), CultureInfo.InvariantCulture, out var value) ? value : 300;
        int dots = ReadInt(paper, "XSymWidth") ?? 0;
        int height = ReadInt(paper, "YSymHeight") ?? ReadInt(paper, "XSymHeight") ?? dots;
        int correction = ReadInt(paper, "ECC") ?? (type == BarcodeSymbology.PDF417 ? 2 : 0);
        if (!double.IsFinite(resolution) || resolution <= 0 || dots <= 0 || height % dots != 0 ||
            height / dots < 1 || height / dots > (type == BarcodeSymbology.PDF417 ? 4 : 1) ||
            correction < 0 || correction > (type == BarcodeSymbology.PDF417 ? 8 : 3)) return null;
        return new(resolution, dots, height / dots, correction);
    }

    [GeneratedRegex("""\A\s*event\.value\s*=\s*(?:this\.)?getField\(\s*(?<name>"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*')\s*\)\.valueAsString\s*;?\s*\z""", RegexOptions.CultureInvariant, 100)]
    private static partial Regex SingleBarcodeSource();

    private static (string[] Sources, bool Editable) ReadBarcodeCalculation(List<(int Number, string Dict)> chain, PdfTextObjectReader reader)
    {
        if (chain.Any(item => (ReadInt(item.Dict, "DataPrep") ?? 0) != 0)) return ([], false);
        foreach (var item in chain)
        {
            if (reader.DictionaryEntry(item.Dict, "AA") is not { } events || RawEntry(events, "C") == null) continue;
            var calc = reader.DictionaryEntry(events, "C");
            if (calc == null || ReadName(calc, "S") != "JavaScript" || RawEntry(calc, "Next") != null || RawEntry(calc, "JS") is not { } js)
                return ([], false);
            var (number, generation) = PdfDictionaryText.ReadReference(js, 0);
            var script = number > 0 ? reader.ReadShortTextStream(number, generation, 65536) ?? TextValue(js, reader) : TextValue(js, reader);
            var names = ArrayItems(RawEntry(chain[0].Dict, "PSBarcodeSources")).Select(t => TextValue(t, reader)).ToArray();
            if (names.Length > 0 && script == PaperBarcode.Calculation(names)) return (names, false);
            try
            {
                var match = SingleBarcodeSource().Match(script);
                if (match.Success && DecodeFieldName(match.Groups["name"].Value) is { Length: > 0 } name) return ([name], false);
            }
            catch (JsonException) { }
            catch (RegexMatchTimeoutException) { }
            return ([], false);
        }
        return ([], true);
    }

    public static IReadOnlyDictionary<string, PdfFormField> BarcodeInputs(IEnumerable<PdfFormField> fields) =>
        fields.GroupBy(f => f.Name, StringComparer.Ordinal)
            .Where(g => g.All(f => f.Kind == PdfFormFieldKind.TextField && !f.IsPassword && !f.ExcludesValueFromExport &&
                !f.Barcode.HasValue && !f.IsFlattened) &&
                (g.Count() == 1 || g.First().ParentFieldObjectNumber > 0 && g.All(f => f.ParentFieldObjectNumber == g.First().ParentFieldObjectNumber)))
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
}

public static class PaperBarcode
{
    private const int Resolution = 300;
    private sealed record Symbol(BitMatrix Bits, int Dots);
    private static string N(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static Symbol? Encode(BarcodeSymbology type, string value, double width, double height, BarcodePrintSettings? print = null)
    {
        if (value.Length == 0) return null;
        if (Encoding.UTF8.GetByteCount(value) > 8000) throw new InvalidDataException("O conteúdo excede a capacidade do código de barras.");
        var format = type switch { BarcodeSymbology.QRCode => BarcodeFormat.QR_CODE,
            BarcodeSymbology.DataMatrix => BarcodeFormat.DATA_MATRIX, _ => BarcodeFormat.PDF_417 };
        var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.CHARACTER_SET] = "UTF-8", [EncodeHintType.MARGIN] = 0 };
        if (type == BarcodeSymbology.QRCode)
            hints[EncodeHintType.ERROR_CORRECTION] = new[] { "L", "M", "Q", "H" }[print?.ErrorCorrection ?? 0];
        if (type == BarcodeSymbology.DataMatrix)
        {
            hints[EncodeHintType.DATA_MATRIX_COMPACT] = true;
            hints[EncodeHintType.DATA_MATRIX_SHAPE] = ZXing.Datamatrix.Encoder.SymbolShapeHint.FORCE_SQUARE;
        }
        if (type == BarcodeSymbology.PDF417)
        {
            hints[EncodeHintType.PDF417_ASPECT_RATIO] = (ZXing.PDF417.Internal.PDF417AspectRatio)(print?.RowRatio ?? 3);
            hints[EncodeHintType.ERROR_CORRECTION] = (ZXing.PDF417.Internal.PDF417ErrorCorrectionLevel)(print?.ErrorCorrection ?? 2);
        }
        BitMatrix bits;
        try { bits = new MultiFormatWriter().encode(value, format, 1, 0, hints); }
        catch (Exception e) when (e is WriterException or ArgumentException or InvalidOperationException)
        { throw new InvalidDataException("O conteúdo não cabe no código de barras escolhido.", e); }
        int margin = type == BarcodeSymbology.QRCode ? 4 : 2;
        double fit = Math.Floor(Math.Min(width / (bits.Width + 2 * margin), height / (bits.Height + 2 * margin)) * (print?.Resolution ?? Resolution) / 72);
        int dots = print?.ModuleDots ?? (int)Math.Min(fit, int.MaxValue);
        if (dots < 1 || dots > fit) throw new InvalidDataException("Aumente as dimensões do campo para que o código possa ser lido.");
        return new(bits, dots);
    }

    public static void Validate(BarcodeSymbology type, string value, double width, double height) =>
        Encode(type, value, width, height);

    private static Symbol? Printable(BarcodeSymbology type, string value, double width, double height, BarcodePrintSettings? print = null)
    {
        try { return Encode(type, value, width, height, print); }
        catch (InvalidDataException) { return null; }
    }

    internal static void Draw(StringBuilder content, BarcodeSymbology type, string value, double width, double height, BarcodePrintSettings? print, string fontName = "Helv")
    {
        content.Append($"1 g 0 0 {N(width)} {N(height)} re f\n");
        if (value.Length == 0) return;
        if (Printable(type, value, width, height, print) is not { } symbol)
        {
            double fontSize = Math.Min(11, Math.Min(width / 14, height / 2));
            content.Append($"0.9 g 0 0 {N(width)} {N(height)} re f 0 g BT /{fontName} {N(fontSize)} Tf 2 {N(height / 2)} Td (Dados excedem o campo) Tj ET\n");
            return;
        }
        var bits = symbol.Bits;
        var unit = symbol.Dots * 72d / (print?.Resolution ?? Resolution);
        content.Append($"q {N(unit)} 0 0 {N(unit)} {N((width - bits.Width * unit) / 2)} {N((height - bits.Height * unit) / 2)} cm 0 g\n");
        for (int y = 0; y < bits.Height; y++)
        {
            int x = 0;
            while (x < bits.Width)
            {
                if (!bits[x, y]) { x++; continue; }
                int start = x++;
                while (x < bits.Width && bits[x, y]) x++;
                content.Append($"{start} {bits.Height - 1 - y} {x - start} 1 re\n");
            }
        }
        content.Append("f Q\n");
    }

    internal static string Parameters(PdfFormField field, BarcodeSymbology type)
    {
        var (w, h) = field.AppearanceRotation is 90 or 270 ? (field.Bounds.Height, field.Bounds.Width) : (field.Bounds.Width, field.Bounds.Height);
        var dots = Printable(type, field.Value, w, h)?.Dots ?? 3;
        int vertical = type == BarcodeSymbology.PDF417 ? dots * 3 : dots;
        string ecc = type switch { BarcodeSymbology.QRCode => " /ECC 0", BarcodeSymbology.PDF417 => " /ECC 2", _ => "" };
        return $"<< /Type /PaperMetaData /Version 1 /Symbology /{type} /Width {N(w / 72)} /Height {N(h / 72)} /Resolution {Resolution} /XSymWidth {dots} /YSymHeight {vertical}{ecc} >>";
    }

    internal static string WidgetEntries(PdfFormField field, BarcodeSymbology type)
    {
        var names = field.BarcodeSources;
        string result = $" /PMD {Parameters(field, type)} /PSBarcodeSources [{string.Join(' ', names.Select(PdfDictionaryText.TextString))}]";
        if (names.Count == 0) return result;
        return result + $" /AA << /C << /S /JavaScript /JS {PdfDictionaryText.TextString(Calculation(names))} >> >>";
    }

    internal static string Calculation(IReadOnlyList<string> names) =>
        "(function(doc, names) { var values = []; for (var i = 0; i < names.length; i++) { " +
        "var f = doc.getField(names[i]); if (!f) return; values.push(f.valueAsString); } " +
        "event.value = values.join(\"\\t\"); })(this, " + JsonSerializer.Serialize(names) + ");";
}
