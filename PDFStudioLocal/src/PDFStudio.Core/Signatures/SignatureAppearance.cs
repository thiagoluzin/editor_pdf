using System.Globalization;
using System.Text;
using PDFStudio.DocumentModel;
using SkiaSharp;

namespace PDFStudio.Core.Signatures;

public delegate void SignatureTextLayout(SKCanvas canvas, SKRect area, string text, SKColor color);

public sealed record SignatureAppearance(bool ShowName = true, bool ShowReason = true, bool ShowDate = true,
    bool ShowLocation = false, bool ShowContact = false, string Caption = "", byte[]? Graphic = null, bool Frame = true)
{
    public static ModelBounds DefaultDisplayBox(double width, double height)
    {
        var margin = Math.Min(40, Math.Min(width, height) * .08);
        return new(margin, margin, Math.Min(220, width - 2 * margin), Math.Min(48, height - 2 * margin));
    }

    private static SKBitmap DecodeGraphic(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Imagem inválida para a assinatura.");
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg) ||
            (long)codec.Info.Width * codec.Info.Height > 40_000_000)
            throw new InvalidDataException("Escolha uma imagem PNG ou JPEG de até 40 megapixels.");
        var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Não foi possível ler a imagem.");
        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft) return bitmap;
        using (bitmap) return Merge.ImageToPdfNormalizer.ApplyExifOrientation(bitmap, (int)codec.EncodedOrigin, preserveAlpha: true);
    }

    public static byte[] CreateGraphicThumbnail(byte[] bytes)
    {
        using var bitmap = DecodeGraphic(bytes);
        float ratio = Math.Min(1, 840f / Math.Max(bitmap.Width, bitmap.Height));
        using var thumb = new SKBitmap(Math.Max(1, (int)Math.Round(bitmap.Width * ratio)),
            Math.Max(1, (int)Math.Round(bitmap.Height * ratio)));
        using var canvas = new SKCanvas(thumb);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(bitmap, new SKRect(0, 0, thumb.Width, thumb.Height), new SKSamplingOptions(SKFilterMode.Linear));
        using var image = SKImage.FromBitmap(thumb);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public byte[] CreatePreview(float width, float height, string signer, string reason, string location, string? contact, DateTimeOffset when, SignatureTextLayout? textLayout = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("O campo de assinatura não possui área visível.");
        float scale = Math.Min(840 / width, 320 / height);
        using var bitmap = new SKBitmap(Math.Max(1, (int)Math.Ceiling(width * scale)), Math.Max(1, (int)Math.Ceiling(height * scale)));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);
        Draw(canvas, width, height, signer, reason, location, contact, when, textLayout);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    internal byte[] CreatePdf(float width, float height, string signer, string reason, string location, string? contact, DateTimeOffset when, SignatureTextLayout? textLayout = null)
    {
        using var buffer = new MemoryStream();
        using var pdf = SKDocument.CreatePdf(buffer) ?? throw new InvalidOperationException("Falha ao criar a aparência da assinatura.");
        using (var canvas = pdf.BeginPage(width, height)) Draw(canvas, width, height, signer, reason, location, contact, when, textLayout);
        pdf.EndPage();
        pdf.Close();
        return buffer.ToArray();
    }

    private void Draw(SKCanvas canvas, float width, float height, string signer, string reason, string location, string? contact, DateTimeOffset when, SignatureTextLayout? textLayout = null)
    {
        static bool Has(string? text) => !string.IsNullOrWhiteSpace(text);
        var lines = new List<string>();
        if (ShowName && Has(signer)) lines.Add("Assinado digitalmente por " + signer);
        if (Has(Caption)) lines.Add(Caption.Trim());
        if (ShowReason && Has(reason)) lines.Add("Motivo: " + reason);
        if (ShowLocation && Has(location)) lines.Add("Local: " + location);
        if (ShowContact && Has(contact)) lines.Add("Contato: " + contact);
        if (ShowDate) lines.Add("Data UTC: " + when.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (lines.Count == 0 && Graphic is null) throw new InvalidOperationException("Escolha uma imagem ou um texto para a assinatura.");

        float pad = Math.Min(5, Math.Min(width, height) * .08f);
        float usableWidth = width - 2 * pad, usableHeight = height - 2 * pad;
        using var paint = new SKPaint { IsAntialias = true };
        if (Frame)
        {
            paint.Color = new SKColor(242, 250, 255);
            canvas.DrawRect(0, 0, width, height, paint);
            paint.Color = new SKColor(20, 76, 173);
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = Math.Min(1, pad);
            canvas.DrawRect(paint.StrokeWidth / 2, paint.StrokeWidth / 2, width - paint.StrokeWidth, height - paint.StrokeWidth, paint);
            paint.Style = SKPaintStyle.Fill;
        }
        float left = pad;
        if (Graphic is not null)
        {
            using var picture = DecodeGraphic(Graphic);
            float slot = lines.Count == 0 ? usableWidth : Math.Min(usableWidth * .38f, usableHeight * picture.Width / picture.Height);
            float ratio = Math.Min(slot / picture.Width, usableHeight / picture.Height);
            float w = picture.Width * ratio, h = picture.Height * ratio;
            float x = left + (slot - w) / 2, y = (height - h) / 2;
            canvas.DrawBitmap(picture, new SKRect(x,y,x+w,y+h), new SKSamplingOptions(SKFilterMode.Linear));
            left += slot + pad;
        }
        if (lines.Count == 0) return;

        var textColor = new SKColor(20, 52, 92);
        if (textLayout != null)
        {
            textLayout(canvas, new SKRect(left, pad, width - pad, height - pad), string.Join('\n', lines), textColor);
            return;
        }
        using var face = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
        using var font = new SKFont(face, 10);
        float available = width - pad - left;
        var paragraphs = string.Join('\n', lines).ReplaceLineEndings("\n").Replace('\t', ' ').Split('\n');
        // Measure at the base size. Reflow before reducing type to fit the field height.
        List<string> Wrap(float size)
        {
            font.Size = size;
            var rows = new List<string>();
            foreach (var paragraph in paragraphs)
            {
                var row = new StringBuilder();
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (row.Length != 0 && font.MeasureText(row + " " + word) > available)
                    { rows.Add(row.ToString()); row.Clear(); }
                    if (row.Length != 0) row.Append(' ');
                    row.Append(word);
                }
                rows.Add(row.ToString());
            }
            return rows;
        }
        float size = Math.Min(11, usableHeight / paragraphs.Length / 1.22f);
        var rows = Wrap(size);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            float widest = rows.Max(s => font.MeasureText(s));
            float factor = Math.Min(usableHeight / (rows.Count * size * 1.22f), available / Math.Max(.001f, widest));
            if (factor >= .9999f) break;
            size *= factor;
            rows = Wrap(size);
        }
        float lineHeight = size * 1.22f;
        float baseline = (height - rows.Count * lineHeight) / 2 + size;
        paint.Color = textColor;
        foreach (var row in rows)
        {
            canvas.DrawText(row, left, baseline, SKTextAlign.Left, font, paint);
            baseline += lineHeight;
        }
    }
}
