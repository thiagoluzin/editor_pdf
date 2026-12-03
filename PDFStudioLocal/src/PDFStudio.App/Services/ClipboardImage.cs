using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace PDFStudio.App.Services;

internal static class ClipboardImage
{
    public static void Write(BitmapSource pixels)
    {
        var payload = new DataObject();
        payload.SetImage(pixels);
        using var png = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        encoder.Save(png);
        png.Position = 0;
        payload.SetData("PNG", png, autoConvert: false);
        Clipboard.SetDataObject(payload, copy: true);
    }
}
