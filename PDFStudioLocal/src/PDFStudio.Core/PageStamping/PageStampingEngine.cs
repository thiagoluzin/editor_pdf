using System.Globalization;
using System.Text.Json.Nodes;
using PDFStudio.DocumentModel;

namespace PDFStudio.Core.PageStamping;

public enum BatesPlacement
{
    BottomRight = 0,
    BottomLeft = 1,
    TopRight = 2,
    TopLeft = 3,
}

public sealed record HeaderFooterOptions(
    string? HeaderLeft,
    string? HeaderCenter,
    string? HeaderRight,
    string? FooterLeft,
    string? FooterCenter,
    string? FooterRight,
    double FontSizePt = 10.0,
    double MarginPt = 28.0,
    int StartPageOneBased = 1,
    int? EndPageOneBased = null,
    ModelColor? Color = null);

public sealed record WatermarkOptions(
    string Text,
    double FontSizePt = 48.0,
    double RotationDegrees = 45.0,
    double Opacity = 0.22,
    ModelColor? Color = null,
    int StartPageOneBased = 1,
    int? EndPageOneBased = null);

public sealed record BatesOptions(
    string Prefix = "DOC-",
    string Suffix = "",
    int StartNumber = 1,
    int Digits = 6,
    BatesPlacement Placement = BatesPlacement.BottomRight,
    double FontSizePt = 10.0,
    double MarginPt = 28.0,
    ModelColor? Color = null,
    int StartPageOneBased = 1,
    int? EndPageOneBased = null);

public sealed record CropMarginsOptions(
    double LeftPt,
    double TopPt,
    double RightPt,
    double BottomPt);

/// <summary>
/// Motor de aplicação em páginas: Cabeçalho/Rodapé, Marca d'Água, Numeração Bates e Recorte (<c>/CropBox</c>).
/// </summary>
public static class PageStampingEngine
{
    public static IReadOnlyList<(PageModel Page, PdfAnnotationItem Item)> BuildHeaderFooterItems(
        IReadOnlyList<PageModel> pages,
        HeaderFooterOptions options,
        DateTime? now = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(options);

        var totalPages = pages.Count;
        var dateText = (now ?? DateTime.Now).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var color = options.Color ?? ModelColor.FromRgb(0.20, 0.20, 0.22);
        var result = new List<(PageModel, PdfAnnotationItem)>();

        foreach (var page in SelectRange(pages, options.StartPageOneBased, options.EndPageOneBased))
        {
            var pageOne = page.PageIndex + 1;
            var w = Math.Max(100, page.WidthPt);
            var h = Math.Max(100, page.HeightPt);
            var margin = Math.Clamp(options.MarginPt, 8, Math.Min(w, h) * 0.25);

            TryAddStamp(result, page, Expand(options.HeaderLeft, pageOne, totalPages, dateText), margin, h - margin - options.FontSizePt, options.FontSizePt, color);
            TryAddStamp(result, page, Expand(options.HeaderCenter, pageOne, totalPages, dateText), w * 0.5 - EstimateWidth(Expand(options.HeaderCenter, pageOne, totalPages, dateText), options.FontSizePt) * 0.5, h - margin - options.FontSizePt, options.FontSizePt, color);
            TryAddStamp(result, page, Expand(options.HeaderRight, pageOne, totalPages, dateText), w - margin - EstimateWidth(Expand(options.HeaderRight, pageOne, totalPages, dateText), options.FontSizePt), h - margin - options.FontSizePt, options.FontSizePt, color);

            TryAddStamp(result, page, Expand(options.FooterLeft, pageOne, totalPages, dateText), margin, margin, options.FontSizePt, color);
            TryAddStamp(result, page, Expand(options.FooterCenter, pageOne, totalPages, dateText), w * 0.5 - EstimateWidth(Expand(options.FooterCenter, pageOne, totalPages, dateText), options.FontSizePt) * 0.5, margin, options.FontSizePt, color);
            TryAddStamp(result, page, Expand(options.FooterRight, pageOne, totalPages, dateText), w - margin - EstimateWidth(Expand(options.FooterRight, pageOne, totalPages, dateText), options.FontSizePt), margin, options.FontSizePt, color);
        }

        return result;
    }

    public static IReadOnlyList<(PageModel Page, PdfAnnotationItem Item)> BuildWatermarkItems(
        IReadOnlyList<PageModel> pages,
        WatermarkOptions options)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Text))
        {
            throw new ArgumentException("O texto da marca d'água não pode ficar vazio.", nameof(options));
        }

        var color = options.Color ?? ModelColor.FromRgb(0.55, 0.12, 0.12);
        var result = new List<(PageModel, PdfAnnotationItem)>();

        foreach (var page in SelectRange(pages, options.StartPageOneBased, options.EndPageOneBased))
        {
            var item = new PdfAnnotationItem
            {
                PageIndex = page.PageIndex,
                Kind = PdfAnnotationKind.Watermark,
                Bounds = new ModelBounds(0, 0, page.WidthPt, page.HeightPt),
                Color = color,
                Opacity = Math.Clamp(options.Opacity, 0.08, 0.90),
                Text = options.Text.Trim(),
                FontSizePt = Math.Clamp(options.FontSizePt, 12, 120),
                RotationDegrees = options.RotationDegrees,
            };
            result.Add((page, item));
        }

        return result;
    }

    public static IReadOnlyList<(PageModel Page, PdfAnnotationItem Item)> BuildBatesItems(
        IReadOnlyList<PageModel> pages,
        BatesOptions options)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(options);

        var digits = Math.Clamp(options.Digits, 1, 12);
        var format = "D" + digits.ToString(CultureInfo.InvariantCulture);
        var color = options.Color ?? ModelColor.FromRgb(0.12, 0.12, 0.14);
        var current = options.StartNumber;
        var result = new List<(PageModel, PdfAnnotationItem)>();

        foreach (var page in SelectRange(pages, options.StartPageOneBased, options.EndPageOneBased))
        {
            var text = $"{options.Prefix}{current.ToString(format, CultureInfo.InvariantCulture)}{options.Suffix}";
            current++;

            var w = Math.Max(100, page.WidthPt);
            var h = Math.Max(100, page.HeightPt);
            var margin = Math.Clamp(options.MarginPt, 8, Math.Min(w, h) * 0.25);
            var estWidth = EstimateWidth(text, options.FontSizePt);

            var (x, y) = options.Placement switch
            {
                BatesPlacement.BottomLeft => (margin, margin),
                BatesPlacement.TopRight => (w - margin - estWidth, h - margin - options.FontSizePt),
                BatesPlacement.TopLeft => (margin, h - margin - options.FontSizePt),
                _ => (w - margin - estWidth, margin),
            };

            result.Add((page, new PdfAnnotationItem
            {
                PageIndex = page.PageIndex,
                Kind = PdfAnnotationKind.BatesNumber,
                Bounds = new ModelBounds(Math.Max(4, x), Math.Max(4, y), estWidth, options.FontSizePt * 1.3),
                Color = color,
                Opacity = 1.0,
                Text = text,
                FontSizePt = options.FontSizePt,
            }));
        }

        return result;
    }

    /// <summary>
    /// Calcula o novo <c>/CropBox</c> nativo da página aplicando margens de corte seguras.
    /// </summary>
    public static ModelBounds ComputeCropBox(PageModel page, CropMarginsOptions margins)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(margins);

        var baseBox = page.CropBox is { Width: > 0, Height: > 0 } cb
            ? cb
            : page.MediaBox is { Width: > 0, Height: > 0 } mb
                ? mb
                : new ModelBounds(0, 0, Math.Max(72, page.WidthPt), Math.Max(72, page.HeightPt));

        var left = Math.Max(0, margins.LeftPt);
        var bottom = Math.Max(0, margins.BottomPt);
        var right = Math.Max(0, margins.RightPt);
        var top = Math.Max(0, margins.TopPt);

        var newWidth = baseBox.Width - left - right;
        var newHeight = baseBox.Height - top - bottom;
        if (newWidth < 36 || newHeight < 36)
        {
            throw new ArgumentException("As margens de recorte deixam a página menor que 36 pt (0,5 pol).");
        }

        return new ModelBounds(baseBox.Left + left, baseBox.Bottom + bottom, newWidth, newHeight);
    }

    private static IEnumerable<PageModel> SelectRange(IReadOnlyList<PageModel> pages, int startOneBased, int? endOneBased)
    {
        var startIdx = Math.Max(0, startOneBased - 1);
        var endIdx = endOneBased.HasValue
            ? Math.Min(pages.Count - 1, endOneBased.Value - 1)
            : pages.Count - 1;

        for (var i = startIdx; i <= endIdx; i++)
        {
            yield return pages[i];
        }
    }

    private static void TryAddStamp(
        List<(PageModel, PdfAnnotationItem)> dest,
        PageModel page,
        string? text,
        double x,
        double y,
        double fontSizePt,
        ModelColor color)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        dest.Add((page, new PdfAnnotationItem
        {
            PageIndex = page.PageIndex,
            Kind = PdfAnnotationKind.HeaderFooter,
            Bounds = new ModelBounds(Math.Max(4, x), Math.Max(4, y), EstimateWidth(text, fontSizePt), fontSizePt * 1.3),
            Color = color,
            Opacity = 1.0,
            Text = text,
            FontSizePt = fontSizePt,
        }));
    }

    public static async Task WriteWithHeaderSpaceAsync(string source, string destination, string header, string footer,
        int pageCount, CancellationToken token)
    {
        string date = DateTime.Now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        string Template(string value) => Expand(value.Replace("{page}", "<<1>>", StringComparison.OrdinalIgnoreCase), 1, pageCount, date);
        var args = new JsonObject { ["doc"] = 1, ["header_center"] = Template(header), ["footer_center"] = Template(footer),
            ["shrink"] = true, ["font_size"] = 10, ["margins"] = new JsonArray(28, 28, 28, 28) };
        var folder = Directory.CreateTempSubdirectory("pdfstudio-cabecalho-");
        try
        {
            var marked = Path.Combine(folder.FullName, "marcado.pdf");
            await PdfCraftCommands.OnDocumentAsync(source, [new JsonObject { ["tool"] = "doc_header_footer", ["args"] = args }],
                marked, token).ConfigureAwait(false);
            HeaderAnnotationPlacement.Apply(source, marked, destination, folder, token);
        }
        finally { folder.Delete(true); }
    }

    public static string Expand(string? template, int pageOneBased, int totalPages, string dateText)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return string.Empty;
        }

        return template
            .Replace("{page}", pageOneBased.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{total}", totalPages.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", dateText, StringComparison.OrdinalIgnoreCase);
    }

    private static double EstimateWidth(string text, double fontSizePt) =>
        Math.Max(12, text.Length * fontSizePt * 0.52);
}
