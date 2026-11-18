using System.Buffers.Binary;
using System.Globalization;
using SkiaSharp;

namespace PDFStudio.Core.Branding;

public enum CustomIconThemeKind
{
    AcrobatCrimson,
    IndigoPro,
    EmeraldLegal,
    ObsidianDark,
    RoyalAmber,
    CustomHex,
}

public sealed record CustomIconPreset(
    CustomIconThemeKind Kind,
    string Name,
    string PrimaryHex,
    string AccentHex,
    string DefaultBadgeText);

public sealed record CustomIconOptions(
    CustomIconThemeKind Theme = CustomIconThemeKind.AcrobatCrimson,
    string BadgeText = "PDF",
    bool ShowPen = true,
    string? CustomPrimaryHex = null,
    string? CustomAccentHex = null);

/// <summary>
/// Gera ícones PNG e ICO multi-resolução personalizáveis em memória via SkiaSharp,
/// sem dependências externas nem rede.
/// </summary>
public static class CustomIconGenerator
{
    public static IReadOnlyList<CustomIconPreset> BuiltInPresets { get; } =
    [
        new(CustomIconThemeKind.AcrobatCrimson, "Acrobat Red", "#E1251B", "#9E140E", "PDF"),
        new(CustomIconThemeKind.IndigoPro, "Indigo Studio", "#4F46E5", "#312E81", "PRO"),
        new(CustomIconThemeKind.EmeraldLegal, "Emerald Jurídico", "#0B875B", "#064E3B", "DOC"),
        new(CustomIconThemeKind.ObsidianDark, "Obsidian Dark", "#1E1F22", "#1473E6", "PDF"),
        new(CustomIconThemeKind.RoyalAmber, "Royal Gold", "#D97706", "#92400E", "VIP"),
    ];

    public static readonly int[] DefaultIcoSizes = [16, 24, 32, 48, 64, 128, 256];

    public static string NormalizeBadgeText(string? badgeText)
    {
        if (string.IsNullOrWhiteSpace(badgeText))
        {
            return "PDF";
        }

        var cleaned = badgeText.Trim().ToUpperInvariant();
        return cleaned.Length <= 4 ? cleaned : cleaned[..4];
    }

    public static (SKColor Primary, SKColor Accent) ResolveColors(CustomIconOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var preset = BuiltInPresets.FirstOrDefault(p => p.Kind == options.Theme) ?? BuiltInPresets[0];
        var primary = ParseHexColor(options.CustomPrimaryHex)
            ?? ParseHexColor(preset.PrimaryHex)
            ?? new SKColor(0xE1, 0x25, 0x1B);
        var accent = ParseHexColor(options.CustomAccentHex)
            ?? ParseHexColor(preset.AccentHex)
            ?? new SKColor(0x9E, 0x14, 0x0E);

        return (primary, accent);
    }

    public static SKColor? ParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return null;
        }

        var raw = hex.Trim();
        if (raw.StartsWith('#'))
        {
            raw = raw[1..];
        }

        if (raw.Length == 6 &&
            byte.TryParse(raw.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(raw.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(raw.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return new SKColor(r, g, b, 255);
        }

        if (raw.Length == 8 &&
            byte.TryParse(raw.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a) &&
            byte.TryParse(raw.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r) &&
            byte.TryParse(raw.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g) &&
            byte.TryParse(raw.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
        {
            return new SKColor(r, g, b, a);
        }

        return null;
    }

    public static SKBitmap RenderIconBitmap(CustomIconOptions options, int size)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (size < 16 || size > 512)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "Tamanho do ícone deve ficar entre 16 e 512 pixels.");
        }

        var (primary, accent) = ResolveColors(options);
        var badge = NormalizeBadgeText(options.BadgeText);

        var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        var margin = size * 0.055f;
        var radius = size * 0.22f;
        var cardRect = new SKRect(margin, margin, size - margin, size - margin);

        using (var bgPaint = new SKPaint { Color = primary, IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            canvas.DrawRoundRect(cardRect, radius, radius, bgPaint);
        }

        using (var borderPaint = new SKPaint
        {
            Color = accent.WithAlpha(210),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, size * 0.03f),
        })
        {
            canvas.DrawRoundRect(cardRect, radius, radius, borderPaint);
        }

        // Folha de documento com canto dobrado
        var docLeft = size * 0.21f;
        var docTop = size * 0.145f;
        var docRight = size * 0.77f;
        var docBottom = size * 0.855f;
        var fold = size * 0.16f;

        var docPathBuilder = new SKPathBuilder();
        docPathBuilder.MoveTo(docLeft, docTop);
        docPathBuilder.LineTo(docRight - fold, docTop);
        docPathBuilder.LineTo(docRight, docTop + fold);
        docPathBuilder.LineTo(docRight, docBottom);
        docPathBuilder.LineTo(docLeft, docBottom);
        docPathBuilder.Close();
        using var docPath = docPathBuilder.Detach();

        using (var shadowPaint = new SKPaint { Color = new SKColor(0, 0, 0, 58), IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            canvas.Save();
            canvas.Translate(size * 0.025f, size * 0.03f);
            canvas.DrawPath(docPath, shadowPaint);
            canvas.Restore();
        }

        using (var paperPaint = new SKPaint { Color = new SKColor(0xFA, 0xF7, 0xF0), IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            canvas.DrawPath(docPath, paperPaint);
        }

        var foldPathBuilder = new SKPathBuilder();
        foldPathBuilder.MoveTo(docRight - fold, docTop);
        foldPathBuilder.LineTo(docRight - fold, docTop + fold);
        foldPathBuilder.LineTo(docRight, docTop + fold);
        foldPathBuilder.Close();
        using var foldPath = foldPathBuilder.Detach();

        using (var foldPaint = new SKPaint { Color = new SKColor(0xDE, 0xD8, 0xCB), IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            canvas.DrawPath(foldPath, foldPaint);
        }

        // Linhas simulando conteúdo textual no documento
        if (size >= 24)
        {
            using var linePaint = new SKPaint
            {
                Color = new SKColor(0xB8, 0xBC, 0xC6),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Math.Max(1.2f, size * 0.036f),
                StrokeCap = SKStrokeCap.Round,
            };

            var lineX1 = docLeft + size * 0.075f;
            canvas.DrawLine(lineX1, size * 0.30f, docRight - fold - size * 0.03f, size * 0.30f, linePaint);
            canvas.DrawLine(lineX1, size * 0.405f, docRight - size * 0.085f, size * 0.405f, linePaint);
            canvas.DrawLine(lineX1, size * 0.505f, docRight - size * 0.14f, size * 0.505f, linePaint);
        }

        // Faixa inferior do selo (PDF / PRO / DOC / custom)
        var badgeRect = new SKRect(size * 0.145f, size * 0.59f, size * 0.855f, size * 0.82f);
        var badgeRadius = size * 0.065f;
        using (var badgeBgPaint = new SKPaint { Color = accent, IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            canvas.DrawRoundRect(badgeRect, badgeRadius, badgeRadius, badgeBgPaint);
        }

        using (var badgeBorderPaint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, 190),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, size * 0.016f),
        })
        {
            canvas.DrawRoundRect(badgeRect, badgeRadius, badgeRadius, badgeBorderPaint);
        }

        using (var typeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.ExtraBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
            ?? SKTypeface.Default)
        {
            var fontFactor = badge.Length switch
            {
                <= 2 => 0.19f,
                3 => 0.155f,
                _ => 0.13f,
            };
            using var font = new SKFont(typeface, Math.Max(7f, size * fontFactor)) { Subpixel = true };
            using var textPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

            var textY = badgeRect.MidY + font.Size * 0.36f;
            canvas.DrawText(badge, badgeRect.MidX, textY, SKTextAlign.Center, font, textPaint);
        }

        // Caneta opcional de assinatura/edição
        if (options.ShowPen && size >= 24)
        {
            canvas.Save();
            canvas.Translate(size * 0.73f, size * 0.42f);
            canvas.RotateDegrees(42f);

            var penW = Math.Max(3f, size * 0.095f);
            var penH = size * 0.34f;
            var barrel = new SKRect(-penW / 2f, -penH / 2f, penW / 2f, penH / 2f);

            using (var penShadow = new SKPaint { Color = new SKColor(0, 0, 0, 75), IsAntialias = true })
            {
                canvas.DrawRoundRect(new SKRect(barrel.Left + 1f, barrel.Top + 1.5f, barrel.Right + 1f, barrel.Bottom + 1.5f), penW * 0.3f, penW * 0.3f, penShadow);
            }

            using (var penPaint = new SKPaint { Color = new SKColor(0x1E, 0x24, 0x2E), IsAntialias = true })
            {
                canvas.DrawRoundRect(barrel, penW * 0.3f, penW * 0.3f, penPaint);
            }

            var nibPathBuilder = new SKPathBuilder();
            nibPathBuilder.MoveTo(-penW / 2f, barrel.Bottom);
            nibPathBuilder.LineTo(penW / 2f, barrel.Bottom);
            nibPathBuilder.LineTo(0f, barrel.Bottom + penW * 0.9f);
            nibPathBuilder.Close();
            using var nibPath = nibPathBuilder.Detach();

            using (var nibPaint = new SKPaint { Color = new SKColor(0xF5, 0xB8, 0x2E), IsAntialias = true })
            {
                canvas.DrawPath(nibPath, nibPaint);
            }

            canvas.Restore();
        }

        return bitmap;
    }

    public static byte[] BuildPngBytes(CustomIconOptions options, int size = 256)
    {
        using var bitmap = RenderIconBitmap(options, size);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static byte[] BuildIcoBytes(CustomIconOptions options, IReadOnlyList<int>? sizes = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var resolvedSizes = (sizes is { Count: > 0 } ? sizes : DefaultIcoSizes)
            .Distinct()
            .Where(s => s is >= 16 and <= 256)
            .OrderBy(s => s)
            .ToArray();

        if (resolvedSizes.Length == 0)
        {
            throw new ArgumentException("Ao menos um tamanho entre 16 e 256 px deve ser informado.", nameof(sizes));
        }

        var frames = new List<(int Size, byte[] Png)>(resolvedSizes.Length);
        foreach (var size in resolvedSizes)
        {
            frames.Add((size, BuildPngBytes(options, size)));
        }

        var count = frames.Count;
        var headerSize = 6 + (16 * count);
        var totalSize = headerSize + frames.Sum(f => f.Png.Length);
        var buffer = new byte[totalSize];
        var span = buffer.AsSpan();

        // ICONDIR: reserved(0), type(1=ICO), count
        BinaryPrimitives.WriteUInt16LittleEndian(span[0..2], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(span[2..4], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..6], (ushort)count);

        var offset = headerSize;
        for (var i = 0; i < count; i++)
        {
            var (size, png) = frames[i];
            var entryOffset = 6 + (i * 16);
            buffer[entryOffset] = size >= 256 ? (byte)0 : (byte)size;
            buffer[entryOffset + 1] = size >= 256 ? (byte)0 : (byte)size;
            buffer[entryOffset + 2] = 0; // Color count
            buffer[entryOffset + 3] = 0; // Reserved
            BinaryPrimitives.WriteUInt16LittleEndian(span[(entryOffset + 4)..(entryOffset + 6)], 1);   // Planes
            BinaryPrimitives.WriteUInt16LittleEndian(span[(entryOffset + 6)..(entryOffset + 8)], 32);  // Bits per pixel
            BinaryPrimitives.WriteUInt32LittleEndian(span[(entryOffset + 8)..(entryOffset + 12)], (uint)png.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(entryOffset + 12)..(entryOffset + 16)], (uint)offset);

            png.CopyTo(span[offset..]);
            offset += png.Length;
        }

        return buffer;
    }

    public static void SaveIconFiles(string icoPath, string? pngPreviewPath, CustomIconOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(icoPath);
        ArgumentNullException.ThrowIfNull(options);

        var icoDir = Path.GetDirectoryName(Path.GetFullPath(icoPath));
        if (!string.IsNullOrEmpty(icoDir))
        {
            Directory.CreateDirectory(icoDir);
        }

        File.WriteAllBytes(icoPath, BuildIcoBytes(options));

        if (!string.IsNullOrWhiteSpace(pngPreviewPath))
        {
            var pngDir = Path.GetDirectoryName(Path.GetFullPath(pngPreviewPath));
            if (!string.IsNullOrEmpty(pngDir))
            {
                Directory.CreateDirectory(pngDir);
            }

            File.WriteAllBytes(pngPreviewPath, BuildPngBytes(options, 512));
        }
    }
}
