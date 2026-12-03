using System.Globalization;

namespace PDFStudio.DocumentModel;

public enum PdfDeviceColorSpace { DeviceGray, DeviceRGB, DeviceCMYK }

/// <summary>
/// Cor do modelo de documento, ja normalizada em RGBA de 8 bits.
/// </summary>
/// <remarks>
/// O PDF guarda cor em espacos variados (Gray, RGB, CMYK, ICCBased, Indexed,
/// Separation). O PdfPig ja resolve tudo para RGB de ponto flutuante; este
/// tipo so faz a conversao final para 8 bits, que e o que a UI e o journal
/// precisam. A cor <b>original</b> do espaco nativo fica no FontInfo/objeto de
/// origem quando a S11 precisar dela para reescrever o operador.
/// </remarks>
public readonly record struct ModelColor(byte A, byte R, byte G, byte B)
{
    public static ModelColor Black => new(255, 0, 0, 0);

    public static ModelColor White => new(255, 255, 255, 255);

    public static ModelColor Transparent => new(0, 0, 0, 0);

    /// <summary>Cinza em 0..1 (operador <c>g</c>/<c>G</c>).</summary>
    public static ModelColor FromGray(double gray)
    {
        var v = ToByte(gray);
        return new ModelColor(255, v, v, v);
    }

    /// <summary>RGB em 0..1 (operadores <c>rg</c>/<c>RG</c>).</summary>
    public static ModelColor FromRgb(double r, double g, double b) =>
        new(255, ToByte(r), ToByte(g), ToByte(b));

    /// <summary>CMYK em 0..1 (operadores <c>k</c>/<c>K</c>), conversao ingenua de tinta.</summary>
    public static ModelColor FromCmyk(double c, double m, double y, double k) =>
        new(
            255,
            ToByte((1 - c) * (1 - k)),
            ToByte((1 - m) * (1 - k)),
            ToByte((1 - y) * (1 - k)));

    public bool IsBlack => R == 0 && G == 0 && B == 0;

    /// <summary>Cinza quando os tres canais sao iguais (util para decidir reuso de cor).</summary>
    public bool IsGray => R == G && G == B;

    public ModelColor ToGray() => FromGray((.299 * R + .587 * G + .114 * B) / 255) with { A = A };

    public (double C, double M, double Y, double K) DeviceCmyk()
    {
        double max = Math.Max(R, Math.Max(G, B));
        return max == 0 ? (0, 0, 0, 1) : (1 - R / max, 1 - G / max, 1 - B / max, 1 - max / 255);
    }

    internal PdfDeviceColorSpace DefaultSpace => IsGray ? PdfDeviceColorSpace.DeviceGray : PdfDeviceColorSpace.DeviceRGB;

    public string FillOperator(PdfDeviceColorSpace? space = null)
    {
        static string N(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
        double r = R / 255d, g = G / 255d, b = B / 255d;
        if (space == PdfDeviceColorSpace.DeviceCMYK)
        {
            var (c, m, y, k) = DeviceCmyk();
            return $"{N(c)} {N(m)} {N(y)} {N(k)} k";
        }
        return (space ?? DefaultSpace) switch
        {
            PdfDeviceColorSpace.DeviceGray => $"{N(ToGray().R / 255d)} g",
            PdfDeviceColorSpace.DeviceRGB => $"{N(r)} {N(g)} {N(b)} rg",
            _ => throw new ArgumentOutOfRangeException(nameof(space))
        };
    }

    private static byte ToByte(double value) =>
        (byte)Math.Clamp(Math.Round(value * 255.0, 0, MidpointRounding.AwayFromZero), 0, 255);

    public override string ToString()
    {
        // string.Create com IFormatProvider exige o handler por ref, entao a
        // composicao condicional fica fora da interpolacao.
        var hex = string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");
        return A == 255 ? hex : string.Create(CultureInfo.InvariantCulture, $"{hex}@{A}");
    }
}
