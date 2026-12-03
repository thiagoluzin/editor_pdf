using PDFStudio.Core.Pdf;
using PDFStudio.DocumentModel;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Tokens;

namespace PDFStudio.Analysis;

internal sealed record PdfPageDisplayFrame(ModelBounds Media, ModelBounds Crop, int Rotation, ModelMatrix FromExtractor)
{
    public static PdfPageDisplayFrame Read(PdfDocument document, Page page)
    {
        var media = page.MediaBox.Bounds;
        var originalMedia = new ModelBounds(media.Left, media.Bottom, media.Width, media.Height);
        var box = page.CropBox.Bounds;
        var originalCrop = box.Width > 0 && box.Height > 0 ? new ModelBounds(box.Left, box.Bottom, box.Width, box.Height) : originalMedia;
        var rotation = (((int)page.Rotation.Value % 360) + 360) % 360;
        if (rotation is not (0 or 90 or 180 or 270)) rotation = 0;
        var (actualMedia, crop) = PdfTokenNavigator.PageBoxes(document, page.Dictionary, originalMedia);
        ModelMatrix.DisplayToPage(crop, rotation).TryInvert(out var toDisplay);
        return new(actualMedia, crop, rotation, ModelMatrix.DisplayToPage(originalCrop, rotation).Multiply(toDisplay));
    }

    public ModelBounds Correct(ModelBounds bounds) => bounds.Offset(FromExtractor.E, FromExtractor.F);
}
