using PDFStudio.Core.Merge;
using SkiaSharp;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace PDFStudio.Analysis;

public static class ArchivalScanDocument
{
    public static void Write(string scan, string destination, (double X, double Y) dpiForOtherFormats)
    {
        using var output = File.Create(destination);
        using var pdf = new PdfDocumentBuilder(output);
        foreach (var (bitmap, orientation, dpi) in ImageToPdfNormalizer.ReadFrames(scan, true, dpiForOtherFormats))
        {
            using var decoded = bitmap;
            using var flattened = decoded.AlphaType == SKAlphaType.Opaque ? null : ImageToPdfNormalizer.FlattenOntoWhite(decoded);
            var opaque = flattened ?? decoded;
            using var rotated = orientation is >= 2 and <= 8 ? ImageToPdfNormalizer.ApplyExifOrientation(opaque, orientation) : null;
            var oriented = rotated ?? opaque;
            double width = decoded.Width * 72d / dpi.X, height = decoded.Height * 72d / dpi.Y;
            if (orientation is >= 5 and <= 8) (width, height) = (height, width);
            PdfRectangle area;
            if (width is >= 1 and <= 14400 && height is >= 1 and <= 14400)
                area = new PdfRectangle(0, 0, width, height);
            else
            {
                (width, height) = (ImagePageLayout.A4WidthPt, ImagePageLayout.A4HeightPt);
                var fit = ImagePageLayout.Compute(oriented.Width, oriented.Height, width, height, 0);
                area = new PdfRectangle(fit.X, fit.Y, fit.X + fit.Width, fit.Y + fit.Height);
            }
            using var png = oriented.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = png.AsStream();
            pdf.AddPage(width, height).AddPng(stream, area);
        }
        if (pdf.Pages.Count == 0) throw new InvalidDataException("A digitalização não contém páginas.");
    }
}
